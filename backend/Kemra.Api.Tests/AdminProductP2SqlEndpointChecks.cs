using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
    private const string DocumentedTestDatabase = "Kemra_Phase1_MSSQLSrv_20261211_SEC2605E";
    private const string RequiredDataSource = "DESKTOP-OJ3U2B4";

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  P2 product deletion SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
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

            // K-2: seed a stored actor and send its generated id on mutation requests.
            int actorId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = new ApplicationUser
                {
                    UserName = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    Email = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    EmailConfirmed = true
                };
                db.Users.Add(actor);
                await db.SaveChangesAsync();
                actorId = actor.Id;
            }
            csrfClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, actorId.ToString());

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

            // GET existing product: real HTTP + persisted SQL values + strong rowversion ETag.
            await checkAsync("SQL Server GET admin product returns persisted DTO and ETag and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 12.34m,
                            CompareAtPrice = 15.67m,
                            CostPerItem = 8.90m,
                            Brand = "P2 Brand",
                            Description = "P2 description",
                            SeoTitle = "P2 SEO title",
                            SeoDescription = "P2 SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "p2,test"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    using var response = await client.SendAsync(request);
                    testPassed = response.StatusCode == HttpStatusCode.OK;

                    if (testPassed)
                    {
                        var detail = await response.Content.ReadFromJsonAsync<AdminProductDetailDto>();
                        if (detail is null)
                        {
                            testPassed = false;
                        }
                        else
                        {
                            Product persisted;
                            using (var verifyScope = app.Services.CreateScope())
                            {
                                var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                                persisted = await verify.Products
                                    .AsNoTracking()
                                    .SingleAsync(item => item.Id == productId.Value);
                            }

                            var strongETag = AdminCatalogEndpoints.FormatProductTag(persisted.RowVersion!);
                            testPassed = ProductDetailMatches(detail, persisted)
                                && response.Headers.ETag is not null
                                && string.Equals(response.Headers.ETag.Tag.ToString(), strongETag, StringComparison.Ordinal)
                                && response.Headers.CacheControl?.NoStore == true;
                        }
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("GET existing product", testException, cleanupException);
                return testPassed;
            });

            // GET missing product: prove absence first; do not assume int.MaxValue is unused.
            await checkAsync("SQL Server GET admin missing product returns 404 ProblemDetails and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    int missingId;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        missingId = int.MaxValue;
                        while (await db.Products.AnyAsync(item => item.Id == missingId))
                        {
                            if (missingId == int.MinValue)
                            {
                                throw new InvalidOperationException("Unable to find an unused product id.");
                            }

                            missingId--;
                        }

                        if (await db.Products.AnyAsync(item => item.Id == missingId))
                        {
                            throw new InvalidOperationException("Chosen missing product id exists.");
                        }
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        AdminCatalogEndpoints.ProductsRoute + "/" + missingId);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    using var response = await client.SendAsync(request);
                    var body = await response.Content.ReadAsStringAsync();
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;

                    testPassed = response.StatusCode == HttpStatusCode.NotFound
                        && root.TryGetProperty("status", out var status)
                        && status.ValueKind == JsonValueKind.Number
                        && status.GetInt32() == StatusCodes.Status404NotFound
                        && root.TryGetProperty("title", out var title)
                        && title.ValueKind == JsonValueKind.String
                        && title.GetString() == "Product not found.";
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("GET missing product", testException, cleanupException);
                return testPassed;
            });

            // PUT full replacement: real GET ETag + real CSRF + Owner + current If-Match + SQL verification.
            await checkAsync("SQL Server PUT admin product persists full replacement and returns updated ETag and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? inventoryId = null;
                int? mediaAssetId = null;
                var inventoryMovementIds = new List<int>();
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    int? originalCategoryId;
                    int originalAudienceId;

                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10.00m,
                            CompareAtPrice = 11.00m,
                            CostPerItem = 5.00m,
                            Brand = "Original brand",
                            Description = "Original description",
                            SeoTitle = "Original SEO title",
                            SeoDescription = "Original SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "original"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();

                        productId = product.Id;
                        originalCategoryId = product.CategoryId;
                        originalAudienceId = product.AudienceId;
                    }

                    using var csrfClient = new HttpClient(new HttpClientHandler
                    {
                        UseCookies = true,
                        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                    })
                    {
                        BaseAddress = client.BaseAddress
                    };
                    csrfClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, actorId.ToString());

                    // Obtain antiforgery cookie + request token from the existing CSRF endpoint.
                    string csrfToken;
                    using (var csrfRequest = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute))
                    {
                        csrfRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var csrfResponse = await csrfClient.SendAsync(csrfRequest);
                        csrfResponse.EnsureSuccessStatusCode();
                        var payload = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
                        csrfToken = payload?.Token ?? string.Empty;
                    }

                    // Obtain current strong ETag through a real GET request.
                    string currentETag;
                    using (var getRequest = new HttpRequestMessage(
                               HttpMethod.Get,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        if (getResponse.StatusCode != HttpStatusCode.OK)
                        {
                            throw new InvalidOperationException("Real GET before PUT did not return HTTP 200.");
                        }

                        currentETag = getResponse.Headers.ETag?.Tag.ToString()
                            ?? throw new InvalidOperationException("Real GET before PUT did not return a strong ETag.");
                    }

                    // External URL images are persisted as MediaAssets metadata rows; the exact URL
                    // is reused to capture the created asset id for FK-safe cleanup.
                    var imageUrl = "https://cdn.example.test/p2-" + marker + ".jpg";

                    var update = new AdminUpdateProductRequest(
                        Title: "P2 " + marker + " updated",
                        CategoryId: originalCategoryId,
                        AudienceId: originalAudienceId,
                        Price: 19.99m,
                        CompareAtPrice: 29.99m,
                        CostPerItem: 7.50m,
                        Brand: "Updated brand",
                        Description: "Updated description",
                        SeoTitle: "Updated SEO title",
                        SeoDescription: "Updated SEO description",
                        SeoHandle: "p2-" + marker,
                        PublicationStatus: "published",
                        Tags: "updated,test",
                        Images: [imageUrl],
                        InventoryQuantity: 5);

                    using var putRequest = new HttpRequestMessage(
                        HttpMethod.Put,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                    {
                        Content = JsonContent.Create(update)
                    };
                    putRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    putRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    putRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                    using var putResponse = await csrfClient.SendAsync(putRequest);

                    // A PUT that supplies InventoryQuantity creates the product-level Inventory
                    // row and, with H-01, an opening/adjustment InventoryMovement. Capture both
                    // exact IDs immediately so the finally block can remove them in FK-safe order.
                    using (var captureScope = app.Services.CreateScope())
                    {
                        var captureDb = captureScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var capturedInventory = await captureDb.Inventories.AsNoTracking()
                            .FirstOrDefaultAsync(item => item.ProductId == productId.Value && item.VariantId == null);
                        if (capturedInventory is not null)
                        {
                            inventoryId = capturedInventory.Id;
                            inventoryMovementIds = await captureDb.InventoryMovements.AsNoTracking()
                                .Where(item => item.InventoryId == capturedInventory.Id)
                                .Select(item => item.Id)
                                .ToListAsync();
                        }

                        // The PUT materialises the external image URL as a MediaAsset row. Capture
                        // that exact row (provider + URL) so the finally block removes it too.
                        mediaAssetId = await captureDb.MediaAssets.AsNoTracking()
                            .Where(item => item.StorageProvider == AdminCatalogEndpoints.ExternalMediaStorageProvider
                                && item.Url == imageUrl)
                            .Select(item => (int?)item.Id)
                            .FirstOrDefaultAsync();
                    }

                    testPassed = putResponse.StatusCode == HttpStatusCode.OK;

                    if (testPassed)
                    {
                        var detail = await putResponse.Content.ReadFromJsonAsync<AdminProductDetailDto>();
                        if (detail is null)
                        {
                            testPassed = false;
                        }
                        else
                        {
                            Product updated;
                            using (var verifyScope = app.Services.CreateScope())
                            {
                                var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                                updated = await verify.Products
                                    .AsNoTracking()
                                    .SingleAsync(item => item.Id == productId.Value);
                            }

                            var strongETag = AdminCatalogEndpoints.FormatProductTag(updated.RowVersion!);
                            testPassed = ProductDetailMatches(detail, updated)
                                && updated.Id == productId.Value
                                && updated.CategoryId == originalCategoryId
                                && updated.AudienceId == originalAudienceId
                                && updated.Title == update.Title!.Trim()
                                && updated.Price == update.Price
                                && updated.CompareAtPrice == update.CompareAtPrice
                                && updated.CostPerItem == update.CostPerItem
                                && updated.Brand == update.Brand
                                && updated.Description == update.Description
                                && updated.SeoTitle == update.SeoTitle
                                && updated.SeoDescription == update.SeoDescription
                                && updated.SeoHandle == update.SeoHandle
                                && updated.PublicationStatus == "published"
                                && updated.Tags == update.Tags
                                && putResponse.Headers.ETag is not null
                                && string.Equals(putResponse.Headers.ETag.Tag.ToString(), strongETag, StringComparison.Ordinal)
                                && putResponse.Headers.CacheControl?.NoStore == true;
                        }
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: mediaAssetId,
                            inventoryId: inventoryId,
                            inventoryMovementIds: inventoryMovementIds);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("PUT existing product", testException, cleanupException);
                return testPassed;
            });

            // PATCH JSON Merge Patch on SQL Server: omitted preserved, only requested change persisted,
            // If-Match + CSRF + Owner, new strong ETag + no-store, protected cleanup. Not executed here.
            await checkAsync("SQL Server PATCH admin product persists only requested change and returns updated ETag and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    int originalAudienceId;

                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10.00m,
                            CompareAtPrice = 11.00m,
                            CostPerItem = 5.00m,
                            Brand = "Original brand",
                            Description = "Original description",
                            SeoTitle = "Original SEO title",
                            SeoDescription = "Original SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "original"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();

                        productId = product.Id;
                        originalAudienceId = product.AudienceId;
                    }

                    // Obtain current strong ETag through a real GET request.
                    string currentETag;
                    using (var getRequest = new HttpRequestMessage(
                               HttpMethod.Get,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        if (getResponse.StatusCode != HttpStatusCode.OK)
                        {
                            throw new InvalidOperationException("Real GET before PATCH did not return HTTP 200.");
                        }

                        currentETag = getResponse.Headers.ETag?.Tag.ToString()
                            ?? throw new InvalidOperationException("Real GET before PATCH did not return a strong ETag.");
                    }

                    using var patchRequest = new HttpRequestMessage(
                        HttpMethod.Patch,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                    {
                        Content = JsonContent.Create(new { price = 19.99m }) // only Price patched; all else omitted
                    };
                    patchRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    patchRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    patchRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                    using var patchResponse = await csrfClient.SendAsync(patchRequest);
                    testPassed = patchResponse.StatusCode == HttpStatusCode.OK;

                    if (testPassed)
                    {
                        var detail = await patchResponse.Content.ReadFromJsonAsync<AdminProductDetailDto>();
                        Product updated;
                        using (var verifyScope = app.Services.CreateScope())
                        {
                            var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            updated = await verify.Products
                                .AsNoTracking()
                                .SingleAsync(item => item.Id == productId.Value);
                        }

                        var strongETag = AdminCatalogEndpoints.FormatProductTag(updated.RowVersion!);
                        testPassed = detail is not null
                            && ProductDetailMatches(detail, updated)
                            && updated.Price == 19.99m
                            && updated.Title == "P2 " + marker // omitted preserved
                            && updated.Brand == "Original brand"
                            && updated.Description == "Original description"
                            && updated.CompareAtPrice == 11.00m
                            && updated.CostPerItem == 5.00m
                            && updated.SeoHandle == "p2-" + marker
                            && updated.PublicationStatus == "draft"
                            && updated.Tags == "original"
                            && updated.AudienceId == originalAudienceId
                            && patchResponse.Headers.ETag is not null
                            && string.Equals(patchResponse.Headers.ETag.Tag.ToString(), strongETag, StringComparison.Ordinal)
                            && patchResponse.Headers.CacheControl?.NoStore == true;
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("PATCH existing product", testException, cleanupException);
                return testPassed;
            });

            // PATCH explicit null on clearable fields: Description and Brand become SQL NULL,
            // omitted fields remain persisted, and the response ETag reflects the new RowVersion.
            await checkAsync("SQL Server PATCH clears nullable fields with explicit null and returns updated ETag and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10.00m,
                            CompareAtPrice = 11.00m,
                            CostPerItem = 5.00m,
                            Brand = "Original brand",
                            Description = "Original description",
                            SeoTitle = "Original SEO title",
                            SeoDescription = "Original SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "original"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    var originalProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                    var original = ProductSnapshot.From(originalProduct);

                    string currentETag;
                    using (var getRequest = new HttpRequestMessage(
                               HttpMethod.Get,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        if (getResponse.StatusCode != HttpStatusCode.OK)
                        {
                            throw new InvalidOperationException("Real GET before explicit-null PATCH did not return HTTP 200.");
                        }

                        currentETag = getResponse.Headers.ETag?.Tag.ToString()
                            ?? throw new InvalidOperationException("Real GET before explicit-null PATCH did not return a strong ETag.");
                    }

                    using var patchRequest = new HttpRequestMessage(
                        HttpMethod.Patch,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                    {
                        Content = new StringContent("{\"description\":null,\"brand\":null}", Encoding.UTF8, "application/json")
                    };
                    patchRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    patchRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    patchRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                    using var patchResponse = await csrfClient.SendAsync(patchRequest);
                    testPassed = patchResponse.StatusCode == HttpStatusCode.OK;

                    if (testPassed)
                    {
                        var detail = await patchResponse.Content.ReadFromJsonAsync<AdminProductDetailDto>();
                        var updatedProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                        var updated = ProductSnapshot.From(updatedProduct);
                        var strongETag = AdminCatalogEndpoints.FormatProductTag(updatedProduct.RowVersion!);

                        testPassed = detail is not null
                            && ProductDetailMatches(detail, updatedProduct)
                            && updatedProduct.Brand is null
                            && updatedProduct.Description is null
                            && detail.Brand is null
                            && detail.Description is null
                            && OmittedFieldsEqual(original, updated)
                            && !original.RowVersion.SequenceEqual(updated.RowVersion)
                            && patchResponse.Headers.ETag is not null
                            && string.Equals(patchResponse.Headers.ETag.Tag.ToString(), strongETag, StringComparison.Ordinal)
                            && patchResponse.Headers.CacheControl?.NoStore == true;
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("PATCH explicit null clear", testException, cleanupException);
                return testPassed;
            });

            // PATCH required-field null: validation must reject before any write or RowVersion change.
            await checkAsync("SQL Server PATCH rejects explicit null title with HTTP 400 and leaves product unchanged and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10.00m,
                            CompareAtPrice = 11.00m,
                            CostPerItem = 5.00m,
                            Brand = "Original brand",
                            Description = "Original description",
                            SeoTitle = "Original SEO title",
                            SeoDescription = "Original SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "original"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    var originalProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                    var original = ProductSnapshot.From(originalProduct);

                    string currentETag;
                    using (var getRequest = new HttpRequestMessage(
                               HttpMethod.Get,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        if (getResponse.StatusCode != HttpStatusCode.OK)
                        {
                            throw new InvalidOperationException("Real GET before required-null PATCH did not return HTTP 200.");
                        }

                        currentETag = getResponse.Headers.ETag?.Tag.ToString()
                            ?? throw new InvalidOperationException("Real GET before required-null PATCH did not return a strong ETag.");
                    }

                    using var patchRequest = new HttpRequestMessage(
                        HttpMethod.Patch,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                    {
                        Content = new StringContent("{\"title\":null}", Encoding.UTF8, "application/json")
                    };
                    patchRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    patchRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    patchRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                    using var patchResponse = await csrfClient.SendAsync(patchRequest);
                    testPassed = patchResponse.StatusCode == HttpStatusCode.BadRequest;

                    if (testPassed)
                    {
                        var persistedProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                        var persisted = ProductSnapshot.From(persistedProduct);
                        var persistedETag = AdminCatalogEndpoints.FormatProductTag(persistedProduct.RowVersion!);

                        testPassed = ProductSnapshotEquals(original, persisted)
                            && string.Equals(currentETag, persistedETag, StringComparison.Ordinal);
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("PATCH required null rejection", testException, cleanupException);
                return testPassed;
            });

            // PATCH stale If-Match: an accepted update advances RowVersion, then the old ETag
            // must be rejected without persisting a second change.
            await checkAsync("SQL Server PATCH rejects stale If-Match with HTTP 412 and leaves advanced product unchanged and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10.00m,
                            CompareAtPrice = 11.00m,
                            CostPerItem = 5.00m,
                            Brand = "Original brand",
                            Description = "Original description",
                            SeoTitle = "Original SEO title",
                            SeoDescription = "Original SEO description",
                            SeoHandle = "p2-" + marker,
                            PublicationStatus = "draft",
                            Tags = "original"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    var originalProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                    var original = ProductSnapshot.From(originalProduct);

                    string currentETag;
                    using (var getRequest = new HttpRequestMessage(
                               HttpMethod.Get,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        if (getResponse.StatusCode != HttpStatusCode.OK)
                        {
                            throw new InvalidOperationException("Real GET before stale If-Match PATCH did not return HTTP 200.");
                        }

                        currentETag = getResponse.Headers.ETag?.Tag.ToString()
                            ?? throw new InvalidOperationException("Real GET before stale If-Match PATCH did not return a strong ETag.");
                    }

                    ProductSnapshot? afterFirstUpdate = null;
                    string? afterFirstETag = null;

                    using (var firstRequest = new HttpRequestMessage(
                               HttpMethod.Patch,
                               AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                           {
                               Content = JsonContent.Create(new { price = 21.00m })
                           })
                    {
                        firstRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        firstRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                        firstRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                        using var firstResponse = await csrfClient.SendAsync(firstRequest);
                        if (firstResponse.StatusCode == HttpStatusCode.OK)
                        {
                            var firstProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                            afterFirstUpdate = ProductSnapshot.From(firstProduct);
                            afterFirstETag = AdminCatalogEndpoints.FormatProductTag(firstProduct.RowVersion!);

                            testPassed = afterFirstUpdate.Price == 21.00m
                                && FieldsOtherThanPriceEqual(original, afterFirstUpdate)
                                && !original.RowVersion.SequenceEqual(afterFirstUpdate.RowVersion)
                                && !string.Equals(currentETag, afterFirstETag, StringComparison.Ordinal)
                                && firstResponse.Headers.ETag is not null
                                && string.Equals(firstResponse.Headers.ETag.Tag.ToString(), afterFirstETag, StringComparison.Ordinal);
                        }
                    }

                    if (testPassed && afterFirstUpdate is not null && afterFirstETag is not null)
                    {
                        using var staleRequest = new HttpRequestMessage(
                            HttpMethod.Patch,
                            AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value)
                        {
                            Content = JsonContent.Create(new { price = 99.00m })
                        };
                        staleRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        staleRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                        staleRequest.Headers.TryAddWithoutValidation("If-Match", currentETag);

                        using var staleResponse = await csrfClient.SendAsync(staleRequest);
                        if (staleResponse.StatusCode == HttpStatusCode.PreconditionFailed)
                        {
                            var rejectedProduct = await ReadDetachedProductAsync(app.Services, productId.Value);
                            var rejected = ProductSnapshot.From(rejectedProduct);

                            testPassed = ProductSnapshotEquals(afterFirstUpdate, rejected)
                                && rejected.Price == 21.00m
                                && string.Equals(
                                    afterFirstETag,
                                    AdminCatalogEndpoints.FormatProductTag(rejectedProduct.RowVersion!),
                                    StringComparison.Ordinal);
                        }
                        else
                        {
                            testPassed = false;
                        }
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
                            collectionId: null,
                            categoryId,
                            mediaAssetId: null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("PATCH stale If-Match rejection", testException, cleanupException);
                return testPassed;
            });

            // K-2 seeded actor cleanup: audit rows first (FK), then the user.
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actorAudits = await db.AuditLogs
                    .Where(audit => audit.AdminUserId == actorId)
                    .ToListAsync();
                db.AuditLogs.RemoveRange(actorAudits);
                var actor = await db.Users.FindAsync(new object[] { actorId });
                if (actor is not null) db.Users.Remove(actor);
                await db.SaveChangesAsync();
            }
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
    }

    public static async Task RunDeleteSqlAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  Product DELETE SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = new HttpClient(new HttpClientHandler
            {
                UseCookies = true,
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            })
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

            // K-2: seed a stored actor and send its generated id on mutation requests.
            int actorId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = new ApplicationUser
                {
                    UserName = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    Email = $"k2-actor-{Guid.NewGuid():N}@example.test",
                    EmailConfirmed = true
                };
                db.Users.Add(actor);
                await db.SaveChangesAsync();
                actorId = actor.Id;
            }
            csrfClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, actorId.ToString());

            await checkAsync("SQL Server DELETE product returns 204, removes product, and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10m,
                            PublicationStatus = "draft"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    string ifMatch;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var product = await db.Products.FindAsync(productId.Value);
                        ifMatch = AdminCatalogEndpoints.FormatProductTag(product!.RowVersion!);
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", ifMatch);
                    using var response = await csrfClient.SendAsync(request);

                    if (response.StatusCode == HttpStatusCode.NoContent)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        testPassed = await verify.Products.FindAsync(productId.Value) == null;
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
                        await CleanupTestDataAsync(app.Services, marker, productId, null, categoryId, null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE product success", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server DELETE missing product returns 404 ProblemDetails and cleans up", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;
                var missingId = int.MaxValue;

                try
                {
                    // Prove absence and reserve a non-existing id without creating a product.
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var probe = await db.Products
                            .AsNoTracking()
                            .Select(item => item.Id)
                            .OrderByDescending(id => id)
                            .FirstOrDefaultAsync();
                        missingId = probe == int.MaxValue ? int.MaxValue - 1 : probe + 1;
                        while (await db.Products.AsNoTracking().AnyAsync(item => item.Id == missingId))
                        {
                            missingId--;
                        }
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + missingId);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", AdminCatalogEndpoints.FormatProductTag(new byte[8]));
                    using var response = await csrfClient.SendAsync(request);

                    testPassed = response.StatusCode == HttpStatusCode.NotFound;
                    if (testPassed)
                    {
                        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                        testPassed = body.TryGetProperty("status", out var status) && status.GetInt32() == 404;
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
                        await CleanupTestDataAsync(app.Services, marker, null, null, categoryId, null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE missing product", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server DELETE with stale If-Match returns 412 and leaves product unchanged", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10m,
                            PublicationStatus = "draft"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                    }

                    string staleETag;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var product = await db.Products.FindAsync(productId.Value);
                        staleETag = AdminCatalogEndpoints.FormatProductTag(product!.RowVersion!);
                    }

                    // Advance version through supported API flow (PATCH).
                    using (var getRequest = new HttpRequestMessage(
                        HttpMethod.Get,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value))
                    {
                        getRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        using var getResponse = await csrfClient.SendAsync(getRequest);
                        getResponse.EnsureSuccessStatusCode();
                        var currentETag = getResponse.Headers.ETag?.Tag.ToString();
                        using var patchRequest = new HttpRequestMessage(
                            HttpMethod.Patch,
                            AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                        patchRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                        patchRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                        patchRequest.Headers.Add("If-Match", currentETag);
                        patchRequest.Content = JsonContent.Create(new { price = 11m });
                        using var patchResponse = await csrfClient.SendAsync(patchRequest);
                        patchResponse.EnsureSuccessStatusCode();
                    }

                    using var deleteRequest = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    deleteRequest.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    deleteRequest.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    deleteRequest.Headers.Add("If-Match", staleETag);
                    using var response = await csrfClient.SendAsync(deleteRequest);

                    testPassed = response.StatusCode == HttpStatusCode.PreconditionFailed;
                    if (testPassed)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var persisted = await verify.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId.Value);
                        testPassed = persisted is not null && persisted.Price == 11m && persisted.Title == "P2 " + marker;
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
                        await CleanupTestDataAsync(app.Services, marker, productId, null, categoryId, null);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE stale If-Match", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server DELETE with OrderItem reference returns 409 and keeps records", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? orderId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    string ifMatch;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10m,
                            PublicationStatus = "draft"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                        ifMatch = AdminCatalogEndpoints.FormatProductTag(product.RowVersion!);

                        var now = DateTimeOffset.UtcNow;
                        var order = new Order
                        {
                            OrderNumber = "P2D-" + marker[..12],
                            CurrencyCode = "EGP",
                            Subtotal = 10m,
                            DiscountAmount = 0m,
                            ShippingAmount = 0m,
                            TaxAmount = 0m,
                            TotalAmount = 10m,
                            OrderStatus = "New",
                            PaymentStatus = "Pending",
                            FulfillmentStatus = "Unfulfilled",
                            IdempotencyKey = "p2d-" + marker,
                            RequestHash = marker.PadRight(64, '0')[..64],
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        db.Orders.Add(order);
                        await db.SaveChangesAsync();
                        orderId = order.Id;

                        db.OrderCustomerSnapshots.Add(new OrderCustomerSnapshot
                        {
                            OrderId = order.Id,
                            FullName = "P2D Test",
                            Phone = "0000000000",
                            AddressLine1 = "Test",
                            City = "Test",
                            Country = "EG"
                        });
                        db.OrderItems.Add(new OrderItem
                        {
                            OrderId = order.Id,
                            ProductId = product.Id,
                            ProductNameSnapshot = product.Title,
                            OptionsSnapshot = "[]",
                            UnitPriceSnapshot = 10m,
                            Quantity = 1,
                            DiscountAmountSnapshot = 0m,
                            LineTotalSnapshot = 10m
                        });
                        await db.SaveChangesAsync();
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", ifMatch);
                    using var response = await csrfClient.SendAsync(request);

                    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                    testPassed = response.StatusCode == HttpStatusCode.Conflict
                        && body.TryGetProperty("status", out var status) && status.GetInt32() == 409
                        && body.TryGetProperty("title", out var title)
                        && title.GetString() == "Product has references.";

                    if (testPassed)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        testPassed = await verify.Products.AsNoTracking().AnyAsync(p => p.Id == productId.Value)
                            && await verify.OrderItems.AsNoTracking().AnyAsync(i => i.OrderId == orderId!.Value && i.ProductId == productId.Value);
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
                        await CleanupTestDataAsync(app.Services, marker, productId, null, categoryId, null, orderId);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE OrderItem reference", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server DELETE with Inventory reference returns 409 and keeps records", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? inventoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    string ifMatch;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10m,
                            PublicationStatus = "draft"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                        ifMatch = AdminCatalogEndpoints.FormatProductTag(product.RowVersion!);

                        var inventory = new Inventory
                        {
                            ProductId = product.Id,
                            OnHand = 1,
                            Reserved = 0,
                            UpdatedAt = DateTimeOffset.UtcNow
                        };
                        db.Inventories.Add(inventory);
                        await db.SaveChangesAsync();
                        inventoryId = inventory.Id;
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", ifMatch);
                    using var response = await csrfClient.SendAsync(request);

                    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                    testPassed = response.StatusCode == HttpStatusCode.Conflict
                        && body.TryGetProperty("status", out var status) && status.GetInt32() == 409
                        && body.TryGetProperty("title", out var title)
                        && title.GetString() == "Product has references.";

                    if (testPassed)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        testPassed = await verify.Products.AsNoTracking().AnyAsync(p => p.Id == productId.Value)
                            && await verify.Inventories.AsNoTracking().AnyAsync(i => i.Id == inventoryId!.Value);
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
                        await CleanupTestDataAsync(app.Services, marker, productId, null, categoryId, null, inventoryId: inventoryId);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE Inventory reference", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL Server DELETE with InventoryMovement reference returns 409 and keeps records", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? inventoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    string ifMatch;
                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var category = new Category { Slug = "p2-" + marker, Name = "P2D", Position = 0 };
                        db.Categories.Add(category);
                        await db.SaveChangesAsync();
                        categoryId = category.Id;

                        var product = new Product
                        {
                            CategoryId = category.Id,
                            AudienceId = AudienceIds.NotSpecified,
                            Title = "P2 " + marker,
                            Price = 10m,
                            PublicationStatus = "draft"
                        };
                        db.Products.Add(product);
                        await db.SaveChangesAsync();
                        productId = product.Id;
                        ifMatch = AdminCatalogEndpoints.FormatProductTag(product.RowVersion!);

                        var inventory = new Inventory
                        {
                            ProductId = product.Id,
                            OnHand = 1,
                            Reserved = 0,
                            UpdatedAt = DateTimeOffset.UtcNow
                        };
                        db.Inventories.Add(inventory);
                        await db.SaveChangesAsync();
                        inventoryId = inventory.Id;

                        db.InventoryMovements.Add(new InventoryMovement
                        {
                            InventoryId = inventory.Id,
                            OnHandBefore = 0,
                            OnHandAfter = 1,
                            ReservedBefore = 0,
                            ReservedAfter = 0,
                            Reason = "test",
                            CreatedAt = DateTimeOffset.UtcNow
                        });
                        await db.SaveChangesAsync();
                    }

                    using var request = new HttpRequestMessage(
                        HttpMethod.Delete,
                        AdminCatalogEndpoints.ProductsRoute + "/" + productId.Value);
                    request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                    request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                    request.Headers.Add("If-Match", ifMatch);
                    using var response = await csrfClient.SendAsync(request);

                    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                    testPassed = response.StatusCode == HttpStatusCode.Conflict
                        && body.TryGetProperty("status", out var status) && status.GetInt32() == 409
                        && body.TryGetProperty("title", out var title)
                        && title.GetString() == "Product has references.";

                    if (testPassed)
                    {
                        using var verifyScope = app.Services.CreateScope();
                        var verify = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        testPassed = await verify.Products.AsNoTracking().AnyAsync(p => p.Id == productId.Value)
                            && await verify.Inventories.AsNoTracking().AnyAsync(i => i.Id == inventoryId!.Value)
                            && await verify.InventoryMovements.AsNoTracking().AnyAsync(m => m.InventoryId == inventoryId!.Value);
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
                        await CleanupTestDataAsync(app.Services, marker, productId, null, categoryId, null, inventoryId: inventoryId);
                    }
                    catch (Exception exception)
                    {
                        cleanupException = exception;
                    }
                }

                PreserveTestAndCleanupExceptions("DELETE InventoryMovement reference", testException, cleanupException);
                return testPassed;
            });

            // K-2 seeded actor cleanup: audit rows first (FK), then the user.
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actorAudits = await db.AuditLogs
                    .Where(audit => audit.AdminUserId == actorId)
                    .ToListAsync();
                db.AuditLogs.RemoveRange(actorAudits);
                var actor = await db.Users.FindAsync(new object[] { actorId });
                if (actor is not null) db.Users.Remove(actor);
                await db.SaveChangesAsync();
            }
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
    }

    private static bool ProductDetailMatches(AdminProductDetailDto detail, Product product) =>
        detail.Id == product.Id
        && detail.Title == product.Title
        && detail.CategoryId == product.CategoryId
        && detail.AudienceId == product.AudienceId
        && detail.Price == product.Price
        && detail.CompareAtPrice == product.CompareAtPrice
        && detail.CostPerItem == product.CostPerItem
        && detail.Brand == product.Brand
        && detail.Description == product.Description
        && detail.SeoTitle == product.SeoTitle
        && detail.SeoDescription == product.SeoDescription
        && detail.SeoHandle == product.SeoHandle
        && detail.PublicationStatus == product.PublicationStatus
        && detail.Tags == product.Tags;

    private sealed record ProductSnapshot(
        int Id,
        int? CategoryId,
        int AudienceId,
        string Title,
        decimal Price,
        decimal? CompareAtPrice,
        decimal? CostPerItem,
        string? Brand,
        string? Description,
        string? SeoTitle,
        string? SeoDescription,
        string? SeoHandle,
        string PublicationStatus,
        string? Tags,
        byte[] RowVersion)
    {
        public static ProductSnapshot From(Product product) => new(
            product.Id,
            product.CategoryId,
            product.AudienceId,
            product.Title,
            product.Price,
            product.CompareAtPrice,
            product.CostPerItem,
            product.Brand,
            product.Description,
            product.SeoTitle,
            product.SeoDescription,
            product.SeoHandle,
            product.PublicationStatus,
            product.Tags,
            product.RowVersion!.ToArray());
    }

    private static async Task<Product> ReadDetachedProductAsync(IServiceProvider services, int productId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Products
            .AsNoTracking()
            .SingleAsync(item => item.Id == productId);
    }

    private static bool OmittedFieldsEqual(ProductSnapshot before, ProductSnapshot after) =>
        before.Id == after.Id
        && before.CategoryId == after.CategoryId
        && before.AudienceId == after.AudienceId
        && before.Title == after.Title
        && before.Price == after.Price
        && before.CompareAtPrice == after.CompareAtPrice
        && before.CostPerItem == after.CostPerItem
        && before.SeoTitle == after.SeoTitle
        && before.SeoDescription == after.SeoDescription
        && before.SeoHandle == after.SeoHandle
        && before.PublicationStatus == after.PublicationStatus
        && before.Tags == after.Tags;

    private static bool FieldsOtherThanPriceEqual(ProductSnapshot before, ProductSnapshot after) =>
        before.Id == after.Id
        && before.CategoryId == after.CategoryId
        && before.AudienceId == after.AudienceId
        && before.Title == after.Title
        && before.CompareAtPrice == after.CompareAtPrice
        && before.CostPerItem == after.CostPerItem
        && before.Brand == after.Brand
        && before.Description == after.Description
        && before.SeoTitle == after.SeoTitle
        && before.SeoDescription == after.SeoDescription
        && before.SeoHandle == after.SeoHandle
        && before.PublicationStatus == after.PublicationStatus
        && before.Tags == after.Tags;

    private static bool ProductSnapshotEquals(ProductSnapshot before, ProductSnapshot after) =>
        OmittedFieldsEqual(before, after)
        && before.Brand == after.Brand
        && before.Description == after.Description
        && before.RowVersion.SequenceEqual(after.RowVersion);

    private static void PreserveTestAndCleanupExceptions(
        string testName,
        Exception? testException,
        Exception? cleanupException)
    {
        if (testException is not null && cleanupException is not null)
        {
            throw new AggregateException(
                testName + " failed and test-owned cleanup also failed." +
                Environment.NewLine + "Original test exception: " + testException +
                Environment.NewLine + "Cleanup exception: " + cleanupException,
                testException,
                cleanupException);
        }

        if (cleanupException is not null)
        {
            throw new InvalidOperationException(
                testName + " test-owned cleanup failed." + Environment.NewLine +
                "Cleanup exception: " + cleanupException,
                cleanupException);
        }

        if (testException is not null)
        {
            ExceptionDispatchInfo.Capture(testException).Throw();
        }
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
        int? mediaAssetId,
        int? orderId = null,
        int? inventoryId = null,
        IReadOnlyCollection<int>? inventoryMovementIds = null)
    {
        const string testMediaStorageProvider = "test";
        var categorySlug = "p2-" + marker;
        var collectionSlug = "p2-" + marker;
        var productTitle = "P2 " + marker;
        var cancellationToken = CancellationToken.None;

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        // Test-owned historical references must be removed before product cleanup.
        // Scoped only to captured IDs from the current test.
        if (orderId.HasValue)
        {
            var testOrderItems = await db.OrderItems
                .Where(item => item.OrderId == orderId.Value)
                .ToListAsync(cancellationToken);
            db.OrderItems.RemoveRange(testOrderItems);
            await db.SaveChangesAsync(cancellationToken);

            var testOrderEvents = await db.OrderEvents
                .Where(item => item.OrderId == orderId.Value)
                .ToListAsync(cancellationToken);
            db.OrderEvents.RemoveRange(testOrderEvents);
            await db.SaveChangesAsync(cancellationToken);

            var testSnapshot = await db.OrderCustomerSnapshots
                .FirstOrDefaultAsync(item => item.OrderId == orderId.Value, cancellationToken);
            if (testSnapshot is not null)
            {
                db.OrderCustomerSnapshots.Remove(testSnapshot);
                await db.SaveChangesAsync(cancellationToken);
            }

            var testOrder = await db.Orders
                .FirstOrDefaultAsync(item => item.Id == orderId.Value, cancellationToken);
            if (testOrder is not null)
            {
                db.Orders.Remove(testOrder);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        // Movement rows restrict on Inventory, which in turn restricts on Products. Remove the
        // exact movement IDs captured by this test run first, then fall back to the captured
        // inventory id so a partially observed setup still cleans up without broad deletes.
        if (inventoryMovementIds is { Count: > 0 })
        {
            var exactMovementIds = inventoryMovementIds.ToList();
            var exactMovements = await db.InventoryMovements
                .Where(item => exactMovementIds.Contains(item.Id))
                .ToListAsync(cancellationToken);
            db.InventoryMovements.RemoveRange(exactMovements);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (inventoryId.HasValue)
        {
            var testMovements = await db.InventoryMovements
                .Where(item => item.InventoryId == inventoryId.Value)
                .ToListAsync(cancellationToken);
            db.InventoryMovements.RemoveRange(testMovements);
            await db.SaveChangesAsync(cancellationToken);

            var testInventory = await db.Inventories
                .FirstOrDefaultAsync(item => item.Id == inventoryId.Value, cancellationToken);
            if (testInventory is not null)
            {
                db.Inventories.Remove(testInventory);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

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
