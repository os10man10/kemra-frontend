using System.Net;
using System.Net.Http.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Optional SQL Server checks on a migrated disposable database named KemraMigrationCheck_20261126.
/// No schema is created or changed. Nothing runs without KEMRA_ADMIN_CATALOG_TEST_CONNECTION.
/// </summary>
public static class AdminProductP2SqlEndpointChecks
{
    private const string TestConnectionSetting = "KEMRA_ADMIN_CATALOG_TEST_CONNECTION";
    private const string DocumentedTestDatabase = "KemraMigrationCheck_20261126";

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(TestConnectionSetting);
        if (string.IsNullOrWhiteSpace(connection))
        {
            Console.WriteLine($"SKIP  P2 product deletion SQL Server checks: {TestConnectionSetting} is not configured.");
            return;
        }

        string databaseName;
        try
        {
            databaseName = new SqlConnectionStringBuilder(connection).InitialCatalog;
        }
        catch (ArgumentException)
        {
            Console.WriteLine($"SKIP  P2 product deletion SQL Server checks: {TestConnectionSetting} is invalid.");
            return;
        }

        if (!string.Equals(databaseName, DocumentedTestDatabase, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("SKIP  P2 product deletion SQL Server checks: not the documented disposable test database.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={connection}" };
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            {
                BaseAddress = client.BaseAddress
            };

            string csrfToken;
            using (var csrfRequest = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute))
            {
                csrfRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                var csrfResponse = await csrfClient.SendAsync(csrfRequest);
                csrfResponse.EnsureSuccessStatusCode();
                var payload = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
                csrfToken = payload?.Token ?? string.Empty;
            }

            await checkAsync("SQL Server safe-owned cleanup is atomic and retains shared records", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int productId;
                int collectionId;
                int categoryId;
                int mediaAssetId;
                int audienceId;

                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                    var collection = new Collection { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                    var media = new MediaAsset
                    {
                        StorageProvider = "test",
                        StorageKey = marker,
                        Url = "https://example.invalid/" + marker,
                        Kind = "Image",
                        MimeType = "image/png",
                        Checksum = marker,
                        CreatedAt = DateTimeOffset.UtcNow
                    };
                    var product = new Product
                    {
                        Category = category,
                        AudienceId = AudienceIds.NotSpecified,
                        Title = "P2 " + marker,
                        Price = 1m,
                        PublicationStatus = "draft"
                    };

                    db.Categories.Add(category);
                    db.Collections.Add(collection);
                    db.MediaAssets.Add(media);
                    db.Products.Add(product);
                    await db.SaveChangesAsync();

                    productId = product.Id;
                    collectionId = collection.Id;
                    categoryId = category.Id;
                    mediaAssetId = media.Id;
                    audienceId = product.AudienceId;

                    var group = new ProductOptionGroup { ProductId = productId, Key = "size", Label = "Size", Position = 0 };
                    var variant = new Variant
                    {
                        ProductId = productId,
                        Price = 1m,
                        OptionsKey = "size",
                        OptionsHash = marker.PadRight(64, '0')[..64]
                    };
                    var image = new ProductImage { ProductId = productId, MediaAssetId = mediaAssetId, Position = 0 };
                    db.ProductOptionGroups.Add(group);
                    db.Variants.Add(variant);
                    db.ProductImages.Add(image);
                    db.ProductCollections.Add(new ProductCollection { ProductId = productId, CollectionId = collectionId });
                    await db.SaveChangesAsync();

                    var optionValue = new ProductOptionValue
                    {
                        ProductId = productId,
                        GroupId = group.Id,
                        Value = "s",
                        Label = "S",
                        Position = 0
                    };
                    db.ProductOptionValues.Add(optionValue);
                    await db.SaveChangesAsync();
                    db.VariantOptionValues.Add(new VariantOptionValue
                    {
                        ProductId = productId,
                        VariantId = variant.Id,
                        GroupId = group.Id,
                        OptionValueId = optionValue.Id
                    });
                    await db.SaveChangesAsync();
                }

                string ifMatch;
                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var product = await db.Products.FindAsync(productId);
                    ifMatch = AdminCatalogEndpoints.FormatProductTag(product!.RowVersion!);
                }

                using var request = new HttpRequestMessage(HttpMethod.Delete, AdminCatalogEndpoints.ProductsRoute + "/" + productId);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.Add("If-Match", ifMatch);
                var response = await csrfClient.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.NoContent) return false;

                using var verifyScope = app.Services.CreateScope();
                var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                return await verify.Products.FindAsync(productId) == null
                    && !await verify.ProductCollections.AnyAsync(x => x.ProductId == productId)
                    && !await verify.ProductOptionGroups.AnyAsync(x => x.ProductId == productId)
                    && !await verify.ProductOptionValues.AnyAsync(x => x.ProductId == productId)
                    && !await verify.Variants.AnyAsync(x => x.ProductId == productId)
                    && !await verify.VariantOptionValues.AnyAsync(x => x.ProductId == productId)
                    && !await verify.ProductImages.AnyAsync(x => x.ProductId == productId)
                    && await verify.Collections.AnyAsync(x => x.Id == collectionId)
                    && await verify.Categories.AnyAsync(x => x.Id == categoryId)
                    && await verify.Audiences.AnyAsync(x => x.Id == audienceId)
                    && await verify.MediaAssets.AnyAsync(x => x.Id == mediaAssetId);
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
    }
}
