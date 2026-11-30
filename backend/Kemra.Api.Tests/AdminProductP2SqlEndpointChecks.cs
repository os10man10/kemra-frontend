using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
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
                int? productId = null;
                int? collectionId = null;
                int? categoryId = null;
                int? mediaAssetId = null;
                var audienceId = AudienceIds.NotSpecified;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                // Every setup stage and the complete test body are inside try. The finally
                // always runs cleanup; cleanup is itself protected so it cannot hide a
                // test-body exception, and its own failure is preserved below.
                try
                {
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

                        // IDs are captured as soon as each stage commits. Nullable IDs plus
                        // marker fallbacks in cleanup handle partially initialized test data.
                        productId = product.Id;
                        collectionId = collection.Id;
                        categoryId = category.Id;
                        mediaAssetId = media.Id;
                        audienceId = product.AudienceId;

                        var group = new ProductOptionGroup { ProductId = productId.Value, Key = "size", Label = "Size", Position = 0 };
                        var variant = new Variant
                        {
                            ProductId = productId.Value,
                            Price = 1m,
                            OptionsKey = "size",
                            OptionsHash = marker.PadRight(64, '0')[..64]
                        };
                        var image = new ProductImage { ProductId = productId.Value, MediaAssetId = mediaAssetId.Value, Position = 0 };
                        db.ProductOptionGroups.Add(group);
                        db.Variants.Add(variant);
                        db.ProductImages.Add(image);
                        db.ProductCollections.Add(new ProductCollection { ProductId = productId.Value, CollectionId = collectionId.Value });
                        await db.SaveChangesAsync();

                        var optionValue = new ProductOptionValue
                        {
                            ProductId = productId.Value,
                            GroupId = group.Id,
                            Value = "s",
                            Label = "S",
                            Position = 0
                        };
                        db.ProductOptionValues.Add(optionValue);
                        await db.SaveChangesAsync();
                        db.VariantOptionValues.Add(new VariantOptionValue
                        {
                            ProductId = productId.Value,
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
                        var product = await db.Products.FindAsync(productId.Value);
                        ifMatch = AdminCatalogEndpoints.FormatProductTag(product!.RowVersion!);
                    }

                    using var request = new HttpRequestMessage(HttpMethod.Delete, AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", ifMatch);
                    var response = await csrfClient.SendAsync(request);
                    if (response.StatusCode != HttpStatusCode.NoContent)
                    {
                        testPassed = false;
                    }
                    else
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        testPassed = await verify.Products.FindAsync(productId.Value) == null
                            && !await verify.ProductCollections.AnyAsync(x => x.ProductId == productId.Value)
                            && !await verify.ProductOptionGroups.AnyAsync(x => x.ProductId == productId.Value)
                            && !await verify.ProductOptionValues.AnyAsync(x => x.ProductId == productId.Value)
                            && !await verify.Variants.AnyAsync(x => x.ProductId == productId.Value)
                            && !await verify.VariantOptionValues.AnyAsync(x => x.ProductId == productId.Value)
                            && !await verify.ProductImages.AnyAsync(x => x.ProductId == productId.Value)
                            && await verify.Collections.AnyAsync(x => x.Id == collectionId.Value)
                            && await verify.Categories.AnyAsync(x => x.Id == categoryId.Value)
                            && await verify.Audiences.AnyAsync(x => x.Id == audienceId)
                            && await verify.MediaAssets.AnyAsync(x => x.Id == mediaAssetId.Value);
                    }
                }
                catch (Exception exception)
                {
                    testException = exception;
                }
                finally
                {
                    try
                    {
                        await CleanupTestDataAsync(
                            app.Services,
                            marker,
                            productId,
                            collectionId,
                            categoryId,
                            mediaAssetId);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                if (testException is not null && cleanupException is not null)
                {
                    // Keep both original objects as AggregateException inner exceptions and
                    // make both clear in checkAsync output, which prints Exception.Message.
                    throw new AggregateException(
                        "SQL DELETE test body failed and test-owned cleanup also failed." +
                        Environment.NewLine + "Original test exception: " + testException +
                        Environment.NewLine + "Cleanup exception: " + cleanupException,
                        testException,
                        cleanupException);
                }

                if (cleanupException is not null)
                {
                    var originalTestState = testPassed
                        ? "The test body completed without an exception."
                        : "The test body returned false before cleanup.";
                    throw new InvalidOperationException(
                        "Test-owned cleanup failed after SQL DELETE test. " + originalTestState +
                        Environment.NewLine + "Cleanup exception: " + cleanupException,
                        cleanupException);
                }

                if (testException is not null)
                {
                    // Rethrow the original exception object with its original stack trace.
                    ExceptionDispatchInfo.Capture(testException).Throw();
                }

                return testPassed;
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
    }

    /// <summary>
    /// Removes only records proven to belong to this test. Nullable IDs tolerate setup
    /// failing before an ID was captured; unique markers recover an uncaptured saved row.
    /// Every query is restricted to this test's captured key or GUID marker. No shared
    /// Category/Collection/Audience/MediaAsset is removed merely for having the same type,
    /// and AudienceIds.NotSpecified is never touched. Ordered saves remove dependents
    /// before parents instead of relying on database cascade. Missing rows are no-ops.
    /// </summary>
    private static async Task CleanupTestDataAsync(
        IServiceProvider services,
        string marker,
        int? productId,
        int? collectionId,
        int? categoryId,
        int? mediaAssetId)
    {
        const string testMediaStorageProvider = "test";
        var categorySlug = "p2-" + marker;
        var collectionSlug = "p2-" + marker;
        var productTitle = "P2 " + marker;
        var cancellationToken = CancellationToken.None;

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        // Recover a test-owned parent if setup saved it but failed before returning/capturing.
        Product? product = null;
        if (productId.HasValue)
        {
            product = await db.Products.FirstOrDefaultAsync(
                item => item.Id == productId.Value,
                cancellationToken);
        }

        product ??= await db.Products.FirstOrDefaultAsync(
            item => item.Title == productTitle,
            cancellationToken);

        // If the endpoint already deleted Product, use captured/recovered owned key to
        // still remove any dependents; otherwise use recovered product Id. No broad delete.
        var ownedProductId = product?.Id ?? productId;

        if (ownedProductId.HasValue)
        {
            var id = ownedProductId.Value;

            // FK order: VariantOptionValues restrict on ProductOptionValues and cascade
            // on Variants, so remove it first; then values, variants, groups, images, links.
            var variantOptionValues = await db.VariantOptionValues
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.VariantOptionValues.RemoveRange(variantOptionValues);
            await db.SaveChangesAsync(cancellationToken);

            var productOptionValues = await db.ProductOptionValues
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.ProductOptionValues.RemoveRange(productOptionValues);
            await db.SaveChangesAsync(cancellationToken);

            var variants = await db.Variants
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.Variants.RemoveRange(variants);
            await db.SaveChangesAsync(cancellationToken);

            var productOptionGroups = await db.ProductOptionGroups
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.ProductOptionGroups.RemoveRange(productOptionGroups);
            await db.SaveChangesAsync(cancellationToken);

            // ProductImages restrict on MediaAsset; remove before deleting test media.
            var productImages = await db.ProductImages
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.ProductImages.RemoveRange(productImages);
            await db.SaveChangesAsync(cancellationToken);

            // ProductCollections FKs reference Collection; remove before deleting test collection; do not rely on cascade.
            var productCollections = await db.ProductCollections
                .Where(item => item.ProductId == id)
                .ToListAsync(cancellationToken);
            db.ProductCollections.RemoveRange(productCollections);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Product restricts on Category and Audience; product-owned rows above are gone.
        if (product is not null)
        {
            db.Products.Remove(product);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Only the explicitly created test Category is removed. Its product is already gone.
        Category? category = null;
        if (categoryId.HasValue)
        {
            category = await db.Categories.FirstOrDefaultAsync(
                item => item.Id == categoryId.Value,
                cancellationToken);
        }

        category ??= await db.Categories.FirstOrDefaultAsync(
            item => item.Slug == categorySlug,
            cancellationToken);
        if (category is not null)
        {
            db.Categories.Remove(category);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Only the explicitly created test Collection is removed. ProductCollections is empty.
        Collection? collection = null;
        if (collectionId.HasValue)
        {
            collection = await db.Collections.FirstOrDefaultAsync(
                item => item.Id == collectionId.Value,
                cancellationToken);
        }

        collection ??= await db.Collections.FirstOrDefaultAsync(
            item => item.Slug == collectionSlug,
            cancellationToken);
        if (collection is not null)
        {
            db.Collections.Remove(collection);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Only explicitly created test MediaAsset is removed. ProductImages has already been removed.
        MediaAsset? media = null;
        if (mediaAssetId.HasValue)
        {
            media = await db.MediaAssets.FirstOrDefaultAsync(
                item => item.Id == mediaAssetId.Value,
                cancellationToken);
        }

        media ??= await db.MediaAssets.FirstOrDefaultAsync(
            item => item.StorageProvider == testMediaStorageProvider && item.StorageKey == marker,
            cancellationToken);
        if (media is not null)
        {
            db.MediaAssets.Remove(media);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Deliberately no Audience removal: AudienceIds.NotSpecified and all other audiences are shared.
    }
}
