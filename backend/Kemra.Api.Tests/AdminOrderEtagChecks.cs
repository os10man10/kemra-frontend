using System.Reflection;
using System.Text.Json;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Kemra.Api.Tests;

/// <summary>Focused no-database contract checks for AdminOrderDto ETag serialization and If-Match.</summary>
public static class AdminOrderEtagChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("AdminOrderDto serializes ETag as eTag with its exact quoted strong value", () =>
        {
            const string etag = "\"AAAA+BBBB/CCCC==\"";
            var dto = CreateOrderDto(etag);
            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            return Task.FromResult(
                root.TryGetProperty("eTag", out var eTag)
                && eTag.GetString() == etag
                && !root.TryGetProperty("etag", out _)
                && !root.TryGetProperty("ETag", out _));
        });

        await checkAsync("ETag If-Match uses FormatProductTag and CheckIfMatch preserves matching + mismatch + invalid + missing semantics", () =>
        {
            byte[] rowVersion = [1, 2, 3, 4, 5, 255];
            var tag = AdminCatalogEndpoints.FormatProductTag(rowVersion);
            var context = new DefaultHttpContext();
            context.Request.Headers.IfMatch = tag;

            var matching = AdminCatalogEndpoints.CheckIfMatch(context.Request, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Match;
            context.Request.Headers.IfMatch = AdminCatalogEndpoints.FormatProductTag([9, 9, 9]);
            var mismatch = AdminCatalogEndpoints.CheckIfMatch(context.Request, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Mismatch;
            context.Request.Headers.IfMatch = "*";
            var invalid = AdminCatalogEndpoints.CheckIfMatch(context.Request, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Invalid;
            context.Request.Headers.Remove("If-Match");
            var missing = AdminCatalogEndpoints.CheckIfMatch(context.Request, rowVersion) == AdminCatalogEndpoints.IfMatchResult.Missing;

            return Task.FromResult(matching && mismatch && invalid && missing && tag == FormatProductTag(rowVersion));
        });

        await checkAsync("IfMatchFailure preserves 428 Missing + 400 Invalid + 412 Mismatch; syntax rejects weak/wildcard", () =>
        {
            var method = typeof(AdminCatalogEndpoints).GetMethod("IfMatchFailure", BindingFlags.NonPublic | BindingFlags.Static);
            if (method is null) return Task.FromResult(false);

            int? Status(AdminCatalogEndpoints.IfMatchResult result) =>
                ((IResult)method.Invoke(null, [result])!) is IStatusCodeHttpResult statusResult
                    ? statusResult.StatusCode
                    : null;

            var context = new DefaultHttpContext();
            context.Request.Headers.IfMatch = "W/\"AAAA\"";
            var weakRejected = AdminCatalogEndpoints.ValidateIfMatchSyntax(context.Request) == AdminCatalogEndpoints.IfMatchResult.Invalid;
            context.Request.Headers.IfMatch = "*";
            var wildcardRejected = AdminCatalogEndpoints.ValidateIfMatchSyntax(context.Request) == AdminCatalogEndpoints.IfMatchResult.Invalid;

            return Task.FromResult(
                Status(AdminCatalogEndpoints.IfMatchResult.Missing) == StatusCodes.Status428PreconditionRequired
                && Status(AdminCatalogEndpoints.IfMatchResult.Invalid) == StatusCodes.Status400BadRequest
                && Status(AdminCatalogEndpoints.IfMatchResult.Mismatch) == StatusCodes.Status412PreconditionFailed
                && weakRejected
                && wildcardRejected);
        });

        await checkAsync("Frontend AdminOrder service reads eTag and sends it verbatim as If-Match for shared order updates", () =>
        {
            var repoRoot = FindRepoRoot();
            var source = File.ReadAllText(Path.Combine(repoRoot, "src", "pages", "Admin", "adminOrders.js"));
            var shipping = File.ReadAllText(Path.Combine(repoRoot, "src", "pages", "Admin", "AdminShippingPage.jsx"));
            var orders = File.ReadAllText(Path.Combine(repoRoot, "src", "pages", "Admin", "AdminOrdersPage.jsx"));
            return Task.FromResult(
                source.Contains("etag: responseEtag || order.eTag || \"\"", StringComparison.Ordinal)
                && !source.Contains("order.etag || \"\"", StringComparison.Ordinal)
                && source.Contains("\"If-Match\": order.etag", StringComparison.Ordinal)
                && shipping.Contains("updateAdminOrder(shipment.source", StringComparison.Ordinal)
                && orders.Contains("updateAdminOrder(order", StringComparison.Ordinal));
        });
    }

    private static string FormatProductTag(byte[] rowVersion) => "\"" + Convert.ToBase64String(rowVersion) + "\"";

    private static AdminOrderDto CreateOrderDto(string etag) => new(
        41,
        "KMR-TEST-41",
        "EGP",
        10m,
        0m,
        null,
        0m,
        0m,
        10m,
        "Confirmed",
        "Pending",
        "Unfulfilled",
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch,
        etag,
        new OrderCustomerSnapshotDto("Test", "000", null, "Address", "City", null, "Egypt", null),
        []);

    private static string FindRepoRoot()
    {
        var current = AppContext.BaseDirectory;
        for (var i = 0; i < 8; i++)
        {
            if (Directory.Exists(Path.Combine(current, "src", "pages", "Admin"))) return current;
            var parent = Directory.GetParent(current);
            if (parent is null) break;
            current = parent.FullName;
        }

        // Kemra.Api.Tests normally starts one process; prefer repository root passed by harness.
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }
}
