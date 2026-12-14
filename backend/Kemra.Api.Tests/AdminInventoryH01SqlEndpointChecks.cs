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
/// Real SQL Server coverage for the H-01 inventory behaviors that the no-SQL unit suite can only
/// model: opening stock, actual/no-op changes, Reserved preservation, inventory ETag rejection,
/// rowversion concurrency and multi-row batch atomicity. Uses only the shared SQL gate and the
/// documented disposable test database. Every fixture is test-owned and removed by exact id.
/// Nothing runs without KEMRA_ADMIN_CATALOG_TEST_CONNECTION.
/// Deterministic mid-transaction DB-failure rollback is NOT proven here: the harness has no safe
/// fault-injection hook, so batch atomicity covers validation-before-apply and rollback wiring
/// (catch order + explicit rollback) is covered by the no-SQL unit checks instead.
/// </summary>
public static class AdminInventoryH01SqlEndpointChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.Evaluate(connection);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  H-01 inventory SQL Server checks: {gate.Reason}.");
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

            // Counts for every table this suite can touch. The last check must return to this
            // baseline; per-check finally blocks remove only the exact ids they created.
            var baseline = await CountAffectedTablesAsync(app.Services);

            await checkAsync("SQL H-01 opening stock creates exactly one InitialStock movement", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimpleProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 7);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    var inventory = productId is null
                        ? null
                        : await GetProductLevelInventoryAsync(app.Services, productId.Value);
                    var movements = inventory is null
                        ? new List<InventoryMovement>()
                        : await GetMovementsAsync(app.Services, inventory.Id);

                    testPassed = inventory is not null
                        && inventory.OnHand == 7
                        && inventory.Reserved == 0
                        && movements.Count == 1
                        && movements[0].Reason == AdminCatalogEndpoints.InitialStockMovementReason
                        && movements[0].OnHandBefore == 0
                        && movements[0].OnHandAfter == 7
                        && movements[0].ReservedBefore == 0
                        && movements[0].ReservedAfter == 0
                        && movements[0].BatchId is null;
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 opening stock", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 actual OnHand change creates one AdminAdjustment movement with before/after", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimpleProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    var inventory = productId is null
                        ? null
                        : await GetProductLevelInventoryAsync(app.Services, productId.Value);
                    if (inventory is not null)
                    {
                        var etag = FormatInventoryTag(inventory.RowVersion);
                        using var response = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                        {
                            changes = new[]
                            {
                                new
                                {
                                    productId = productId!.Value,
                                    variantId = (int?)null,
                                    onHand = 9,
                                    reason = "Inventory count",
                                    note = "h01 change",
                                    inventoryETag = etag
                                }
                            }
                        });

                        testPassed = response.StatusCode == HttpStatusCode.OK;
                        if (testPassed)
                        {
                            var updated = await GetProductLevelInventoryAsync(app.Services, productId!.Value);
                            var movements = await GetMovementsAsync(app.Services, inventory.Id);
                            var movement = movements.OrderBy(item => item.Id).LastOrDefault();
                            testPassed = updated is not null
                                && updated.OnHand == 9
                                && updated.Reserved == 0
                                && movements.Count == 2
                                && movement is not null
                                && movement.Reason == AdminCatalogEndpoints.AdminAdjustmentMovementReason
                                && movement.OnHandBefore == 5
                                && movement.OnHandAfter == 9
                                && movement.ReservedBefore == 0
                                && movement.ReservedAfter == 0
                                && movement.Note == "h01 change"
                                && movement.BatchId is not null;
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 actual OnHand change", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 no-op OnHand update creates no extra movement", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimpleProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    var inventory = productId is null
                        ? null
                        : await GetProductLevelInventoryAsync(app.Services, productId.Value);
                    if (inventory is not null)
                    {
                        var etag = FormatInventoryTag(inventory.RowVersion);
                        using var response = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                        {
                            changes = new[]
                            {
                                new
                                {
                                    productId = productId!.Value,
                                    variantId = (int?)null,
                                    onHand = 5,
                                    reason = "Inventory count",
                                    note = (string?)null,
                                    inventoryETag = etag
                                }
                            }
                        });

                        var updated = await GetProductLevelInventoryAsync(app.Services, productId!.Value);
                        var movements = await GetMovementsAsync(app.Services, inventory.Id);
                        testPassed = response.StatusCode == HttpStatusCode.OK
                            && updated is not null
                            && updated.OnHand == 5
                            && movements.Count == 1
                            && movements[0].Reason == AdminCatalogEndpoints.InitialStockMovementReason;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 no-op OnHand update", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 manual adjustment preserves Reserved and rejects OnHand below Reserved", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                (int ProductId, int CategoryId, int InventoryId)? seeded = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    seeded = await SeedProductWithInventoryAsync(
                        app.Services, marker, onHand: 4, reserved: 2);
                    var inventory = await GetProductLevelInventoryAsync(app.Services, seeded.Value.ProductId);
                    if (inventory is not null)
                    {
                        var etag = FormatInventoryTag(inventory.RowVersion);
                        using (var validResponse = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                        {
                            changes = new[]
                            {
                                new
                                {
                                    productId = seeded.Value.ProductId,
                                    variantId = (int?)null,
                                    onHand = 6,
                                    reason = "Inventory correction",
                                    note = "h01 reserved",
                                    inventoryETag = etag
                                }
                            }
                        }))
                        {
                            testPassed = validResponse.StatusCode == HttpStatusCode.OK;
                        }

                        if (testPassed)
                        {
                            var updated = await GetProductLevelInventoryAsync(app.Services, seeded.Value.ProductId);
                            var movements = await GetMovementsAsync(app.Services, seeded.Value.InventoryId);
                            testPassed = updated is not null
                                && updated.OnHand == 6
                                && updated.Reserved == 2
                                && movements.Count == 1
                                && movements[0].OnHandBefore == 4
                                && movements[0].OnHandAfter == 6
                                && movements[0].ReservedBefore == 2
                                && movements[0].ReservedAfter == 2;

                            if (testPassed)
                            {
                                var currentTag = FormatInventoryTag(updated!.RowVersion);
                                using var invalidResponse = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                                {
                                    changes = new[]
                                    {
                                        new
                                        {
                                            productId = seeded.Value.ProductId,
                                            variantId = (int?)null,
                                            onHand = 1,
                                            reason = "Inventory correction",
                                            note = (string?)null,
                                            inventoryETag = currentTag
                                        }
                                    }
                                });

                                var detail = await ReadDetailAsync(invalidResponse);
                                var afterReject = await GetProductLevelInventoryAsync(app.Services, seeded.Value.ProductId);
                                var movementsAfterReject = await GetMovementsAsync(app.Services, seeded.Value.InventoryId);
                                testPassed = invalidResponse.StatusCode == HttpStatusCode.Conflict
                                    && detail == "On-hand stock cannot be lower than reserved stock."
                                    && afterReject is not null
                                    && afterReject.OnHand == 6
                                    && afterReject.Reserved == 2
                                    && movementsAfterReject.Count == 1;
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupInventoryProductsAsync(
                            app.Services,
                            [seeded?.ProductId],
                            [seeded?.CategoryId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 Reserved invariant", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 stale or missing inventory ETag is rejected without changing stock", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimpleProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    var inventory = productId is null
                        ? null
                        : await GetProductLevelInventoryAsync(app.Services, productId.Value);
                    if (inventory is not null)
                    {
                        var staleTag = Convert.ToBase64String(new byte[8]);
                        using (var staleResponse = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                        {
                            changes = new[]
                            {
                                new
                                {
                                    productId = productId!.Value,
                                    variantId = (int?)null,
                                    onHand = 8,
                                    reason = "Inventory count",
                                    note = (string?)null,
                                    inventoryETag = staleTag
                                }
                            }
                        }))
                        {
                            var detail = await ReadDetailAsync(staleResponse);
                            testPassed = staleResponse.StatusCode == HttpStatusCode.Conflict
                                && detail == "Inventory changed in another session. Reload and retry.";
                        }

                        if (testPassed)
                        {
                            using var missingResponse = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                            {
                                changes = new[]
                                {
                                    new
                                    {
                                        productId = productId!.Value,
                                        variantId = (int?)null,
                                        onHand = 8,
                                        reason = "Inventory count",
                                        note = (string?)null,
                                        inventoryETag = (string?)null
                                    }
                                }
                            });

                            var missingDetail = await ReadDetailAsync(missingResponse);
                            var unchanged = await GetProductLevelInventoryAsync(app.Services, productId!.Value);
                            var movements = await GetMovementsAsync(app.Services, inventory.Id);
                            testPassed = missingResponse.StatusCode == HttpStatusCode.Conflict
                                && missingDetail == "Inventory ETag is required for an existing row. Reload and retry."
                                && unchanged is not null
                                && unchanged.OnHand == 5
                                && movements.Count == 1;
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 stale inventory ETag", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 concurrent DbContext updates do not silently overwrite each other", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                (int ProductId, int CategoryId, int InventoryId)? seeded = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    seeded = await SeedProductWithInventoryAsync(
                        app.Services, marker, onHand: 10, reserved: 0);

                    using (var firstScope = app.Services.CreateScope())
                    using (var secondScope = app.Services.CreateScope())
                    {
                        var firstDb = firstScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var secondDb = secondScope.ServiceProvider.GetRequiredService<KemraDbContext>();

                        var first = await firstDb.Inventories.SingleAsync(
                            item => item.Id == seeded.Value.InventoryId);
                        var second = await secondDb.Inventories.SingleAsync(
                            item => item.Id == seeded.Value.InventoryId);

                        first.OnHand = 11;
                        first.UpdatedAt = DateTimeOffset.UtcNow;
                        await firstDb.SaveChangesAsync();

                        second.OnHand = 12;
                        second.UpdatedAt = DateTimeOffset.UtcNow;
                        var concurrencyRejected = false;
                        try
                        {
                            await secondDb.SaveChangesAsync();
                        }
                        catch (DbUpdateConcurrencyException)
                        {
                            concurrencyRejected = true;
                        }

                        using var verifyScope = app.Services.CreateScope();
                        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var persisted = await verifyDb.Inventories.AsNoTracking()
                            .SingleAsync(item => item.Id == seeded.Value.InventoryId);

                        testPassed = concurrencyRejected && persisted.OnHand == 11;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupInventoryProductsAsync(
                            app.Services,
                            [seeded?.ProductId],
                            [seeded?.CategoryId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 concurrent update", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 failed multi-row batch leaves no partial changes or movements", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                (int ProductId, int CategoryId, int InventoryId)? firstSeed = null;
                (int ProductId, int CategoryId, int InventoryId)? secondSeed = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    firstSeed = await SeedProductWithInventoryAsync(
                        app.Services, marker + "-a", onHand: 5, reserved: 0);
                    secondSeed = await SeedProductWithInventoryAsync(
                        app.Services, marker + "-b", onHand: 5, reserved: 3);

                    var firstInventory = await GetProductLevelInventoryAsync(app.Services, firstSeed.Value.ProductId);
                    var secondInventory = await GetProductLevelInventoryAsync(app.Services, secondSeed.Value.ProductId);
                    if (firstInventory is not null && secondInventory is not null)
                    {
                        using var response = await PutAdjustmentsAsync(csrfClient, csrfToken, new
                        {
                            changes = new[]
                            {
                                new
                                {
                                    productId = firstSeed.Value.ProductId,
                                    variantId = (int?)null,
                                    onHand = 8,
                                    reason = "Inventory count",
                                    note = (string?)null,
                                    inventoryETag = FormatInventoryTag(firstInventory.RowVersion)
                                },
                                new
                                {
                                    productId = secondSeed.Value.ProductId,
                                    variantId = (int?)null,
                                    onHand = 1,
                                    reason = "Inventory count",
                                    note = (string?)null,
                                    inventoryETag = FormatInventoryTag(secondInventory.RowVersion)
                                }
                            }
                        });

                        var detail = await ReadDetailAsync(response);
                        var firstAfter = await GetProductLevelInventoryAsync(app.Services, firstSeed.Value.ProductId);
                        var secondAfter = await GetProductLevelInventoryAsync(app.Services, secondSeed.Value.ProductId);
                        var firstMovements = await GetMovementsAsync(app.Services, firstSeed.Value.InventoryId);
                        var secondMovements = await GetMovementsAsync(app.Services, secondSeed.Value.InventoryId);

                        testPassed = response.StatusCode == HttpStatusCode.Conflict
                            && detail == "On-hand stock cannot be lower than reserved stock."
                            && firstAfter is not null && firstAfter.OnHand == 5
                            && secondAfter is not null && secondAfter.OnHand == 5
                            && firstMovements.Count == 0
                            && secondMovements.Count == 0;
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupInventoryProductsAsync(
                            app.Services,
                            [firstSeed?.ProductId, secondSeed?.ProductId],
                            [firstSeed?.CategoryId, secondSeed?.CategoryId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 batch atomicity", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 variant opening stock creates one InitialStock movement per variant", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateVariantProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var inventories = await GetInventoriesByProductAsync(app.Services, productId.Value);
                        var variantInventories = inventories
                            .Where(item => item.VariantId != null)
                            .OrderBy(item => item.VariantId)
                            .ToList();
                        testPassed = inventories.Count == 2
                            && inventories.All(item => item.VariantId != null)
                            && variantInventories.Select(item => item.OnHand).OrderBy(qty => qty).SequenceEqual([3, 4]);

                        if (testPassed)
                        {
                            foreach (var inventory in variantInventories)
                            {
                                var movements = await GetMovementsAsync(app.Services, inventory.Id);
                                testPassed = testPassed
                                    && inventory.Reserved == 0
                                    && movements.Count == 1
                                    && movements[0].Reason == AdminCatalogEndpoints.InitialStockMovementReason
                                    && movements[0].OnHandBefore == 0
                                    && movements[0].OnHandAfter == inventory.OnHand
                                    && movements[0].ReservedBefore == 0
                                    && movements[0].ReservedAfter == 0
                                    && movements[0].BatchId is null;
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 variant opening stock", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 product editor records actual OnHand change and no-op without extra movement", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateSimpleProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker, onHand: 5);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var inventory = await GetProductLevelInventoryAsync(app.Services, productId.Value);
                        var (detail, productETag) = await GetProductDetailAsync(csrfClient, productId.Value);
                        if (inventory is not null && detail is not null && productETag is not null)
                        {
                            using (var putResponse = await PutProductAsync(
                                csrfClient, csrfToken, productId.Value,
                                BuildSimpleFullUpdate(detail, quantity: 9), productETag))
                            {
                                testPassed = putResponse.StatusCode == HttpStatusCode.OK;
                            }

                            if (testPassed)
                            {
                                var updated = await GetProductLevelInventoryAsync(app.Services, productId.Value);
                                var movements = await GetMovementsAsync(app.Services, inventory.Id);
                                testPassed = updated is not null
                                    && updated.OnHand == 9
                                    && updated.Reserved == 0
                                    && movements.Count == 2
                                    && movements[1].Reason == AdminCatalogEndpoints.AdminAdjustmentMovementReason
                                    && movements[1].OnHandBefore == 5
                                    && movements[1].OnHandAfter == 9
                                    && movements[1].ReservedBefore == 0
                                    && movements[1].ReservedAfter == 0;
                            }

                            if (testPassed)
                            {
                                var (detailAgain, productETagAgain) = await GetProductDetailAsync(csrfClient, productId.Value);
                                if (detailAgain is not null && productETagAgain is not null)
                                {
                                    using var noopResponse = await PutProductAsync(
                                        csrfClient, csrfToken, productId.Value,
                                        BuildSimpleFullUpdate(detailAgain, quantity: 9), productETagAgain);
                                    var movementsAfterNoop = await GetMovementsAsync(app.Services, inventory.Id);
                                    testPassed = noopResponse.StatusCode == HttpStatusCode.OK
                                        && movementsAfterNoop.Count == 2;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 product editor actual/no-op", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 product editor preserves Reserved and rejects OnHand below Reserved", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                (int ProductId, int CategoryId, int InventoryId)? seeded = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    seeded = await SeedProductWithInventoryAsync(
                        app.Services, marker, onHand: 4, reserved: 2);
                    var (detail, productETag) = await GetProductDetailAsync(csrfClient, seeded.Value.ProductId);
                    if (detail is not null && productETag is not null)
                    {
                        using (var putResponse = await PutProductAsync(
                            csrfClient, csrfToken, seeded.Value.ProductId,
                            BuildSimpleFullUpdate(detail, quantity: 6), productETag))
                        {
                            testPassed = putResponse.StatusCode == HttpStatusCode.OK;
                        }

                        if (testPassed)
                        {
                            var updated = await GetProductLevelInventoryAsync(app.Services, seeded.Value.ProductId);
                            var movements = await GetMovementsAsync(app.Services, seeded.Value.InventoryId);
                            testPassed = updated is not null
                                && updated.OnHand == 6
                                && updated.Reserved == 2
                                && movements.Count == 1
                                && movements[0].Reason == AdminCatalogEndpoints.AdminAdjustmentMovementReason
                                && movements[0].OnHandBefore == 4
                                && movements[0].OnHandAfter == 6
                                && movements[0].ReservedBefore == 2
                                && movements[0].ReservedAfter == 2;

                            if (testPassed)
                            {
                                var (detailAgain, productETagAgain) = await GetProductDetailAsync(csrfClient, seeded.Value.ProductId);
                                if (detailAgain is not null && productETagAgain is not null)
                                {
                                    using var rejectResponse = await PutProductAsync(
                                        csrfClient, csrfToken, seeded.Value.ProductId,
                                        BuildSimpleFullUpdate(detailAgain, quantity: 1), productETagAgain);
                                    var rejectDetail = await ReadDetailAsync(rejectResponse);
                                    var afterReject = await GetProductLevelInventoryAsync(app.Services, seeded.Value.ProductId);
                                    var movementsAfterReject = await GetMovementsAsync(app.Services, seeded.Value.InventoryId);
                                    testPassed = rejectResponse.StatusCode == HttpStatusCode.Conflict
                                        && rejectDetail == "On-hand stock cannot be lower than reserved stock."
                                        && afterReject is not null
                                        && afterReject.OnHand == 6
                                        && afterReject.Reserved == 2
                                        && movementsAfterReject.Count == 1;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try
                    {
                        await CleanupInventoryProductsAsync(
                            app.Services,
                            [seeded?.ProductId],
                            [seeded?.CategoryId]);
                    }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 product editor Reserved", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 product editor variant changes record movement, no-op, stale ETag and Reserved rejection", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateVariantProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var (detail, productETag) = await GetProductDetailAsync(csrfClient, productId.Value);
                        if (detail?.Variants is not null && productETag is not null)
                        {
                            var sVariant = detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "s");
                            var mVariant = detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "m");
                            var sInventory = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                            var mInventory = await GetVariantInventoryAsync(app.Services, productId.Value, mVariant.Id);
                            if (sInventory is not null && mInventory is not null)
                            {
                                var staleSTag = FormatInventoryTag(sInventory.RowVersion);
                                var mTag = FormatInventoryTag(mInventory.RowVersion);
                                var changes = new Dictionary<int, (int Quantity, string InventoryETag)>
                                {
                                    [sVariant.Id] = (8, staleSTag),
                                    [mVariant.Id] = (4, mTag)
                                };
                                using (var putResponse = await PutProductAsync(
                                    csrfClient, csrfToken, productId.Value,
                                    BuildVariantFullUpdate(detail, changes), productETag))
                                {
                                    testPassed = putResponse.StatusCode == HttpStatusCode.OK;
                                }

                                if (testPassed)
                                {
                                    var sAfter = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                    var sMovements = await GetMovementsAsync(app.Services, sInventory.Id);
                                    var mMovements = await GetMovementsAsync(app.Services, mInventory.Id);
                                    testPassed = sAfter is not null
                                        && sAfter.OnHand == 8
                                        && sAfter.Reserved == 0
                                        && sMovements.Count == 2
                                        && sMovements[1].Reason == AdminCatalogEndpoints.AdminAdjustmentMovementReason
                                        && sMovements[1].OnHandBefore == 3
                                        && sMovements[1].OnHandAfter == 8
                                        && sMovements[1].BatchId is not null
                                        && mMovements.Count == 1;
                                }

                                if (testPassed)
                                {
                                    // Fresh product ETag but the pre-change variant inventory tag:
                                    // the per-variant ETag check must reject without saving.
                                    var (detailAgain, productETagAgain) = await GetProductDetailAsync(csrfClient, productId.Value);
                                    var freshMInventory = await GetVariantInventoryAsync(app.Services, productId.Value, mVariant.Id);
                                    if (detailAgain?.Variants is not null && productETagAgain is not null && freshMInventory is not null)
                                    {
                                        var staleChanges = new Dictionary<int, (int Quantity, string InventoryETag)>
                                        {
                                            [sVariant.Id] = (12, staleSTag),
                                            [mVariant.Id] = (4, FormatInventoryTag(freshMInventory.RowVersion))
                                        };
                                        using var staleResponse = await PutProductAsync(
                                            csrfClient, csrfToken, productId.Value,
                                            BuildVariantFullUpdate(detailAgain, staleChanges), productETagAgain);
                                        var staleDetail = await ReadDetailAsync(staleResponse);
                                        var sUnchanged = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                        var sMovementsAfterStale = await GetMovementsAsync(app.Services, sInventory.Id);
                                        testPassed = staleResponse.StatusCode == HttpStatusCode.Conflict
                                            && staleDetail == "An option's inventory changed in another session. Reload and retry."
                                            && sUnchanged is not null
                                            && sUnchanged.OnHand == 8
                                            && sMovementsAfterStale.Count == 2;
                                    }
                                }

                                if (testPassed)
                                {
                                    // Reserve stock directly on the test-owned variant row, then
                                    // prove the editor rejects OnHand below Reserved.
                                    await SetVariantReservedAsync(app.Services, productId.Value, sVariant.Id, reserved: 2);
                                    var (detailReserved, productETagReserved) = await GetProductDetailAsync(csrfClient, productId.Value);
                                    var freshSInventory = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                    var freshMInventory = await GetVariantInventoryAsync(app.Services, productId.Value, mVariant.Id);
                                    if (detailReserved?.Variants is not null && productETagReserved is not null && freshSInventory is not null && freshMInventory is not null)
                                    {
                                        var reservedChanges = new Dictionary<int, (int Quantity, string InventoryETag)>
                                        {
                                            [sVariant.Id] = (1, FormatInventoryTag(freshSInventory.RowVersion)),
                                            [mVariant.Id] = (4, FormatInventoryTag(freshMInventory.RowVersion))
                                        };
                                        using var reservedResponse = await PutProductAsync(
                                            csrfClient, csrfToken, productId.Value,
                                            BuildVariantFullUpdate(detailReserved, reservedChanges), productETagReserved);
                                        var reservedDetail = await ReadDetailAsync(reservedResponse);
                                        var sAfterReject = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                        var sMovementsAfterReject = await GetMovementsAsync(app.Services, sInventory.Id);
                                        testPassed = reservedResponse.StatusCode == HttpStatusCode.Conflict
                                            && reservedDetail == "On-hand stock cannot be lower than reserved stock."
                                            && sAfterReject is not null
                                            && sAfterReject.OnHand == 8
                                            && sAfterReject.Reserved == 2
                                            && sMovementsAfterReject.Count == 2;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 product editor variants", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 PUT variants records movements and rejects stale product and inventory ETags", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateVariantProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var (detail, productETag) = await GetProductDetailAsync(csrfClient, productId.Value);
                        if (detail?.Variants is not null && productETag is not null)
                        {
                            var sVariant = detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "s");
                            var mVariant = detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "m");
                            var sInventory = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                            var mInventory = await GetVariantInventoryAsync(app.Services, productId.Value, mVariant.Id);
                            if (sInventory is not null && mInventory is not null)
                            {
                                var staleSTag = FormatInventoryTag(sInventory.RowVersion);
                                var mTag = FormatInventoryTag(mInventory.RowVersion);

                                using (var putResponse = await PutVariantsAsync(
                                    csrfClient, csrfToken, productId.Value,
                                    new
                                    {
                                        variants = new[]
                                        {
                                            VariantUpdateEntry(detail, sVariant.Id, quantity: 8, staleSTag),
                                            VariantUpdateEntry(detail, mVariant.Id, quantity: 4, mTag)
                                        }
                                    },
                                    productETag))
                                {
                                    testPassed = putResponse.StatusCode == HttpStatusCode.NoContent;
                                }

                                if (testPassed)
                                {
                                    var sAfter = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                    var sMovements = await GetMovementsAsync(app.Services, sInventory.Id);
                                    var mMovements = await GetMovementsAsync(app.Services, mInventory.Id);
                                    testPassed = sAfter is not null
                                        && sAfter.OnHand == 8
                                        && sMovements.Count == 2
                                        && sMovements[1].Reason == AdminCatalogEndpoints.AdminAdjustmentMovementReason
                                        && sMovements[1].OnHandBefore == 3
                                        && sMovements[1].OnHandAfter == 8
                                        && sMovements[1].BatchId is not null
                                        && mMovements.Count == 1;
                                }

                                if (testPassed)
                                {
                                    // The successful save advanced the product version, so the
                                    // original product ETag must now fail with 412.
                                    using var staleProductResponse = await PutVariantsAsync(
                                        csrfClient, csrfToken, productId.Value,
                                        new
                                        {
                                            variants = new[]
                                            {
                                                VariantUpdateEntry(detail, sVariant.Id, quantity: 9, staleSTag),
                                                VariantUpdateEntry(detail, mVariant.Id, quantity: 4, mTag)
                                            }
                                        },
                                        productETag);
                                    var sMovementsAfterStaleProduct = await GetMovementsAsync(app.Services, sInventory.Id);
                                    testPassed = staleProductResponse.StatusCode == HttpStatusCode.PreconditionFailed
                                        && sMovementsAfterStaleProduct.Count == 2;
                                }

                                if (testPassed)
                                {
                                    var (detailAgain, productETagAgain) = await GetProductDetailAsync(csrfClient, productId.Value);
                                    var freshSInventory = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                    if (detailAgain?.Variants is not null && productETagAgain is not null && freshSInventory is not null)
                                    {
                                        using var staleInventoryResponse = await PutVariantsAsync(
                                            csrfClient, csrfToken, productId.Value,
                                            new
                                            {
                                                variants = new[]
                                                {
                                                    VariantUpdateEntry(detailAgain, sVariant.Id, quantity: 12, staleSTag),
                                                    VariantUpdateEntry(detailAgain, mVariant.Id, quantity: 4, mTag)
                                                }
                                            },
                                            productETagAgain);
                                        var staleDetail = await ReadDetailAsync(staleInventoryResponse);
                                        var sMovementsAfterStale = await GetMovementsAsync(app.Services, sInventory.Id);
                                        testPassed = staleInventoryResponse.StatusCode == HttpStatusCode.Conflict
                                            && staleDetail == "An option's inventory changed in another session. Reload and retry."
                                            && sMovementsAfterStale.Count == 2;

                                        if (testPassed)
                                        {
                                            var freshMInventory = await GetVariantInventoryAsync(app.Services, productId.Value, mVariant.Id);
                                            using var validResponse = await PutVariantsAsync(
                                                csrfClient, csrfToken, productId.Value,
                                                new
                                                {
                                                    variants = new[]
                                                    {
                                                        VariantUpdateEntry(detailAgain, sVariant.Id, quantity: 12, FormatInventoryTag(freshSInventory.RowVersion)),
                                                        VariantUpdateEntry(detailAgain, mVariant.Id, quantity: 4, FormatInventoryTag(freshMInventory?.RowVersion))
                                                    }
                                                },
                                                productETagAgain);
                                            var sFinal = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                            var sFinalMovements = await GetMovementsAsync(app.Services, sInventory.Id);
                                            testPassed = validResponse.StatusCode == HttpStatusCode.NoContent
                                                && sFinal is not null
                                                && sFinal.OnHand == 12
                                                && sFinalMovements.Count == 3
                                                && sFinalMovements[2].OnHandBefore == 8
                                                && sFinalMovements[2].OnHandAfter == 12;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 PUT variants movements/ETag", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 PUT variants preserves Reserved and rejects OnHand below Reserved", async () =>
            {
                var marker = Guid.NewGuid().ToString("N");
                int? productId = null;
                int? categoryId = null;
                var testPassed = false;
                Exception? testException = null;
                Exception? cleanupException = null;

                try
                {
                    var created = await CreateVariantProductWithStockAsync(
                        app.Services, csrfClient, csrfToken, marker);
                    productId = created.ProductId;
                    categoryId = created.CategoryId;

                    if (productId is not null)
                    {
                        var initialInventories = await GetInventoriesByProductAsync(app.Services, productId.Value);
                        var initialDetail = await GetProductDetailAsync(csrfClient, productId.Value);
                        if (initialDetail.Detail?.Variants is not null && initialDetail.ETag is not null)
                        {
                            var sVariant = initialDetail.Detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "s");
                            var mVariant = initialDetail.Detail.Variants.Single(item =>
                                item.Options.TryGetValue("size", out var size) && size == "m");
                            var sInventory = initialInventories.SingleOrDefault(item => item.VariantId == sVariant.Id);
                            var mInventory = initialInventories.SingleOrDefault(item => item.VariantId == mVariant.Id);
                            if (sInventory is not null && mInventory is not null)
                            {
                                await SetVariantReservedAsync(app.Services, productId.Value, sVariant.Id, reserved: 2);
                                var freshSInventory = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                if (freshSInventory is not null)
                                {
                                    var sTag = FormatInventoryTag(freshSInventory.RowVersion);
                                    var mTag = FormatInventoryTag(mInventory.RowVersion);
                                    using var rejectResponse = await PutVariantsAsync(
                                        csrfClient, csrfToken, productId.Value,
                                        new
                                        {
                                            variants = new[]
                                            {
                                                VariantUpdateEntry(initialDetail.Detail, sVariant.Id, quantity: 1, sTag),
                                                VariantUpdateEntry(initialDetail.Detail, mVariant.Id, quantity: 4, mTag)
                                            }
                                        },
                                        initialDetail.ETag);
                                    var rejectDetail = await ReadDetailAsync(rejectResponse);
                                    var sAfterReject = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                    var sMovementsAfterReject = await GetMovementsAsync(app.Services, sInventory.Id);
                                    testPassed = rejectResponse.StatusCode == HttpStatusCode.Conflict
                                        && rejectDetail == "On-hand stock cannot be lower than reserved stock."
                                        && sAfterReject is not null
                                        && sAfterReject.OnHand == 3
                                        && sAfterReject.Reserved == 2
                                        && sMovementsAfterReject.Count == 1;

                                    if (testPassed)
                                    {
                                        using var validResponse = await PutVariantsAsync(
                                            csrfClient, csrfToken, productId.Value,
                                            new
                                            {
                                                variants = new[]
                                                {
                                                    VariantUpdateEntry(initialDetail.Detail, sVariant.Id, quantity: 6, sTag),
                                                    VariantUpdateEntry(initialDetail.Detail, mVariant.Id, quantity: 4, mTag)
                                                }
                                            },
                                            initialDetail.ETag);
                                        var sAfter = await GetVariantInventoryAsync(app.Services, productId.Value, sVariant.Id);
                                        var sMovements = await GetMovementsAsync(app.Services, sInventory.Id);
                                        testPassed = validResponse.StatusCode == HttpStatusCode.NoContent
                                            && sAfter is not null
                                            && sAfter.OnHand == 6
                                            && sAfter.Reserved == 2
                                            && sMovements.Count == 2
                                            && sMovements[1].OnHandBefore == 3
                                            && sMovements[1].OnHandAfter == 6
                                            && sMovements[1].ReservedBefore == 2
                                            && sMovements[1].ReservedAfter == 2;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { testException = ex; }
                finally
                {
                    try { await CleanupInventoryProductsAsync(app.Services, [productId], [categoryId]); }
                    catch (Exception ex) { cleanupException = ex; }
                }

                PreserveExceptions("H-01 PUT variants Reserved", testException, cleanupException);
                return testPassed;
            });

            await checkAsync("SQL H-01 cleanup restores affected table counts to baseline", async () =>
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
        }, AdminCatalogEndpointChecks.ConfigureTestApp, appArgs);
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

    private static async Task<(int? ProductId, int CategoryId)> CreateSimpleProductWithStockAsync(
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
            var category = new Category { Slug = "h01-" + marker, Name = "H01", Position = 0 };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            categoryId = category.Id;
        }

        var payload = new
        {
            title = "H01 " + marker,
            categoryId,
            audienceId = AudienceIds.NotSpecified,
            price = 10m,
            publicationStatus = "draft",
            seoHandle = "h01-" + marker,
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
        return (dto?.Id, categoryId);
    }

    private static async Task<(int ProductId, int CategoryId, int InventoryId)> SeedProductWithInventoryAsync(
        IServiceProvider services,
        string marker,
        int onHand,
        int reserved)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        var category = new Category { Slug = "h01-" + marker, Name = "H01", Position = 0 };
        db.Categories.Add(category);
        await db.SaveChangesAsync();

        var product = new Product
        {
            CategoryId = category.Id,
            AudienceId = AudienceIds.NotSpecified,
            Title = "H01 " + marker,
            Price = 10m,
            PublicationStatus = "draft",
            SeoHandle = "h01-" + marker
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var inventory = new Inventory
        {
            ProductId = product.Id,
            VariantId = null,
            OnHand = onHand,
            Reserved = reserved,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Inventories.Add(inventory);
        await db.SaveChangesAsync();

        return (product.Id, category.Id, inventory.Id);
    }

    private static async Task<Inventory?> GetProductLevelInventoryAsync(
        IServiceProvider services,
        int productId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Inventories.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ProductId == productId && item.VariantId == null);
    }

    private static async Task<List<InventoryMovement>> GetMovementsAsync(
        IServiceProvider services,
        int inventoryId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.InventoryMovements.AsNoTracking()
            .Where(item => item.InventoryId == inventoryId)
            .OrderBy(item => item.Id)
            .ToListAsync();
    }

    private static async Task<HttpResponseMessage> PutAdjustmentsAsync(
        HttpClient csrfClient,
        string csrfToken,
        object payload)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            AdminCatalogEndpoints.AdminCatalogGroupRoute + "/inventory/adjustments");
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Content = JsonContent.Create(payload);
        return await csrfClient.SendAsync(request);
    }

    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return document.RootElement.TryGetProperty("detail", out var detail)
                ? detail.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FormatInventoryTag(byte[]? rowVersion) =>
        Convert.ToBase64String(rowVersion ?? []);

    private static async Task<(int? ProductId, int CategoryId)> CreateVariantProductWithStockAsync(
        IServiceProvider services,
        HttpClient csrfClient,
        string csrfToken,
        string marker)
    {
        int categoryId;
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
            var category = new Category { Slug = "h01-" + marker, Name = "H01", Position = 0 };
            db.Categories.Add(category);
            await db.SaveChangesAsync();
            categoryId = category.Id;
        }

        var payload = new
        {
            title = "H01 " + marker,
            categoryId,
            audienceId = AudienceIds.NotSpecified,
            price = 10m,
            publicationStatus = "draft",
            seoHandle = "h01-" + marker,
            optionGroups = new[]
            {
                new
                {
                    key = "size",
                    label = "Size",
                    position = 0,
                    values = new[]
                    {
                        new { value = "s", label = "S", swatch = (string?)null, position = 0 },
                        new { value = "m", label = "M", swatch = (string?)null, position = 1 }
                    }
                }
            },
            variants = new[]
            {
                new
                {
                    options = new Dictionary<string, string> { ["size"] = "s" },
                    sku = "h01-" + marker + "-s",
                    barcode = (string?)null,
                    price = 10m,
                    compareAtPrice = (decimal?)null,
                    costPerItem = (decimal?)null,
                    isActive = true,
                    inventoryQuantity = 3
                },
                new
                {
                    options = new Dictionary<string, string> { ["size"] = "m" },
                    sku = "h01-" + marker + "-m",
                    barcode = (string?)null,
                    price = 10m,
                    compareAtPrice = (decimal?)null,
                    costPerItem = (decimal?)null,
                    isActive = true,
                    inventoryQuantity = 4
                }
            }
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
        return (dto?.Id, categoryId);
    }

    private static async Task<(AdminProductDetailDto? Detail, string? ETag)> GetProductDetailAsync(
        HttpClient client,
        int productId)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            AdminCatalogEndpoints.ProductsRoute + "/" + productId);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        using var response = await client.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (null, null);
        }

        var dto = await response.Content.ReadFromJsonAsync<AdminProductDetailDto>();
        return (dto, response.Headers.ETag?.Tag.ToString());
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

    private static async Task<Inventory?> GetVariantInventoryAsync(
        IServiceProvider services,
        int productId,
        int variantId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        return await db.Inventories.AsNoTracking()
            .FirstOrDefaultAsync(item => item.ProductId == productId && item.VariantId == variantId);
    }

    private static async Task SetVariantReservedAsync(
        IServiceProvider services,
        int productId,
        int variantId,
        int reserved)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var inventory = await db.Inventories.SingleAsync(
            item => item.ProductId == productId && item.VariantId == variantId);
        inventory.Reserved = reserved;
        inventory.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> PutProductAsync(
        HttpClient csrfClient,
        string csrfToken,
        int productId,
        AdminUpdateProductRequest update,
        string productETag)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            AdminCatalogEndpoints.ProductsRoute + "/" + productId);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Headers.TryAddWithoutValidation("If-Match", productETag);
        request.Content = JsonContent.Create(update);
        return await csrfClient.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutVariantsAsync(
        HttpClient csrfClient,
        string csrfToken,
        int productId,
        object payload,
        string productETag)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            AdminCatalogEndpoints.AdminCatalogGroupRoute + $"/products/{productId}/variants");
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
        request.Headers.TryAddWithoutValidation("If-Match", productETag);
        request.Content = JsonContent.Create(payload);
        return await csrfClient.SendAsync(request);
    }

    private static AdminUpdateProductRequest BuildSimpleFullUpdate(
        AdminProductDetailDto detail,
        int quantity) =>
        new(
            Title: detail.Title,
            CategoryId: detail.CategoryId,
            AudienceId: detail.AudienceId,
            Price: detail.Price,
            CompareAtPrice: detail.CompareAtPrice,
            CostPerItem: detail.CostPerItem,
            Brand: detail.Brand,
            Description: detail.Description,
            SeoTitle: detail.SeoTitle,
            SeoDescription: detail.SeoDescription,
            SeoHandle: detail.SeoHandle,
            PublicationStatus: detail.PublicationStatus,
            Tags: detail.Tags,
            Images: null,
            InventoryQuantity: quantity,
            ProductImages: null,
            OptionGroups: null,
            Variants: null);

    private static AdminUpdateProductRequest BuildVariantFullUpdate(
        AdminProductDetailDto detail,
        IReadOnlyDictionary<int, (int Quantity, string InventoryETag)> changes) =>
        new(
            Title: detail.Title,
            CategoryId: detail.CategoryId,
            AudienceId: detail.AudienceId,
            Price: detail.Price,
            CompareAtPrice: detail.CompareAtPrice,
            CostPerItem: detail.CostPerItem,
            Brand: detail.Brand,
            Description: detail.Description,
            SeoTitle: detail.SeoTitle,
            SeoDescription: detail.SeoDescription,
            SeoHandle: detail.SeoHandle,
            PublicationStatus: detail.PublicationStatus,
            Tags: detail.Tags,
            Images: null,
            InventoryQuantity: null,
            ProductImages: null,
            OptionGroups: null,
            Variants: detail.Variants!.Select(variant => new AdminProductVariantEditInput(
                Id: variant.Id,
                Options: null,
                Sku: variant.Sku,
                Barcode: null,
                Price: variant.Price,
                CompareAtPrice: variant.CompareAtPrice,
                CostPerItem: variant.CostPerItem,
                IsActive: variant.IsActive,
                InventoryQuantity: changes[variant.Id].Quantity,
                InventoryETag: changes[variant.Id].InventoryETag)).ToList());

    private static object VariantUpdateEntry(
        AdminProductDetailDto detail,
        int variantId,
        int quantity,
        string inventoryETag)
    {
        var variant = detail.Variants!.Single(item => item.Id == variantId);
        return new
        {
            id = variant.Id,
            sku = variant.Sku,
            price = variant.Price,
            compareAtPrice = variant.CompareAtPrice,
            costPerItem = variant.CostPerItem,
            isActive = variant.IsActive,
            inventoryQuantity = quantity,
            inventoryETag
        };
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
            ["ProductOptionGroups"] = await db.ProductOptionGroups.CountAsync(),
            ["ProductOptionValues"] = await db.ProductOptionValues.CountAsync(),
            ["VariantOptionValues"] = await db.VariantOptionValues.CountAsync(),
            ["ProductImages"] = await db.ProductImages.CountAsync(),
            ["ProductCollections"] = await db.ProductCollections.CountAsync()
        };
    }

    /// <summary>
    /// Removes only the exact product/category ids supplied by the caller and their test-owned
    /// dependents. Movements are deleted before Inventory, and Inventory before Products, because
    /// both foreign keys use NO_ACTION. Variants/options/images are removed before the product.
    /// </summary>
    private static async Task CleanupInventoryProductsAsync(
        IServiceProvider services,
        IEnumerable<int?> productIds,
        IEnumerable<int?> categoryIds)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

        foreach (var productId in productIds.Where(id => id.HasValue).Select(id => id!.Value).Distinct())
        {
            var inventories = await db.Inventories
                .Where(item => item.ProductId == productId)
                .ToListAsync();
            var inventoryIds = inventories.Select(item => item.Id).ToList();
            if (inventoryIds.Count > 0)
            {
                var movements = await db.InventoryMovements
                    .Where(item => inventoryIds.Contains(item.InventoryId))
                    .ToListAsync();
                db.InventoryMovements.RemoveRange(movements);
                await db.SaveChangesAsync();

                db.Inventories.RemoveRange(inventories);
                await db.SaveChangesAsync();
            }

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
