using System.Net;
using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>No-database checks for public catalog input caps and per-IP flood protection.</summary>
public static class CatalogProtectionChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("public catalog search/slug/audience length caps are 100/128 and match requirements", () =>
            Task.FromResult(
                CatalogQueries.SearchMaxLength == 100
                && CatalogQueries.SlugMaxLength == 128
                && CatalogQueries.AudienceCodeMaxLength == 128));

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("catalog search rejects 101 characters with ValidationProblem before any query", async () =>
                await RejectsTooLongAsync(client, "search", CatalogQueries.SearchMaxLength));
            await checkAsync("catalog categorySlug rejects 129 characters with ValidationProblem before any query", async () =>
                await RejectsTooLongAsync(client, "categorySlug", CatalogQueries.SlugMaxLength));
            await checkAsync("catalog collectionSlug rejects 129 characters with ValidationProblem before any query", async () =>
                await RejectsTooLongAsync(client, "collectionSlug", CatalogQueries.SlugMaxLength));
            await checkAsync("catalog audienceCode rejects 129 characters with ValidationProblem before any query", async () =>
                await RejectsTooLongAsync(client, "audienceCode", CatalogQueries.AudienceCodeMaxLength));

            await checkAsync("every public /api/v1/catalog route has per-IP rate limiting", () =>
            {
                var catalogRoutes = app.Services.GetServices<EndpointDataSource>()
                    .SelectMany(source => source.Endpoints)
                    .OfType<RouteEndpoint>()
                    .Where(endpoint => (endpoint.RoutePattern.RawText ?? string.Empty)
                        .StartsWith("/api/v1/catalog", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return Task.FromResult(
                    catalogRoutes.Length >= 4
                    && catalogRoutes.All(endpoint =>
                        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
                            == CatalogEndpoints.CatalogRateLimitPolicy));
            });
        }, null, null);
    }

    public static async Task RunRateLimitChecksAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("public catalog per-IP fixed window allows 120/minute and returns 429", async () =>
        {
            return await withAppAsyncRateLimitProbe(withAppAsync);
        });
    }

    private static async Task<bool> withAppAsyncRateLimitProbe(
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        var observed = new List<HttpStatusCode>();
        await withAppAsync("Development", async (_, client) =>
        {
            var tooLong = new string('x', CatalogQueries.SearchMaxLength + 1);
            var requestPath = CatalogEndpoints.ProductsRoute + "?search=" + Uri.EscapeDataString(tooLong);
            for (var attempt = 1; attempt <= 120; attempt++)
            {
                using var response = await client.GetAsync(requestPath);
                observed.Add(response.StatusCode);
                if (response.StatusCode != HttpStatusCode.BadRequest) return;
            }

            using var rejected = await client.GetAsync(requestPath);
            observed.Add(rejected.StatusCode);
        }, null, null);
        return observed.Take(120).All(status => status == HttpStatusCode.BadRequest)
            && observed.LastOrDefault() == HttpStatusCode.TooManyRequests;
    }

    private static async Task<bool> RejectsTooLongAsync(HttpClient client, string key, int maxLength)
    {
        var tooLong = new string('x', maxLength + 1);
        var requestPath = CatalogEndpoints.ProductsRoute + "?" + key + "=" + Uri.EscapeDataString(tooLong);
        using var response = await client.GetAsync(requestPath);
        if (response.StatusCode != HttpStatusCode.BadRequest) return false;
        if (response.Content.Headers.ContentType?.MediaType?.Contains("problem+json", StringComparison.OrdinalIgnoreCase) != true
            && response.Content.Headers.ContentType?.MediaType != "application/problem+json") return false;

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("errors", out var errors)
            && errors.TryGetProperty(key, out var keyErrors)
            && keyErrors.ValueKind == JsonValueKind.Array
            && keyErrors.GetArrayLength() > 0;
    }
}
