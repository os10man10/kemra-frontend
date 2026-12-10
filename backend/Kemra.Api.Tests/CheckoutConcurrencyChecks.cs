using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Tests;

/// <summary>
/// Simulated no-database checkout race checks. These exercise the application-level
/// rollback/re-read/replay helper and exception wiring; they are NOT SQL Server integration tests.
/// </summary>
public static class CheckoutConcurrencyChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        const string requestHash = "canonical-request-hash";
        const string key = "concurrent-checkout-key-0001";

        await checkAsync("C-02 Scenario A simulated concurrency: same key + same RequestHash replays original order + receipt", async () =>
        {
            var original = CreateOrder(key, requestHash, total: 123.45m);
            original.Items.Add(new OrderItem
            {
                Id = 9,
                OrderId = original.Id,
                Order = original,
                ProductId = 3,
                ProductNameSnapshot = "Snapshot product",
                OptionsSnapshot = "{}",
                UnitPriceSnapshot = 123.45m,
                Quantity = 1,
                LineTotalSnapshot = 123.45m,
            });

            var rollbackCalls = 0;
            var clearCalls = 0;
            var findCalls = 0;
            var result = await InvokeReplay(
                () => { rollbackCalls++; return Task.CompletedTask; },
                () => clearCalls++,
                () => { findCalls++; return Task.FromResult<Order?>(original); },
                requestHash);

            return result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK }
                && result is IValueHttpResult valueResult
                && valueResult.Value is CheckoutOrderReceiptDto receipt
                && receipt.OrderNumber == original.OrderNumber
                && receipt.TotalAmount == original.TotalAmount
                && receipt.Items.Count == 1
                && receipt.Items[0].ProductName == "Snapshot product"
                && rollbackCalls == 1
                && clearCalls == 1
                && findCalls == 1;
        });

        await checkAsync("C-02 Scenario B simulated concurrency: same key + different RequestHash returns existing conflict response", async () =>
        {
            var original = CreateOrder(key, requestHash: "different-original-request");
            var rollbackCalls = 0;
            var clearCalls = 0;
            var findCalls = 0;

            var result = await InvokeReplay(
                () => { rollbackCalls++; return Task.CompletedTask; },
                () => clearCalls++,
                () => { findCalls++; return Task.FromResult<Order?>(original); },
                requestHash);

            return result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status409Conflict }
                && result is IValueHttpResult valueResult
                && ValueContains(valueResult.Value, "already used for a different checkout request")
                && !ValueContains(valueResult.Value, original.OrderNumber)
                && rollbackCalls == 1
                && clearCalls == 1
                && findCalls == 1;
        });

        await checkAsync("C-02 Scenario C no raced order returns null; normal checkout source remains single order + reservation + movement + event + commit", async () =>
        {
            var rollbackCalls = 0;
            var clearCalls = 0;
            var findCalls = 0;

            var result = await InvokeReplay(
                () => { rollbackCalls++; return Task.CompletedTask; },
                () => clearCalls++,
                () => { findCalls++; return Task.FromResult<Order?>(null); },
                requestHash);

            var repoRoot = FindRepoRoot();
            var checkout = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "CatalogEndpoints.cs"));
            var create = ExtractCreateCheckout(checkout);
            var orderAdds = CountOccurrences(create, "db.Orders.Add(order);");
            var saves = CountOccurrences(create, "await db.SaveChangesAsync(cancellationToken);");

            return result is null
                && rollbackCalls == 1
                && clearCalls == 1
                && findCalls == 1
                && orderAdds == 1
                && saves == 2
                && create.Contains("stock.Reserved += line.Quantity;", StringComparison.Ordinal)
                && create.Contains("db.InventoryMovements.Add(new InventoryMovement", StringComparison.Ordinal)
                && create.Contains("Reason = \"OrderReserved\"", StringComparison.Ordinal)
                && create.Contains("OrderCreated", StringComparison.Ordinal)
                && create.Contains("await transaction.CommitAsync(cancellationToken);", StringComparison.Ordinal)
                && create.Contains("StatusCodes.Status201Created", StringComparison.Ordinal);
        });

        await checkAsync("C-02 checkout reservation is conditional, tracked and saved with movement snapshots in one transaction", () =>
        {
            var repoRoot = FindRepoRoot();
            var checkout = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "CatalogEndpoints.cs"));
            var create = ExtractCreateCheckout(checkout);
            var transactionIndex = create.IndexOf("await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);", StringComparison.Ordinal);
            var stockCheckIndex = create.IndexOf("stock.OnHand - stock.Reserved < line.Quantity", StringComparison.Ordinal);
            var reserveIndex = create.IndexOf("stock.Reserved += line.Quantity;", StringComparison.Ordinal);
            var movementIndex = create.IndexOf("ReservedBefore = stock.Reserved - quantity", StringComparison.Ordinal);
            var commitIndex = create.IndexOf("await transaction.CommitAsync(cancellationToken);", StringComparison.Ordinal);

            return Task.FromResult(
                transactionIndex >= 0
                && stockCheckIndex > transactionIndex
                && reserveIndex > stockCheckIndex
                && movementIndex > reserveIndex
                && commitIndex > movementIndex
                && create.Contains("OnHandBefore = stock.OnHand", StringComparison.Ordinal)
                && create.Contains("OnHandAfter = stock.OnHand", StringComparison.Ordinal)
                && create.Contains("ReservedAfter = stock.Reserved", StringComparison.Ordinal)
                && create.Contains("There is not enough available stock for", StringComparison.Ordinal));
        });

        await checkAsync("C-02 DbUpdateConcurrencyException + unique-key DbUpdateException share replay after rollback + re-query + RequestHash verification", () =>
        {
            var repoRoot = FindRepoRoot();
            var checkout = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "CatalogEndpoints.cs"));
            var create = ExtractCreateCheckout(checkout);
            var concurrency = ExtractCatch(create, "catch (DbUpdateConcurrencyException)", "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))");
            var unique = ExtractCatch(create, "catch (DbUpdateException exception) when (IsUniqueIndexViolation(exception))", "catch (DbUpdateException)");

            bool UsesReplay(string block) =>
                block.Contains("ReplayCheckoutAfterRaceAsync(", StringComparison.Ordinal)
                && block.Contains("RollbackAsync(CancellationToken.None)", StringComparison.Ordinal)
                && block.Contains("db.ChangeTracker.Clear", StringComparison.Ordinal)
                && block.Contains("order.IdempotencyKey == key", StringComparison.Ordinal)
                && block.Contains("requestHash", StringComparison.Ordinal);

            return Task.FromResult(
                UsesReplay(concurrency)
                && UsesReplay(unique)
                && checkout.Contains("httpRequest.Headers[\"Idempotency-Key\"].ToString().Trim()", StringComparison.Ordinal)
                && checkout.Contains("key.Length is < 16 or > 128", StringComparison.Ordinal)
                && checkout.Contains("SHA256.HashData", StringComparison.Ordinal)
                && checkout.Contains("Convert.ToHexString", StringComparison.Ordinal)
                && checkout.Contains("orderedLines", StringComparison.Ordinal)
                && checkout.Contains("normalizedCustomer", StringComparison.Ordinal)
                && checkout.Contains("normalizedCode", StringComparison.Ordinal)
                && checkout.Contains("PaymentMethod = \"cash-on-delivery\"", StringComparison.Ordinal)
                && checkout.Contains("existing.RequestHash", StringComparison.Ordinal)
                && checkout.Contains("IdempotencyKey = key", StringComparison.Ordinal)
                && checkout.Contains("RequestHash = requestHash", StringComparison.Ordinal)
                && checkout.Contains("await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);", StringComparison.Ordinal));
        });

        await checkAsync("C-02 ReplayCheckoutAfterRaceAsync checks ordinal RequestHash + original receipt + conflict + no duplicate reservation + no unrelated retry", () =>
        {
            var repoRoot = FindRepoRoot();
            var checkout = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "CatalogEndpoints.cs"));
            var replayBody = ExtractMethod(checkout, "private static async Task<IResult?> ReplayCheckoutAfterRaceAsync");
            var replayResult = ExtractMethod(checkout, "private static IResult? CheckoutReplayResult");

            return Task.FromResult(
                replayBody.Contains("await rollback();", StringComparison.Ordinal)
                && replayBody.Contains("clearTracked();", StringComparison.Ordinal)
                && replayBody.Contains("await findExisting();", StringComparison.Ordinal)
                && replayBody.Contains("CheckoutReplayResult(existingAfterRace, requestHash);", StringComparison.Ordinal)
                && replayResult.Contains("existingAfterRace.RequestHash", StringComparison.Ordinal)
                && replayResult.Contains("requestHash", StringComparison.Ordinal)
                && replayResult.Contains("StringComparison.Ordinal", StringComparison.Ordinal)
                && replayResult.Contains("Results.Json(ToReceipt(existingAfterRace), statusCode: StatusCodes.Status200OK)", StringComparison.Ordinal)
                && replayResult.Contains("already used for a different checkout request", StringComparison.Ordinal)
                && replayResult.Contains("Results.Conflict", StringComparison.Ordinal)
                && !replayBody.Contains("db.Orders.Add", StringComparison.Ordinal)
                && !replayBody.Contains("Reserved +=", StringComparison.Ordinal)
                && !replayBody.Contains("SaveChangesAsync", StringComparison.Ordinal)
                && !replayBody.Contains("Task.Delay", StringComparison.Ordinal)
                && !replayBody.Contains("while (", StringComparison.Ordinal));
        });

        await checkAsync("H-03 discount consumption is an atomic conditional update inside the checkout transaction before order save", () =>
        {
            var repoRoot = FindRepoRoot();
            var checkout = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "CatalogEndpoints.cs"));
            var create = ExtractCreateCheckout(checkout);
            var incrementIndex = create.IndexOf("ExecuteUpdateAsync(setter => setter.SetProperty(item => item.UsageCount, item => item.UsageCount + 1)", StringComparison.Ordinal);
            var firstSaveIndex = create.IndexOf("await db.SaveChangesAsync(cancellationToken);", StringComparison.Ordinal);
            var transactionIndex = create.IndexOf("await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);", StringComparison.Ordinal);

            return Task.FromResult(
                transactionIndex >= 0
                && incrementIndex > transactionIndex
                && firstSaveIndex > incrementIndex
                && create.Contains("item.MaxUsageCount == null || item.UsageCount < item.MaxUsageCount", StringComparison.Ordinal)
                && create.Contains("This discount code has reached its usage limit.", StringComparison.Ordinal)
                && create.Contains("order.DiscountId = discount.Id;", StringComparison.Ordinal));
        });

        await checkAsync("H-03 cancellation restores discount usage exactly once inside the order transaction before save", () =>
        {
            var repoRoot = FindRepoRoot();
            var admin = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "Endpoints", "AdminCatalogEndpoints.cs"));
            var start = admin.IndexOf("orders.MapPatch(\"/{id:int}\"", StringComparison.Ordinal);
            var end = admin.IndexOf(".WithName(\"UpdateAdminOrderStatus\")", start >= 0 ? start : 0, StringComparison.Ordinal);
            var segment = start >= 0 && end > start ? admin[start..end] : string.Empty;
            var guardIndex = segment.IndexOf("previousOrderStatus != \"Cancelled\" && nextOrderStatus == \"Cancelled\"", StringComparison.Ordinal);
            var decrementIndex = segment.IndexOf("ExecuteUpdateAsync(setter => setter.SetProperty(item => item.UsageCount, item => item.UsageCount - 1)", StringComparison.Ordinal);
            var rollbackIndex = segment.IndexOf("await transaction.RollbackAsync(CancellationToken.None);", decrementIndex >= 0 ? decrementIndex : 0, StringComparison.Ordinal);
            var saveIndex = segment.IndexOf("await db.SaveChangesAsync(cancellationToken);", StringComparison.Ordinal);

            return Task.FromResult(
                guardIndex >= 0
                && decrementIndex > guardIndex
                && rollbackIndex > decrementIndex
                && saveIndex > rollbackIndex
                && segment.Contains("order.DiscountId is { } discountId", StringComparison.Ordinal)
                && segment.Contains("item.UsageCount > 0", StringComparison.Ordinal)
                && segment.Contains("DiscountUsageRestoration", StringComparison.Ordinal)
                && segment.Contains("StatusCodes.Status503ServiceUnavailable", StringComparison.Ordinal));
        });

        await checkAsync("C-02 unrelated DbUpdateException without relevant race is not converted to replay", () =>
        {
            var unrelated = new DbUpdateException("simulated unrelated database error");
            return Task.FromResult(!IsUniqueIndexViolation(unrelated));
        });
    }

    private static bool IsUniqueIndexViolation(DbUpdateException exception)
    {
        // No SQL exception / SQL Server is created. This checks only that arbitrary DbUpdateException
        // isn't classified as a relevant unique-key race; actual 2601/2627 requires SQL verification.
        var method = typeof(CatalogEndpoints).GetMethod(
            "IsUniqueIndexViolation",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return method is not null && (bool)method.Invoke(null, [exception])!;
    }

    private static Task<IResult?> InvokeReplay(
        Func<Task> rollback,
        Action clearTracked,
        Func<Task<Order?>> findExisting,
        string requestHash)
    {
        var method = typeof(CatalogEndpoints).GetMethod(
            "ReplayCheckoutAfterRaceAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        if (method is null) throw new InvalidOperationException("ReplayCheckoutAfterRaceAsync is missing.");
        return (Task<IResult?>)method.Invoke(null, [rollback, clearTracked, findExisting, requestHash])!;
    }

    private static Order CreateOrder(string key, string requestHash, decimal total = 10m) => new()
    {
        Id = 77,
        OrderNumber = "KMR-RACE-77",
        IdempotencyKey = key,
        RequestHash = requestHash,
        CurrencyCode = "EGP",
        Subtotal = total,
        TotalAmount = total,
        OrderStatus = "New",
        PaymentStatus = "Pending",
        FulfillmentStatus = "Unfulfilled",
        CreatedAt = DateTimeOffset.UnixEpoch,
        UpdatedAt = DateTimeOffset.UnixEpoch,
    };

    private static bool ValueContains(object? value, string text)
    {
        if (value is null) return false;
        var property = value.GetType().GetProperty("detail") ?? value.GetType().GetProperty("Detail");
        return property?.GetValue(value)?.ToString()?.Contains(text, StringComparison.Ordinal) == true;
    }

    private static int CountOccurrences(string value, string needle) =>
        value.Split(needle, StringSplitOptions.None).Length - 1;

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

    private static string ExtractCreateCheckout(string source)
    {
        var start = source.IndexOf("endpoints.MapPost(CreateOrderRoute", StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var end = source.IndexOf(".WithName(\"CreateCheckoutOrder\")", start, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    private static string ExtractCatch(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    private static string ExtractMethod(string source, string marker)
    {
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        var next = source.IndexOf("\n    private static", start + marker.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }
}
