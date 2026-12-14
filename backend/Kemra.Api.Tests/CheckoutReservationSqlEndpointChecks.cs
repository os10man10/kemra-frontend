using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Real SQL Server coverage for conditional checkout reservation under concurrency
/// (roadmap Phase 6 completion criterion): distinct idempotency keys racing for the
/// last piece (simple and variant) must produce exactly one order with Reserved == 1
/// and one OrderReserved movement, and a multi-line order that is short on a later
/// line must leave no order, items, events, movements or partial stock change.
/// Uses only the shared SQL gate and the documented disposable test database. Every
/// fixture is test-owned and removed by exact id. Nothing runs without
/// KEMRA_ADMIN_CATALOG_TEST_CONNECTION.
/// </summary>
public static class CheckoutReservationSqlEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  H-03 checkout reservation SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
        await withAppAsync("Development", async (app, client) =>
        {
            using var csrfClient = CreateCookieClient(client);
            var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
            // K-2: seed a stored actor and send its generated id on mutation requests.
            // (Users/AuditLogs are excluded from the baseline counts below.)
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

            var baseline = await CountAffectedTablesAsync(app.Services);

            await checkAsync("SQL H-03 simple-product last-piece race reserves exactly once", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 1);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var inventory = await GetInventoryAsync(app.Services, productId.Value, variantId: null);
                        var payload = CheckoutPayload(
                            new { productId = productId.Value, variantId = (int?)null, quantity = 1 });
                        var first = PostCheckoutAsync(csrfClient, csrfToken, payload, Guid.NewGuid().ToString("N"));
                        var second = PostCheckoutAsync(csrfClient, csrfToken, payload, Guid.NewGuid().ToString("N"));
                        var responses = await Task.WhenAll(first, second);
                        var statuses = responses.Select(item => item.StatusCode).ToList();
                        foreach (var response in responses) response.Dispose();

                        testPassed = statuses.Count(code => code == HttpStatusCode.Created) == 1
                            && statuses.Count(code => code == HttpStatusCode.Conflict) == 1;

                        if (testPassed && inventory is not null)
                        {
                            var after = await GetInventoryAsync(app.Services, productId.Value, variantId: null);
                            var movements = await GetOrderReservedMovementsAsync(app.Services, inventory.Id);
                            var orderCount = await CountOrdersForProductAsync(app.Services, productId.Value, variantId: null);
                            testPassed = after is not null
                                && after.OnHand == 1
                                && after.Reserved == 1
                                && movements.Count == 1
                                && movements[0].OnHandBefore == 1
                                && movements[0].OnHandAfter == 1
                                && movements[0].ReservedBefore == 0
                                && movements[0].ReservedAfter == 1
                                && movements[0].OrderId is not null
                                && orderCount == 1;
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupReservationProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 simple last-piece race", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-03 variant last-piece race reserves exactly once", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateVariantPublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 1);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var inventories = await GetInventoriesByProductAsync(app.Services, productId.Value);
                        var inventory = inventories.SingleOrDefault(item => item.VariantId != null);
                        if (inventory is not null)
                        {
                            var variantId = inventory.VariantId!.Value;
                            var payload = CheckoutPayload(
                                new { productId = productId.Value, variantId = (int?)variantId, quantity = 1 });
                            var first = PostCheckoutAsync(csrfClient, csrfToken, payload, Guid.NewGuid().ToString("N"));
                            var second = PostCheckoutAsync(csrfClient, csrfToken, payload, Guid.NewGuid().ToString("N"));
                            var responses = await Task.WhenAll(first, second);
                            var statuses = responses.Select(item => item.StatusCode).ToList();
                            foreach (var response in responses) response.Dispose();

                            testPassed = statuses.Count(code => code == HttpStatusCode.Created) == 1
                                && statuses.Count(code => code == HttpStatusCode.Conflict) == 1;

                            if (testPassed)
                            {
                                var after = await GetInventoryAsync(app.Services, productId.Value, variantId);
                                var movements = await GetOrderReservedMovementsAsync(app.Services, inventory.Id);
                                var orderCount = await CountOrdersForProductAsync(app.Services, productId.Value, variantId);
                                testPassed = after is not null
                                    && after.OnHand == 1
                                    && after.Reserved == 1
                                    && movements.Count == 1
                                    && movements[0].OnHandBefore == 1
                                    && movements[0].OnHandAfter == 1
                                    && movements[0].ReservedBefore == 0
                                    && movements[0].ReservedAfter == 1
                                    && movements[0].OrderId is not null
                                    && orderCount == 1;
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupReservationProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 variant last-piece race", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-03 multi-line order short on a later line leaves no partial reservation", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? firstProductId = null;
                int? firstCategoryId = null;
                int? secondProductId = null;
                int? secondCategoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var first = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker + "a", onHand: 5);
                    firstProductId = first.ProductId;
                    firstCategoryId = first.CategoryId;
                    var second = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker + "b", onHand: 1);
                    secondProductId = second.ProductId;
                    secondCategoryId = second.CategoryId;

                    if (firstProductId is not null && secondProductId is not null)
                    {
                        var firstInventory = await GetInventoryAsync(app.Services, firstProductId.Value, variantId: null);
                        var secondInventory = await GetInventoryAsync(app.Services, secondProductId.Value, variantId: null);
                        if (firstInventory is not null && secondInventory is not null)
                        {
                            var payload = CheckoutPayload(
                                new { productId = firstProductId.Value, variantId = (int?)null, quantity = 2 },
                                new { productId = secondProductId.Value, variantId = (int?)null, quantity = 2 });
                            using var response = await PostCheckoutAsync(
                                csrfClient, csrfToken, payload, Guid.NewGuid().ToString("N"));

                            var firstAfter = await GetInventoryAsync(app.Services, firstProductId.Value, variantId: null);
                            var secondAfter = await GetInventoryAsync(app.Services, secondProductId.Value, variantId: null);
                            var firstMovements = await GetOrderReservedMovementsAsync(app.Services, firstInventory.Id);
                            var secondMovements = await GetOrderReservedMovementsAsync(app.Services, secondInventory.Id);
                            var firstOrders = await CountOrdersForProductAsync(app.Services, firstProductId.Value, variantId: null);
                            var secondOrders = await CountOrdersForProductAsync(app.Services, secondProductId.Value, variantId: null);

                            testPassed = response.StatusCode == HttpStatusCode.Conflict
                                && firstAfter is not null
                                && firstAfter.OnHand == 5
                                && firstAfter.Reserved == 0
                                && secondAfter is not null
                                && secondAfter.OnHand == 1
                                && secondAfter.Reserved == 0
                                && firstMovements.Count == 0
                                && secondMovements.Count == 0
                                && firstOrders == 0
                                && secondOrders == 0;
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupReservationProductsAsync(
                            app.Services,
                            [firstProductId, secondProductId],
                            [firstCategoryId, secondCategoryId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 multi-line atomicity", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-03 cleanup restores affected table counts to baseline", async () =>
            {
                var final = await CountAffectedTablesAsync(app.Services);
                return baseline.Count == final.Count
                    && baseline.All(pair => final.TryGetValue(pair.Key, out var count) && count == pair.Value);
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
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs, null);
    }

    private static HttpClient CreateCookieClient(HttpClient client) =>
        new(new HttpClientHandler
        {
            UseCookies = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        {
            BaseAddress = client.BaseAddress
        };

    private static async Task<string> GetCsrfTokenAsync(HttpClient client, string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
        request.Headers.Add(TestAuthHandler.RoleHeader, role);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    private static async Task<(int? ProductId, int CategoryId)> CreateSimplePublishedProductAsync(
        IServiceProvider services,
        HttpClient csrfClient,
        string csrfToken,
        string marker,
        int onHand)
    {
        var categoryId = await SeedCategoryAsync(services, marker);
        var payload = new
        {
            title = "H03 " + marker,
            categoryId,
            audienceId = AudienceIds.NotSpecified,
            price = 10m,
            publicationStatus = "draft",
            seoHandle = "h03-" + marker,
            inventoryQuantity = onHand
        };

        var productId = await PostProductAsync(csrfClient, csrfToken, payload);
        if (productId is not null)
        {
            await PublishProductAsync(services, productId.Value);
        }

        return (productId, categoryId);
    }

    private static async Task<(int? ProductId, int CategoryId)> CreateVariantPublishedProductAsync(
        IServiceProvider services,
        HttpClient csrfClient,
        string csrfToken,
        string marker,
        int onHand)
    {
        var categoryId = await SeedCategoryAsync(services, marker);
        var payload = new
        {
            title = "H03 " + marker,
            categoryId,
            audienceId = AudienceIds.NotSpecified,
            price = 10m,
            publicationStatus = "draft",
            seoHandle = "h03-" + marker,
            optionGroups = new[]
            {
                new
                {
                    key = "size",
                    label = "Size",
                    position = 0,
                    values = new[]
                    {
                        new { value = "s", label = "S", swatch = (string?)null, position = 0 }
                    }
                }
            },
            variants = new[]
            {
                new
                {
                    options = new Dictionary<string, string> { ["size"] = "s" },
                    sku = "h03-" + marker + "-s",
                    barcode = (string?)null,
                    price = 10m,
                    compareAtPrice = (decimal?)null,
                    costPerItem = (decimal?)null,
                    isActive = true,
                    inventoryQuantity = onHand
                }
            }
        };

        var productId = await PostProductAsync(csrfClient, csrfToken, payload);
        if (productId is not null)
        {
            await PublishProductAsync(services, productId.Value);
        }

        return (productId, categoryId);
    }

    private static async Task<int> SeedCategoryAsync(IServiceProvider services, string marker)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var category = new Category { Slug = "h03-" + marker, Name = "H03", Position = 0 };
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        return category.Id;
    }

    private static async Task<int?> PostProductAsync(HttpClient csrfClient, string csrfToken, object payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Content = JsonContent.Create(payload);
        using var response = await csrfClient.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            return null;
        }

        var dto = await response.Content.ReadFromJsonAsync<AdminProductListItemDto>();
        return dto?.Id;
    }

    private static async Task PublishProductAsync(IServiceProvider services, int productId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var product = await db.Products.SingleAsync(item => item.Id == productId);
        product.PublicationStatus = "published";
        await db.SaveChangesAsync();
    }

    private static object CheckoutPayload(params object[] items) => new
    {
        customer = new
        {
            fullName = "H03 Checkout Test",
            phone = "01000000000",
            email = "checkout@example.test",
            addressLine1 = "1 Test Street",
            city = "Cairo",
            region = "Cairo",
            country = "Egypt",
            notes = "H03 reservation race test"
        },
        items,
        discountCode = (string?)null,
        paymentMethod = "cash-on-delivery"
    };

    private static async Task<HttpResponseMessage> PostCheckoutAsync(
        HttpClient client,
        string csrfToken,
        object payload,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CatalogEndpoints.CreateOrderRoute);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        // The CSRF token was issued for the test Owner identity; send the same role
        // header so the antiforgery user binding matches on this public endpoint.
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Content = JsonContent.Create(payload);
        return await client.SendAsync(request);
    }

    private static async Task<Inventory?> GetInventoryAsync(
        IServiceProvider services,
        int productId,
        int? variantId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Inventories.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ProductId == productId && item.VariantId == variantId);
    }

    private static async Task<List<Inventory>> GetInventoriesByProductAsync(
        IServiceProvider services,
        int productId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Inventories.AsNoTracking()
            .Where(item => item.ProductId == productId)
            .OrderBy(item => item.Id)
            .ToListAsync();
    }

    private static async Task<List<InventoryMovement>> GetOrderReservedMovementsAsync(
        IServiceProvider services,
        int inventoryId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.InventoryMovements.AsNoTracking()
            .Where(item => item.InventoryId == inventoryId && item.Reason == "OrderReserved")
            .OrderBy(item => item.Id)
            .ToListAsync();
    }

    private static async Task<int> CountOrdersForProductAsync(
        IServiceProvider services,
        int productId,
        int? variantId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Orders.CountAsync(order => order.Items.Any(item =>
            item.ProductId == productId && (variantId == null || item.VariantId == variantId)));
    }

    private static async Task<Dictionary<string, int>> CountAffectedTablesAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Products"] = await db.Products.CountAsync(),
            ["Variants"] = await db.Variants.CountAsync(),
            ["Inventory"] = await db.Inventories.CountAsync(),
            ["InventoryMovements"] = await db.InventoryMovements.CountAsync(),
            ["Categories"] = await db.Categories.CountAsync(),
            ["Orders"] = await db.Orders.CountAsync(),
            ["OrderItems"] = await db.OrderItems.CountAsync(),
            ["OrderEvents"] = await db.OrderEvents.CountAsync(),
            ["OrderCustomerSnapshots"] = await db.OrderCustomerSnapshots.CountAsync(),
            ["ProductOptionGroups"] = await db.ProductOptionGroups.CountAsync(),
            ["ProductOptionValues"] = await db.ProductOptionValues.CountAsync(),
            ["VariantOptionValues"] = await db.VariantOptionValues.CountAsync(),
            ["ProductImages"] = await db.ProductImages.CountAsync(),
            ["ProductCollections"] = await db.ProductCollections.CountAsync()
        };
    }

    /// <summary>
    /// Removes only the exact test-owned products/categories and their dependents in
    /// FK-safe order: movements (restrict on both Inventory and Orders), then order
    /// events/items/snapshots/orders, then inventories, then variant/option rows,
    /// then the product, then its category.
    /// </summary>
    private static async Task CleanupReservationProductsAsync(
        IServiceProvider services,
        IEnumerable<int?> productIds,
        IEnumerable<int?> categoryIds)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        foreach (var productId in productIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var orderIds = await db.Orders.AsNoTracking()
                .Where(item => item.Items.Any(line => line.ProductId == productId))
                .Select(item => item.Id)
                .ToListAsync();
            var inventoryIds = await db.Inventories.AsNoTracking()
                .Where(item => item.ProductId == productId)
                .Select(item => item.Id)
                .ToListAsync();

            if (inventoryIds.Count > 0)
            {
                var movements = await db.InventoryMovements
                    .Where(item => inventoryIds.Contains(item.InventoryId))
                    .ToListAsync();
                db.InventoryMovements.RemoveRange(movements);
                await db.SaveChangesAsync();
            }

            if (orderIds.Count > 0)
            {
                var orderMovements = await db.InventoryMovements
                    .Where(item => item.OrderId.HasValue && orderIds.Contains(item.OrderId.Value))
                    .ToListAsync();
                db.InventoryMovements.RemoveRange(orderMovements);
                await db.SaveChangesAsync();

                var events = await db.OrderEvents
                    .Where(item => orderIds.Contains(item.OrderId))
                    .ToListAsync();
                db.OrderEvents.RemoveRange(events);
                await db.SaveChangesAsync();

                var items = await db.OrderItems
                    .Where(item => orderIds.Contains(item.OrderId))
                    .ToListAsync();
                db.OrderItems.RemoveRange(items);
                await db.SaveChangesAsync();

                var snapshots = await db.OrderCustomerSnapshots
                    .Where(item => orderIds.Contains(item.OrderId))
                    .ToListAsync();
                db.OrderCustomerSnapshots.RemoveRange(snapshots);
                await db.SaveChangesAsync();

                var orders = await db.Orders
                    .Where(item => orderIds.Contains(item.Id))
                    .ToListAsync();
                db.Orders.RemoveRange(orders);
                await db.SaveChangesAsync();
            }

            var inventories = await db.Inventories
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.Inventories.RemoveRange(inventories);
            await db.SaveChangesAsync();

            var variantOptionValues = await db.VariantOptionValues
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.VariantOptionValues.RemoveRange(variantOptionValues);
            await db.SaveChangesAsync();

            var productOptionValues = await db.ProductOptionValues
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.ProductOptionValues.RemoveRange(productOptionValues);
            await db.SaveChangesAsync();

            var variants = await db.Variants
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.Variants.RemoveRange(variants);
            await db.SaveChangesAsync();

            var groups = await db.ProductOptionGroups
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.ProductOptionGroups.RemoveRange(groups);
            await db.SaveChangesAsync();

            var images = await db.ProductImages
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.ProductImages.RemoveRange(images);
            await db.SaveChangesAsync();

            var productCollections = await db.ProductCollections
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            db.ProductCollections.RemoveRange(productCollections);
            await db.SaveChangesAsync();

            var product = await db.Products.FirstOrDefaultAsync(item => item.Id == productId);
            if (product is not null)
            {
                db.Products.Remove(product);
                await db.SaveChangesAsync();
            }
        }

        foreach (var categoryId in categoryIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var category = await db.Categories.FirstOrDefaultAsync(item => item.Id == categoryId);
            if (category is not null)
            {
                db.Categories.Remove(category);
                await db.SaveChangesAsync();
            }
        }
    }

    private static void PreserveExceptions(
        string testName,
        Exception? testException,
        Exception? cleanupException)
    {
        if (testException is not null && cleanupException is not null)
        {
            throw new AggregateException(
                $"{testName} failed and test-owned cleanup also failed.\nOriginal: {testException}\nCleanup: {cleanupException}",
                testException,
                cleanupException);
        }

        if (cleanupException is not null)
        {
            throw new InvalidOperationException($"{testName} test-owned cleanup failed.", cleanupException);
        }

        if (testException is not null)
        {
            ExceptionDispatchInfo.Capture(testException).Throw();
        }
    }
}
