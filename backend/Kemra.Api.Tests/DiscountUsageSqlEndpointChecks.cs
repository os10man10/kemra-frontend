using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Real SQL Server coverage for H-03 global discount usage limits: atomic consumption
/// at order creation, idempotency replay without double-counting, exactly-once
/// restoration on cancellation keyed by DiscountId, and limit/deactivation edits.
/// Uses only the shared SQL gate and the documented disposable test database. Every
/// fixture is test-owned and removed by exact id. Nothing runs without
/// KEMRA_ADMIN_CATALOG_TEST_CONNECTION.
/// </summary>
public static class DiscountUsageSqlEndpointChecks
{
    public static Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync) =>
        RunPartitionAsync(checkAsync, withAppAsync, _ => true);

    public static Task RunGroupAAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync) =>
        RunPartitionAsync(checkAsync, withAppAsync,
            scenario => scenario is "unlimited" or "limit" or "historical");

    public static Task RunGroupBAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync) =>
        RunPartitionAsync(checkAsync, withAppAsync,
            scenario => scenario is "race" or "replay" or "stockrace");

    public static Task RunGroupCAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync) =>
        RunPartitionAsync(checkAsync, withAppAsync,
            scenario => scenario is "cancel" or "rename" or "deactivate" or "restorefailure");

    private static async Task RunPartitionAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync,
        Func<string, bool> includeScenario)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  H-03 discount usage SQL Server checks: {gate.Reason}.");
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

            if (includeScenario("unlimited"))
            {
            await checkAsync("SQL H-03 unlimited code increments UsageCount on every checkout", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 10);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03U" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: null);

                    if (productId is not null)
                    {
                        var first = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var second = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var discount = await GetDiscountAsync(app.Services, discountId.Value);
                        var validation = await ValidateDiscountAsync(csrfClient, code);
                        testPassed = first.Status == HttpStatusCode.Created
                            && second.Status == HttpStatusCode.Created
                            && discount.UsageCount == 2
                            && discount.MaxUsageCount is null
                            && validation.Valid;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 unlimited usage counting", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("limit"))
            {
            await checkAsync("SQL H-03 reaching the limit rejects validation and checkout without consuming", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 10);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03L" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 1);

                    if (productId is not null)
                    {
                        var first = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var validation = await ValidateDiscountAsync(csrfClient, code);
                        var second = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var discount = await GetDiscountAsync(app.Services, discountId.Value);
                        testPassed = first.Status == HttpStatusCode.Created
                            && !validation.Valid
                            && validation.Message == "This discount code is not valid."
                            && second.Status == HttpStatusCode.BadRequest
                            && discount.UsageCount == 1;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 usage limit reached", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("race"))
            {
            await checkAsync("SQL H-03 concurrent checkouts racing for the last use consume it exactly once", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 10);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03R" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 1);

                    if (productId is not null)
                    {
                        var first = CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var second = CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var results = await Task.WhenAll(first, second);
                        var discount = await GetDiscountAsync(app.Services, discountId.Value);
                        var orderCount = await CountOrdersForProductAsync(app.Services, productId.Value);
                        testPassed = results.Count(result => result.Status == HttpStatusCode.Created) == 1
                            && results.Count(result => result.Status == HttpStatusCode.BadRequest) == 1
                            && discount.UsageCount == 1
                            && orderCount == 1;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 last-usage race", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("replay"))
            {
            await checkAsync("SQL H-03 idempotency replay does not recount and hash mismatch does not consume", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;
                var key = Guid.NewGuid().ToString("N");

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 10);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03I" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 10);

                    if (productId is not null)
                    {
                        var first = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, key, quantity: 1);
                        var replay = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, key, quantity: 1);
                        var changed = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, key, quantity: 2);
                        var discount = await GetDiscountAsync(app.Services, discountId.Value);
                        testPassed = first.Status == HttpStatusCode.Created
                            && replay.Status == HttpStatusCode.OK
                            && replay.OrderNumber == first.OrderNumber
                            && changed.Status == HttpStatusCode.Conflict
                            && discount.UsageCount == 1;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 idempotency replay counting", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("cancel"))
            {
            await checkAsync("SQL H-03 cancelling an unpaid order restores usage exactly once", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03C" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 1);

                    if (productId is not null)
                    {
                        var checkout = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var adminOrder = checkout.OrderNumber is null
                            ? null
                            : await GetAdminOrderAsync(csrfClient, checkout.OrderNumber);
                        testPassed = checkout.Status == HttpStatusCode.Created && adminOrder is not null;

                        if (testPassed)
                        {
                            using var cancelResponse = await CancelOrderAsync(
                                csrfClient, csrfToken, adminOrder!.Value.Id, adminOrder.Value.ETag);
                            var afterCancel = await GetDiscountAsync(app.Services, discountId!.Value);
                            testPassed = cancelResponse.StatusCode == HttpStatusCode.OK && afterCancel.UsageCount == 0;

                            if (testPassed)
                            {
                                var again = await GetAdminOrderAsync(csrfClient, checkout.OrderNumber!);
                                if (again is not null)
                                {
                                    using var repeatResponse = await CancelOrderAsync(
                                        csrfClient, csrfToken, again.Value.Id, again.Value.ETag);
                                    var afterRepeat = await GetDiscountAsync(app.Services, discountId.Value);
                                    testPassed = repeatResponse.StatusCode == HttpStatusCode.OK && afterRepeat.UsageCount == 0;
                                }
                            }

                            if (testPassed)
                            {
                                var recheckout = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                                var afterRecheckout = await GetDiscountAsync(app.Services, discountId!.Value);
                                testPassed = recheckout.Status == HttpStatusCode.Created && afterRecheckout.UsageCount == 1;
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 cancel restores once", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("rename"))
            {
            await checkAsync("SQL H-03 renaming the code still restores usage by DiscountId on cancel", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var oldCode = "H03O" + marker[..8].ToUpperInvariant();
                    var newCode = "H03N" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, oldCode, maxUsageCount: 1);

                    if (productId is not null)
                    {
                        var checkout = await CheckoutAsync(csrfClient, csrfToken, productId.Value, oldCode, Guid.NewGuid().ToString("N"));
                        var renamed = await PutDiscountAsync(
                            csrfClient, csrfToken, discountId.Value, newCode, isActive: true, maxUsageCount: 1);
                        var afterRename = await GetDiscountAsync(app.Services, discountId.Value);
                        testPassed = checkout.Status == HttpStatusCode.Created
                            && renamed == HttpStatusCode.OK
                            && afterRename.Code == newCode
                            && afterRename.UsageCount == 1;

                        if (testPassed && checkout.OrderNumber is not null)
                        {
                            var adminOrder = await GetAdminOrderAsync(csrfClient, checkout.OrderNumber);
                            if (adminOrder is not null)
                            {
                                using var cancelResponse = await CancelOrderAsync(
                                    csrfClient, csrfToken, adminOrder.Value.Id, adminOrder.Value.ETag);
                                var afterCancel = await GetDiscountAsync(app.Services, discountId.Value);
                                testPassed = cancelResponse.StatusCode == HttpStatusCode.OK && afterCancel.UsageCount == 0;
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 rename keeps DiscountId restoration", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("deactivate"))
            {
            await checkAsync("SQL H-03 deactivation, reactivation and limit edits follow UsageCount", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 10);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03D" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 5);

                    if (productId is not null)
                    {
                        var first = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var second = await CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        testPassed = first.Status == HttpStatusCode.Created && second.Status == HttpStatusCode.Created;

                        if (testPassed)
                        {
                            var deactivated = await PutDiscountAsync(csrfClient, csrfToken, discountId!.Value, code, isActive: false, maxUsageCount: 5);
                            var inactiveValidation = await ValidateDiscountAsync(csrfClient, code);
                            var reactivated = await PutDiscountAsync(csrfClient, csrfToken, discountId.Value, code, isActive: true, maxUsageCount: 5);
                            var activeValidation = await ValidateDiscountAsync(csrfClient, code);
                            var lowered = await PutDiscountAsync(csrfClient, csrfToken, discountId.Value, code, isActive: true, maxUsageCount: 1);
                            var loweredValidation = await ValidateDiscountAsync(csrfClient, code);
                            var raised = await PutDiscountAsync(csrfClient, csrfToken, discountId.Value, code, isActive: true, maxUsageCount: 3);
                            var raisedValidation = await ValidateDiscountAsync(csrfClient, code);
                            var discount = await GetDiscountAsync(app.Services, discountId.Value);
                            testPassed = deactivated == HttpStatusCode.OK
                                && !inactiveValidation.Valid
                                && reactivated == HttpStatusCode.OK
                                && activeValidation.Valid
                                && lowered == HttpStatusCode.OK
                                && !loweredValidation.Valid
                                && loweredValidation.Message == "This discount code is not valid."
                                && raised == HttpStatusCode.OK
                                && raisedValidation.Valid
                                && discount.UsageCount == 2;
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 deactivate/limit edits", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("historical"))
            {
            await checkAsync("SQL H-03 historical order with null DiscountId cancels without decrementing", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? discountId = null;
                int? historicalOrderId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var code = "H03H" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 1);
                    var orderNumber = "KMR-" + marker[..12].ToUpperInvariant();
                    historicalOrderId = await SeedHistoricalOrderAsync(app.Services, orderNumber, code);

                    var adminOrder = await GetAdminOrderAsync(csrfClient, orderNumber);
                    if (adminOrder is not null)
                    {
                        using var cancelResponse = await CancelOrderAsync(
                            csrfClient, csrfToken, adminOrder.Value.Id, adminOrder.Value.ETag);
                        var discount = await GetDiscountAsync(app.Services, discountId!.Value);
                        testPassed = cancelResponse.StatusCode == HttpStatusCode.OK && discount.UsageCount == 0;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupUsageDataAsync(
                            app.Services, [], [], [discountId], [historicalOrderId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 historical order cancel", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("stockrace"))
            {
            await checkAsync("SQL H-03 stock race loser rolls back its discount increment", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 1);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03S" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 10);

                    if (productId is not null)
                    {
                        var first = CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var second = CheckoutAsync(csrfClient, csrfToken, productId.Value, code, Guid.NewGuid().ToString("N"));
                        var results = await Task.WhenAll(first, second);
                        var discount = await GetDiscountAsync(app.Services, discountId!.Value);
                        var orderCount = await CountOrdersForProductAsync(app.Services, productId.Value);
                        using var scope = app.Services.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var inventory = await db.Inventories.AsNoTracking()
                            .SingleAsync(item => item.ProductId == productId.Value && item.VariantId == null);
                        testPassed = results.Count(result => result.Status == HttpStatusCode.Created) == 1
                            && results.Count(result => result.Status == HttpStatusCode.Conflict) == 1
                            && discount.UsageCount == 1
                            && inventory.OnHand == 1
                            && inventory.Reserved == 1
                            && orderCount == 1;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupUsageDataAsync(app.Services, [productId], [categoryId], [discountId], []); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 stock race increment rollback", testException, cleanupException);
                return testPassed;
            });
            }

            if (includeScenario("restorefailure"))
            {
            await checkAsync("SQL H-03 failed usage restoration rolls back the whole cancellation", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                int? discountId = null;
                int? orderId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimplePublishedProductAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;
                    var code = "H03F" + marker[..8].ToUpperInvariant();
                    discountId = await SeedDiscountAsync(app.Services, code, maxUsageCount: 1);
                    var orderNumber = "KMR-" + marker[..12].ToUpperInvariant();
                    orderId = await SeedHistoricalOrderAsync(app.Services, orderNumber, code, discountId!.Value);

                    using (var scope = app.Services.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        db.OrderItems.Add(new OrderItem
                        {
                            OrderId = orderId.Value,
                            ProductId = productId!.Value,
                            VariantId = null,
                            ProductNameSnapshot = "H03 drift product",
                            OptionsSnapshot = "{}",
                            UnitPriceSnapshot = 10m,
                            Quantity = 1,
                            DiscountAmountSnapshot = 0m,
                            LineTotalSnapshot = 10m
                        });
                        var inventory = await db.Inventories.SingleAsync(
                            item => item.ProductId == productId.Value && item.VariantId == null);
                        inventory.Reserved = 1;
                        await db.SaveChangesAsync();
                    }

                    var adminOrder = await GetAdminOrderAsync(csrfClient, orderNumber);
                    if (adminOrder is not null)
                    {
                        using var cancelResponse = await CancelOrderAsync(
                            csrfClient, csrfToken, adminOrder.Value.Id, adminOrder.Value.ETag);
                        var discount = await GetDiscountAsync(app.Services, discountId!.Value);
                        using var verifyScope = app.Services.CreateScope();
                        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var orderAfter = await verifyDb.Orders.AsNoTracking()
                            .SingleAsync(item => item.Id == orderId!.Value);
                        var inventoryAfter = await verifyDb.Inventories.AsNoTracking()
                            .SingleAsync(item => item.ProductId == productId!.Value && item.VariantId == null);
                        var cancelMovements = await verifyDb.InventoryMovements.CountAsync(
                            item => item.OrderId == orderId.Value && item.Reason == "OrderCancelled");
                        testPassed = cancelResponse.StatusCode == HttpStatusCode.ServiceUnavailable
                            && discount.UsageCount == 0
                            && orderAfter.OrderStatus == "New"
                            && inventoryAfter.Reserved == 1
                            && cancelMovements == 0;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupUsageDataAsync(
                            app.Services, [productId], [categoryId], [discountId], [orderId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-03 restoration failure rollback", testException, cleanupException);
                return testPassed;
            });
            }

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
        int categoryId;
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
            var category = new Category { Slug = "h03u-" + marker, Name = "H03", Position = 0 };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            categoryId = category.Id;
        }

        var payload = new
        {
            title = "H03 " + marker,
            categoryId,
            audienceId = AudienceIds.NotSpecified,
            price = 10m,
            publicationStatus = "draft",
            seoHandle = "h03u-" + marker,
            inventoryQuantity = onHand
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.ProductsRoute);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Content = JsonContent.Create(payload);
        using var response = await csrfClient.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            return (null, categoryId);
        }

        var dto = await response.Content.ReadFromJsonAsync<AdminProductListItemDto>();
        if (dto is not null)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
            var product = await db.Products.SingleAsync(item => item.Id == dto.Id);
            product.PublicationStatus = "published";
            await db.SaveChangesAsync();
        }

        return (dto?.Id, categoryId);
    }

    private static async Task<int> SeedDiscountAsync(
        IServiceProvider services,
        string code,
        int? maxUsageCount)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var discount = new Discount
        {
            Code = code,
            DiscountType = "percentage",
            Value = 10m,
            MinimumSubtotal = 0m,
            IsActive = true,
            MaxUsageCount = maxUsageCount,
            UsageCount = 0
        };
        db.Discounts.Add(discount);
        await db.SaveChangesAsync();
        return discount.Id;
    }

    private static async Task<int> SeedHistoricalOrderAsync(
        IServiceProvider services,
        string orderNumber,
        string discountCode,
        int? discountId = null)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var order = new Order
        {
            OrderNumber = orderNumber,
            CurrencyCode = "EGP",
            Subtotal = 100m,
            DiscountAmount = 10m,
            DiscountCodeSnapshot = discountCode,
            DiscountId = discountId,
            ShippingAmount = 0m,
            TaxAmount = 0m,
            TotalAmount = 90m,
            OrderStatus = "New",
            PaymentStatus = "Pending",
            FulfillmentStatus = "Unfulfilled",
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            RequestHash = new string('a', 64),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private static async Task<Discount> GetDiscountAsync(IServiceProvider services, int discountId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Discounts.AsNoTracking().SingleAsync(item => item.Id == discountId);
    }

    private static async Task<(HttpStatusCode Status, string? OrderNumber)> CheckoutAsync(
        HttpClient client,
        string csrfToken,
        int productId,
        string discountCode,
        string idempotencyKey,
        int quantity = 1)
    {
        var payload = new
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
                notes = "H03 discount usage test"
            },
            items = new[] { new { productId, variantId = (int?)null, quantity } },
            discountCode,
            paymentMethod = "cash-on-delivery"
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, CatalogEndpoints.CreateOrderRoute);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        // The CSRF token was issued for the test Owner identity; send the same role
        // header so the antiforgery user binding matches on this public endpoint.
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Content = JsonContent.Create(payload);
        using var response = await client.SendAsync(request);
        string? orderNumber = null;
        if (response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK)
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            orderNumber = GetStringIgnoreCase(document.RootElement, "orderNumber");
        }

        return (response.StatusCode, orderNumber);
    }

    private static async Task<(bool Valid, string Message)> ValidateDiscountAsync(
        HttpClient client,
        string code)
    {
        var url = CatalogEndpoints.ValidateDiscountRoute
            + $"?code={Uri.EscapeDataString(code)}&subtotal=100";
        using var response = await client.GetAsync(url);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (false, string.Empty);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var valid = document.RootElement.TryGetProperty("valid", out var validProperty) && validProperty.GetBoolean();
        var message = GetStringIgnoreCase(document.RootElement, "message") ?? string.Empty;
        return (valid, message);
    }

    private static async Task<HttpStatusCode> PutDiscountAsync(
        HttpClient csrfClient,
        string csrfToken,
        int discountId,
        string code,
        bool isActive,
        int? maxUsageCount)
    {
        var payload = new
        {
            code,
            discountType = "percentage",
            value = 10m,
            minimumSubtotal = 0m,
            startsAt = (DateOnly?)null,
            endsAt = (DateOnly?)null,
            isActive,
            maxUsageCount
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            AdminEndpointGroups.AdminPrefix + $"/discounts/{discountId}");
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Content = JsonContent.Create(payload);
        using var response = await csrfClient.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task<(int Id, string ETag)?> GetAdminOrderAsync(
        HttpClient client,
        string orderNumber)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            AdminEndpointGroups.AdminPrefix + "/orders");
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        using var response = await client.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return null;
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (string.Equals(GetStringIgnoreCase(item, "orderNumber"), orderNumber, StringComparison.Ordinal))
            {
                var id = item.TryGetProperty("id", out var idProperty) ? idProperty.GetInt32() : 0;
                var etag = GetStringIgnoreCase(item, "etag") ?? string.Empty;
                return (id, etag);
            }
        }

        return null;
    }

    private static async Task<HttpResponseMessage> CancelOrderAsync(
        HttpClient csrfClient,
        string csrfToken,
        int orderId,
        string etag)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            AdminEndpointGroups.AdminPrefix + $"/orders/{orderId}");
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.Content = JsonContent.Create(new { orderStatus = "Cancelled" });
        return await csrfClient.SendAsync(request);
    }

    private static async Task<int> CountOrdersForProductAsync(IServiceProvider services, int productId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Orders.CountAsync(order => order.Items.Any(item => item.ProductId == productId));
    }

    private static string? GetStringIgnoreCase(JsonElement element, string propertyName)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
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
            ["Discounts"] = await db.Discounts.CountAsync(),
            ["ProductOptionGroups"] = await db.ProductOptionGroups.CountAsync(),
            ["ProductOptionValues"] = await db.ProductOptionValues.CountAsync(),
            ["VariantOptionValues"] = await db.VariantOptionValues.CountAsync(),
            ["ProductImages"] = await db.ProductImages.CountAsync(),
            ["ProductCollections"] = await db.ProductCollections.CountAsync()
        };
    }

    /// <summary>
    /// Removes only exact test-owned rows in FK-safe order: movements, then order
    /// dependents and orders, then discounts (restrict target of Orders.DiscountId),
    /// then inventories and remaining product rows, then categories.
    /// </summary>
    private static async Task CleanupUsageDataAsync(
        IServiceProvider services,
        IEnumerable<int?> productIds,
        IEnumerable<int?> categoryIds,
        IEnumerable<int?> discountIds,
        IEnumerable<int?> extraOrderIds)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        var extraIds = extraOrderIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        if (extraIds.Count > 0)
        {
            var extraMovements = await db.InventoryMovements
                .Where(item => item.OrderId.HasValue && extraIds.Contains(item.OrderId.Value))
                .ToListAsync();
            db.InventoryMovements.RemoveRange(extraMovements);
            await db.SaveChangesAsync();

            var extraEvents = await db.OrderEvents.Where(item => extraIds.Contains(item.OrderId)).ToListAsync();
            db.OrderEvents.RemoveRange(extraEvents);
            await db.SaveChangesAsync();

            var extraItems = await db.OrderItems.Where(item => extraIds.Contains(item.OrderId)).ToListAsync();
            db.OrderItems.RemoveRange(extraItems);
            await db.SaveChangesAsync();

            var extraSnapshots = await db.OrderCustomerSnapshots.Where(item => extraIds.Contains(item.OrderId)).ToListAsync();
            db.OrderCustomerSnapshots.RemoveRange(extraSnapshots);
            await db.SaveChangesAsync();

            var extraOrders = await db.Orders.Where(item => extraIds.Contains(item.Id)).ToListAsync();
            db.Orders.RemoveRange(extraOrders);
            await db.SaveChangesAsync();
        }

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

                var events = await db.OrderEvents.Where(item => orderIds.Contains(item.OrderId)).ToListAsync();
                db.OrderEvents.RemoveRange(events);
                await db.SaveChangesAsync();

                var items = await db.OrderItems.Where(item => orderIds.Contains(item.OrderId)).ToListAsync();
                db.OrderItems.RemoveRange(items);
                await db.SaveChangesAsync();

                var snapshots = await db.OrderCustomerSnapshots.Where(item => orderIds.Contains(item.OrderId)).ToListAsync();
                db.OrderCustomerSnapshots.RemoveRange(snapshots);
                await db.SaveChangesAsync();

                var orders = await db.Orders.Where(item => orderIds.Contains(item.Id)).ToListAsync();
                db.Orders.RemoveRange(orders);
                await db.SaveChangesAsync();
            }

            var inventories = await db.Inventories.Where(item => item.ProductId == productId).ToListAsync();
            db.Inventories.RemoveRange(inventories);
            await db.SaveChangesAsync();

            var variantOptionValues = await db.VariantOptionValues.Where(item => item.ProductId == productId).ToListAsync();
            db.VariantOptionValues.RemoveRange(variantOptionValues);
            await db.SaveChangesAsync();

            var productOptionValues = await db.ProductOptionValues.Where(item => item.ProductId == productId).ToListAsync();
            db.ProductOptionValues.RemoveRange(productOptionValues);
            await db.SaveChangesAsync();

            var variants = await db.Variants.Where(item => item.ProductId == productId).ToListAsync();
            db.Variants.RemoveRange(variants);
            await db.SaveChangesAsync();

            var groups = await db.ProductOptionGroups.Where(item => item.ProductId == productId).ToListAsync();
            db.ProductOptionGroups.RemoveRange(groups);
            await db.SaveChangesAsync();

            var images = await db.ProductImages.Where(item => item.ProductId == productId).ToListAsync();
            db.ProductImages.RemoveRange(images);
            await db.SaveChangesAsync();

            var productCollections = await db.ProductCollections.Where(item => item.ProductId == productId).ToListAsync();
            db.ProductCollections.RemoveRange(productCollections);
            await db.SaveChangesAsync();

            var product = await db.Products.FirstOrDefaultAsync(item => item.Id == productId);
            if (product is not null)
            {
                db.Products.Remove(product);
                await db.SaveChangesAsync();
            }
        }

        foreach (var discountId in discountIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var discount = await db.Discounts.FirstOrDefaultAsync(item => item.Id == discountId);
            if (discount is not null)
            {
                db.Discounts.Remove(discount);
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
