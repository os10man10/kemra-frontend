using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Tests;

/// <summary>
/// Isolated H-01 inventory checks. They exercise pure movement/validation helpers and inspect
/// the endpoint source for wiring, transaction and exception-classification order. No SQL Server,
/// no DbContext and no database connection is opened. Real SQL atomicity/concurrency is NOT RUN
/// here and needs separate approval.
/// </summary>
public static class InventoryConcurrencyChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("H-01 opening stock creates a movement from 0 with InitialStock reason", () =>
        {
            var inventory = new Inventory { Id = 10, ProductId = 1, OnHand = 7, Reserved = 0 };
            var created = AdminCatalogEndpoints.TryCreateInventoryMovement(
                inventory, 0, 7, 0, 0, AdminCatalogEndpoints.InitialStockMovementReason, null, out var movement);

            return Task.FromResult(
                created
                && movement is not null
                && ReferenceEquals(movement.Inventory, inventory)
                && movement.OnHandBefore == 0
                && movement.OnHandAfter == 7
                && movement.ReservedBefore == 0
                && movement.ReservedAfter == 0
                && movement.Reason == "InitialStock"
                && movement.BatchId is null);
        });

        await checkAsync("H-01 every actual OnHand change records before/after and keeps Reserved unchanged", () =>
        {
            var inventory = new Inventory { Id = 11, ProductId = 1, OnHand = 7, Reserved = 2 };
            var created = AdminCatalogEndpoints.TryCreateInventoryMovement(
                inventory, 7, 3, 2, 2, AdminCatalogEndpoints.AdminAdjustmentMovementReason, Guid.Parse("11111111-1111-1111-1111-111111111111"), out var movement);

            return Task.FromResult(
                created
                && movement is not null
                && movement.OnHandBefore == 7
                && movement.OnHandAfter == 3
                && movement.ReservedBefore == 2
                && movement.ReservedAfter == 2
                && movement.Reason == "AdminAdjustment"
                && movement.BatchId == Guid.Parse("11111111-1111-1111-1111-111111111111"));
        });

        await checkAsync("H-01 no movement is created for a no-op OnHand update", () =>
        {
            var inventory = new Inventory { Id = 12, ProductId = 1, OnHand = 5, Reserved = 1 };
            var created = AdminCatalogEndpoints.TryCreateInventoryMovement(
                inventory, 5, 5, 1, 1, AdminCatalogEndpoints.AdminAdjustmentMovementReason, Guid.NewGuid(), out var movement);

            return Task.FromResult(!created && movement is null);
        });

        await checkAsync("H-01 Reserved-only differences do not fabricate an admin OnHand movement", () =>
        {
            var inventory = new Inventory { Id = 13, ProductId = 1, OnHand = 5, Reserved = 2 };
            var created = AdminCatalogEndpoints.TryCreateInventoryMovement(
                inventory, 5, 5, 1, 2, AdminCatalogEndpoints.AdminAdjustmentMovementReason, null, out _);

            return Task.FromResult(!created);
        });

        await checkAsync("H-01 variant-level inventory movement keeps VariantId and Reserved unchanged", () =>
        {
            var inventory = new Inventory { Id = 14, ProductId = 1, VariantId = 77, OnHand = 5, Reserved = 3 };
            var batchId = Guid.NewGuid();
            var created = AdminCatalogEndpoints.TryCreateInventoryMovement(
                inventory, 2, 5, 3, 3, AdminCatalogEndpoints.AdminAdjustmentMovementReason, batchId, out var movement);

            return Task.FromResult(
                created
                && movement is not null
                && ReferenceEquals(movement.Inventory, inventory)
                && movement.Inventory.VariantId == 77
                && movement.OnHandBefore == 2
                && movement.OnHandAfter == 5
                && movement.ReservedBefore == 3
                && movement.ReservedAfter == 3
                && movement.BatchId == batchId);
        });

        await checkAsync("H-01 OnHand >= Reserved is enforced independently of publication status", () =>
        {
            return Task.FromResult(
                AdminCatalogEndpoints.IsOnHandAtLeastReserved(5, 5)
                && !AdminCatalogEndpoints.IsOnHandAtLeastReserved(4, 5)
                && AdminCatalogEndpoints.IsOnHandAtLeastReserved(0, 0)
                && !AdminCatalogEndpoints.IsOnHandAtLeastReserved(-1, 0));
        });

        await checkAsync("H-01 unique conflicts are classified only for the identified index/constraint", () =>
        {
            const string seoMessage =
                "Cannot insert duplicate key row in object 'dbo.Products' with unique index 'IX_Products_SeoHandle'. The duplicate key value is (x).";
            const string skuMessage =
                "Violation of UNIQUE KEY constraint 'IX_Variants_Sku'. Cannot insert duplicate key.";
            const string barcodeMessage =
                "Cannot insert duplicate key row in object 'dbo.Variants' with unique index 'IX_Variants_Barcode'. The duplicate key value is (b).";
            const string optionsHashMessage =
                "Cannot insert duplicate key row in object 'dbo.Variants' with unique index 'IX_Variants_ProductId_OptionsHash'. The duplicate key value is (1, h).";
            const string inventoryProductMessage =
                "Cannot insert duplicate key row in object 'dbo.Inventory' with unique index 'IX_Inventory_ProductId_ProductLevel'. The duplicate key value is (1).";
            const string inventoryVariantMessage =
                "Cannot insert duplicate key row in object 'dbo.Inventory' with unique index 'IX_Inventory_ProductId_VariantId_VariantLevel'. The duplicate key value is (1, 2).";
            const string inventoryBatchMessage =
                "Violation of UNIQUE KEY constraint 'IX_InventoryMovements_BatchId_InventoryId'. Cannot insert duplicate key row in object 'dbo.InventoryMovements'.";
            const string unexpectedMessage =
                "Cannot insert duplicate key row in object 'dbo.Products' with unique index 'IX_Products_Source_SourceKey'. The duplicate key value is (x).";

            return Task.FromResult(
                AdminCatalogEndpoints.IsUniqueIndexViolation(2601, seoMessage, AdminCatalogEndpoints.ProductSeoHandleIndex)
                && !AdminCatalogEndpoints.IsUniqueIndexViolation(2601, seoMessage, AdminCatalogEndpoints.VariantSkuIndex)
                && !AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, seoMessage)
                && !AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2601, seoMessage)
                && AdminCatalogEndpoints.IsUniqueIndexViolation(2627, skuMessage, AdminCatalogEndpoints.VariantSkuIndex)
                && AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2627, skuMessage)
                && AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, barcodeMessage)
                && AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, optionsHashMessage)
                && AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, skuMessage.ToLowerInvariant())
                && !AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2627, skuMessage)
                && AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2601, inventoryProductMessage)
                && AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2627, inventoryVariantMessage)
                && AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2601, inventoryBatchMessage)
                && !AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, inventoryProductMessage)
                && !AdminCatalogEndpoints.IsUniqueIndexViolation(2601, unexpectedMessage, AdminCatalogEndpoints.ProductSeoHandleIndex)
                && !AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, unexpectedMessage)
                && !AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2601, unexpectedMessage)
                && AdminCatalogEndpoints.IsUniqueIndexViolation(2601, unexpectedMessage, "IX_Products_Source_SourceKey")
                && !AdminCatalogEndpoints.IsUniqueIndexViolation(547, seoMessage, AdminCatalogEndpoints.ProductSeoHandleIndex)
                && !AdminCatalogEndpoints.IsVariantUniqueIndexViolation(1205, skuMessage)
                && !AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(547, inventoryProductMessage)
                && !AdminCatalogEndpoints.IsUniqueIndexViolation(2601, null, AdminCatalogEndpoints.ProductSeoHandleIndex)
                && !AdminCatalogEndpoints.IsVariantUniqueIndexViolation(2601, null)
                && !AdminCatalogEndpoints.IsInventoryUniqueIndexViolation(2627, null));
        });

        var source = ReadEndpointSource();

        await checkAsync("H-01 create product records opening stock movements for simple and variant inventory", () =>
        {
            var create = ExtractMethod(source, "catalog.MapPost(ProductsRelativeRoute", ".WithName(\"CreateAdminCatalogProduct\")");
            return Task.FromResult(
                CountOccurrences(create, "InitialStockMovementReason") == 2
                && CountOccurrences(create, "TryCreateInventoryMovement") == 2
                && CountOccurrences(create, "db.InventoryMovements.Add") == 2);
        });

        await checkAsync("H-01 variant opening stock is wired per created variant", () =>
        {
            var create = ExtractMethod(source, "catalog.MapPost(ProductsRelativeRoute", ".WithName(\"CreateAdminCatalogProduct\")");
            var variantOpening = ExtractSegment(
                create,
                "foreach (var (variant, variantInput) in createdVariants)",
                "await transaction.CommitAsync(cancellationToken);");

            return Task.FromResult(
                variantOpening.Contains("VariantId = variant.Id", StringComparison.Ordinal)
                && CountOccurrences(variantOpening, "InitialStockMovementReason") == 1
                && CountOccurrences(variantOpening, "db.InventoryMovements.Add") == 1
                && CountOccurrences(variantOpening, "Reserved = 0") == 1);
        });

        await checkAsync("H-01 product editor records simple and variant OnHand changes without duplicating paths", () =>
        {
            var update = ExtractMethod(source, "catalog.MapPut(ProductByIdRelativeRoute", ".WithName(\"UpdateAdminCatalogProduct\")");
            return Task.FromResult(
                CountOccurrences(update, "TryCreateInventoryMovement") == 2
                && CountOccurrences(update, "AdminAdjustmentMovementReason") == 2
                && update.Contains("Products with options must use the stock quantity on each option.", StringComparison.Ordinal)
                && update.Contains("IsOnHandAtLeastReserved(requestedSimpleQuantity, inventory.Reserved)", StringComparison.Ordinal));
        });

        await checkAsync("H-01 variant update validates Reserved on draft/archived paths and records a movement", () =>
        {
            var variants = ExtractMethod(source, "catalog.MapPut(ProductsRelativeRoute + \"/{id:int}/variants\"", ".WithName(\"UpdateAdminProductVariants\")");
            return Task.FromResult(
                variants.Contains("IsOnHandAtLeastReserved(requestedQuantity, inventory.Reserved)", StringComparison.Ordinal)
                && variants.Contains("TryCreateInventoryMovement", StringComparison.Ordinal)
                && variants.Contains("AdminAdjustmentMovementReason", StringComparison.Ordinal)
                && CountOccurrences(variants, "await db.SaveChangesAsync(cancellationToken);") == 1);
        });

        await checkAsync("H-01 inventory batch validates the whole batch before one atomic SaveChanges", () =>
        {
            var adjust = ExtractMethod(source, "catalog.MapPut(\"/inventory/adjustments\"", ".WithName(\"AdjustAdminInventoryBatch\")");
            var preparedIndex = adjust.IndexOf("var prepared =", StringComparison.Ordinal);
            var applyIndex = adjust.IndexOf("var results = new List<AdminInventoryAdjustmentResult>", StringComparison.Ordinal);
            var saveIndex = adjust.IndexOf("await db.SaveChangesAsync(cancellationToken);", StringComparison.Ordinal);

            return Task.FromResult(
                preparedIndex >= 0
                && applyIndex > preparedIndex
                && saveIndex > applyIndex
                && CountOccurrences(adjust, "await db.SaveChangesAsync(cancellationToken);") == 1
                && adjust.Contains("if (!IsOnHandAtLeastReserved(change.OnHand, previousReserved))", StringComparison.Ordinal)
                && adjust.Contains("Add a note when the reason is Other.", StringComparison.Ordinal)
                && adjust.Contains("is 0 or > 32", StringComparison.Ordinal)
                && adjust.Contains("(change.Note?.Length ?? 0) > 2000", StringComparison.Ordinal)
                && adjust.Contains("TryCreateInventoryMovement", StringComparison.Ordinal));
        });

        await checkAsync("H-01 inventory batch classifies concurrency before unique and generic DbUpdateException with explicit rollback", () =>
        {
            var adjust = ExtractMethod(source, "catalog.MapPut(\"/inventory/adjustments\"", ".WithName(\"AdjustAdminInventoryBatch\")");
            var concurrency = IndexOfCatch(adjust, "catch (DbUpdateConcurrencyException)");
            var inventoryUnique = IndexOfCatch(adjust, "catch (DbUpdateException exception) when (IsInventoryUniqueIndexViolation(exception))");
            var anyUnique = IndexOfCatch(adjust, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))");
            var generic = IndexOfCatch(adjust, "catch (DbUpdateException)\n            {");

            return Task.FromResult(
                concurrency >= 0 && inventoryUnique > concurrency && anyUnique > inventoryUnique && generic > anyUnique
                && adjust.Contains("Inventory conflicts with an existing unique value.", StringComparison.Ordinal)
                && CountOccurrences(adjust, "await transaction.RollbackAsync(CancellationToken.None);") == 4
                && CountOccurrences(adjust, "await db.SaveChangesAsync(cancellationToken);") == 1);
        });

        await checkAsync("H-01 variant update classifies concurrency first and rolls back explicitly", () =>
        {
            var variants = ExtractMethod(source, "catalog.MapPut(ProductsRelativeRoute + \"/{id:int}/variants\"", ".WithName(\"UpdateAdminProductVariants\")");
            var concurrency = IndexOfCatch(variants, "catch (DbUpdateConcurrencyException)");
            var variantUnique = IndexOfCatch(variants, "catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))");
            var inventoryUnique = IndexOfCatch(variants, "catch (DbUpdateException exception) when (IsInventoryUniqueIndexViolation(exception))");
            var anyUnique = IndexOfCatch(variants, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))");
            var generic = IndexOfCatch(variants, "catch (DbUpdateException)\n            {");

            return Task.FromResult(
                concurrency >= 0 && variantUnique > concurrency && inventoryUnique > variantUnique
                && anyUnique > inventoryUnique && generic > anyUnique
                && CountOccurrences(variants, "await transaction.RollbackAsync(CancellationToken.None);") >= 7);
        });

        await checkAsync("H-01 product update maps SEO conflict only for the identified SEO index", () =>
        {
            var update = ExtractMethod(source, "catalog.MapPut(ProductByIdRelativeRoute", ".WithName(\"UpdateAdminCatalogProduct\")");
            var patch = ExtractMethod(source, "catalog.MapPatch(ProductByIdRelativeRoute", ".WithName(\"PatchAdminCatalogProduct\")");

            return Task.FromResult(
                update.Contains("IsUniqueIndexViolation(exception, ProductSeoHandleIndex)", StringComparison.Ordinal)
                && update.Contains("return ProductUniqueConflict();", StringComparison.Ordinal)
                && patch.Contains("IsUniqueIndexViolation(exception, ProductSeoHandleIndex)", StringComparison.Ordinal)
                && patch.Contains("return ProductUniqueConflict();", StringComparison.Ordinal)
                && IndexOfCatch(update, "catch (DbUpdateConcurrencyException)") < IndexOfCatch(update, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))"));
        });

        await checkAsync("H-01 option reconciliation classifies concurrency as 412 and unexpected DB failures as 503", () =>
        {
            var update = ExtractMethod(source, "catalog.MapPut(ProductByIdRelativeRoute", ".WithName(\"UpdateAdminCatalogProduct\")");
            var reconcileCatch = ExtractSegment(
                update,
                "variantUpdates = await ReconcileProductOptionsAsync(",
                "productVariants = product.Variants.ToList();");
            var concurrencyIndex = IndexOfCatch(reconcileCatch, "catch (DbUpdateConcurrencyException)");
            var uniqueIndex = IndexOfCatch(reconcileCatch, "catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))");
            var anyUniqueIndex = IndexOfCatch(reconcileCatch, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))");
            var genericIndex = IndexOfCatch(reconcileCatch, "catch (DbUpdateException)\n                {");
            var anyUniqueCatch = anyUniqueIndex >= 0 && genericIndex > anyUniqueIndex
                ? reconcileCatch[anyUniqueIndex..genericIndex]
                : string.Empty;
            var genericCatch = genericIndex >= 0 ? reconcileCatch[genericIndex..] : string.Empty;

            return Task.FromResult(
                concurrencyIndex >= 0 && uniqueIndex > concurrencyIndex && anyUniqueIndex > uniqueIndex && genericIndex > anyUniqueIndex
                && reconcileCatch.Contains("return ProductConcurrencyConflict();", StringComparison.Ordinal)
                && reconcileCatch.Contains("The option set conflicts with a saved product record", StringComparison.Ordinal)
                && anyUniqueCatch.Contains("return ProductUniqueConflict();", StringComparison.Ordinal)
                && !anyUniqueCatch.Contains("The option set conflicts", StringComparison.Ordinal)
                && genericCatch.Contains("return ProductSaveUnavailable();", StringComparison.Ordinal)
                && !genericCatch.Contains("ProductConcurrencyConflict();", StringComparison.Ordinal));
        });

        await checkAsync("H-01 source has no misleading unconditional SEO conflict mapping", () =>
        {
            var seoOccurrences = CountOccurrences(source, "return ProductSeoHandleConflict();");
            var identifiedOccurrences = CountOccurrences(source, "IsUniqueIndexViolation(exception, ProductSeoHandleIndex)");
            var create = ExtractMethod(source, "catalog.MapPost(ProductsRelativeRoute", ".WithName(\"CreateAdminCatalogProduct\")");
            var createSeoCatch = IndexOfCatch(create, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))");
            var createVariantCatch = IndexOfCatch(create, "catch (DbUpdateException exception) when (IsVariantUniqueIndexViolation(exception))");
            var createAnyUnique = IndexOfCatch(create, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))");
            var createGeneric = IndexOfCatch(create, "catch (DbUpdateException)\n            {");
            var createSeoSegment = createSeoCatch >= 0 && createVariantCatch > createSeoCatch
                ? create[createSeoCatch..createVariantCatch]
                : string.Empty;
            var createAnySegment = createAnyUnique >= 0 && createGeneric > createAnyUnique
                ? create[createAnyUnique..createGeneric]
                : string.Empty;

            return Task.FromResult(
                seoOccurrences == 3 && identifiedOccurrences == 3
                && createSeoCatch >= 0 && createVariantCatch > createSeoCatch
                && createAnyUnique > createVariantCatch && createGeneric > createAnyUnique
                && createSeoSegment.Contains("return ProductSeoHandleConflict();", StringComparison.Ordinal)
                && createAnySegment.Contains("return ProductUniqueConflict();", StringComparison.Ordinal)
                && !createAnySegment.Contains("ProductSeoHandleConflict", StringComparison.Ordinal));
        });

        await checkAsync("H-01 concurrency exception derives from DbUpdateException and must be caught first", () =>
            Task.FromResult(typeof(DbUpdateConcurrencyException).IsSubclassOf(typeof(DbUpdateException))));

        await checkAsync("H-01 order status writes movements and maps unknown DbUpdate failures to safe 503", () =>
        {
            var order = ExtractMethod(source, "orders.MapPatch(\"/{id:int}\"", ".WithName(\"UpdateAdminOrderStatus\")");
            var concurrency = IndexOfCatch(order, "catch (DbUpdateConcurrencyException)");
            var generic = IndexOfCatch(order, "catch (DbUpdateException)\n            {");
            var genericSegment = generic >= 0 ? order[generic..] : string.Empty;

            return Task.FromResult(
                CountOccurrences(order, "db.InventoryMovements.Add(new InventoryMovement") == 2
                && concurrency >= 0 && generic > concurrency
                && genericSegment.Contains("await transaction.RollbackAsync(CancellationToken.None);", StringComparison.Ordinal)
                && genericSegment.Contains("StatusCodes.Status503ServiceUnavailable", StringComparison.Ordinal)
                && genericSegment.Contains("The order store is unavailable.", StringComparison.Ordinal)
                && !genericSegment.Contains("Reload and retry.", StringComparison.Ordinal));
        });

        await checkAsync("H-01 create keeps documented 503 concurrency semantics and unknown failures stay unavailable", () =>
        {
            var create = ExtractMethod(source, "catalog.MapPost(ProductsRelativeRoute", ".WithName(\"CreateAdminCatalogProduct\")");
            var createConcurrency = IndexOfCatch(create, "catch (DbUpdateConcurrencyException)");
            var createSeo = IndexOfCatch(create, "when (IsUniqueIndexViolation(exception, ProductSeoHandleIndex))");
            var createConcurrencySegment = createConcurrency >= 0 && createSeo > createConcurrency
                ? create[createConcurrency..createSeo]
                : string.Empty;
            var adjust = ExtractMethod(source, "catalog.MapPut(\"/inventory/adjustments\"", ".WithName(\"AdjustAdminInventoryBatch\")");
            var adjustGeneric = IndexOfCatch(adjust, "catch (DbUpdateException)\n            {");
            var adjustGenericSegment = adjustGeneric >= 0 ? adjust[adjustGeneric..] : string.Empty;
            var variants = ExtractMethod(source, "catalog.MapPut(ProductsRelativeRoute + \"/{id:int}/variants\"", ".WithName(\"UpdateAdminProductVariants\")");
            var variantGeneric = IndexOfCatch(variants, "catch (DbUpdateException)\n            {");
            var variantGenericSegment = variantGeneric >= 0 ? variants[variantGeneric..] : string.Empty;

            return Task.FromResult(
                createConcurrencySegment.Contains("no client-supplied product version", StringComparison.Ordinal)
                && createConcurrencySegment.Contains("return ProductSaveUnavailable();", StringComparison.Ordinal)
                && !createConcurrencySegment.Contains("ProductConcurrencyConflict", StringComparison.Ordinal)
                && adjustGenericSegment.Contains("return InventorySaveUnavailable();", StringComparison.Ordinal)
                && !adjustGenericSegment.Contains("ProductSeoHandleConflict", StringComparison.Ordinal)
                && variantGenericSegment.Contains("return ProductUpdateUnavailable();", StringComparison.Ordinal));
        });
    }

    private static string ReadEndpointSource()
    {
        var repoRoot = FindRepoRoot();
        return File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "AdminCatalogEndpoints.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static int IndexOfCatch(string source, string marker) =>
        source.IndexOf(marker, StringComparison.Ordinal);

    private static int CountOccurrences(string value, string needle) =>
        value.Split(needle, StringSplitOptions.None).Length - 1;

    private static string ExtractMethod(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    private static string ExtractSegment(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    private static string FindRepoRoot()
    {
        var current = AppContext.BaseDirectory;
        for (var i = 0; i < 10; i++)
        {
            if (Directory.Exists(Path.Combine(current, "backend", "Kemra.Api"))) return current;
            var parent = Directory.GetParent(current);
            if (parent is null) break;
            current = parent.FullName;
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }
}
