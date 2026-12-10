using System.Net;
using Kemra.Api;
using Microsoft.AspNetCore.Builder;

namespace Kemra.Api.Tests;

/// <summary>
/// Development CORS checks (no database is opened: the health endpoint and
/// preflight short-circuits never reach a query). Proves the explicit Vite dev
/// origins are allowed with credentials policy and that unknown origins get no
/// Access-Control-Allow-Origin header, plus the Development-only fallback when
/// configuration supplies no origins (e.g. wrong content root at launch).
/// Production behaviour is unchanged: no fallback origins outside Development.
/// </summary>
public static class CorsDevChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await checkAsync("ResolveCorsOrigins falls back to the explicit Vite dev origins in Development only", () =>
        {
            var devFallback = KemraApi.ResolveCorsOrigins("Development", []);
            var devNull = KemraApi.ResolveCorsOrigins("Development", null);
            var prodEmpty = KemraApi.ResolveCorsOrigins("Production", []);
            var testingEmpty = KemraApi.ResolveCorsOrigins("Testing", []);
            var configuredWins = KemraApi.ResolveCorsOrigins("Development", ["https://custom.example.test"]);
            return Task.FromResult(
                devFallback.Contains("http://localhost:5173")
                && devFallback.Contains("http://127.0.0.1:5173")
                && devFallback.Contains("http://localhost:4173")
                && devFallback.Contains("http://127.0.0.1:4173")
                && devNull.SequenceEqual(devFallback)
                && prodEmpty.Length == 0
                && testingEmpty.Length == 0
                && configuredWins.SequenceEqual(["https://custom.example.test"]));
        });

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("CORS allows localhost and 127.0.0.1 Vite origins on credentialed reads", async () =>
            {
                var localhost = await GetWithOrigin(client, "http://localhost:5173");
                var loopback = await GetWithOrigin(client, "http://127.0.0.1:5173");
                return localhost is { Status: HttpStatusCode.OK, AllowOrigin: "http://localhost:5173" }
                    && loopback is { Status: HttpStatusCode.OK, AllowOrigin: "http://127.0.0.1:5173" };
            });

            await checkAsync("CORS sends no allow-origin header for a disallowed origin", async () =>
            {
                var evil = await GetWithOrigin(client, "https://evil.test");
                return evil is { Status: HttpStatusCode.OK, AllowOrigin: null };
            });

            await checkAsync("CORS preflight to the public banners route succeeds for the dev origin", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/catalog/banners");
                request.Headers.TryAddWithoutValidation("Origin", "http://localhost:5173");
                request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
                var response = await client.SendAsync(request);
                return (int)response.StatusCode is >= 200 and < 300
                    && response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values)
                    && values.Contains("http://localhost:5173");
            });
        }, null, null);
    }

    private static async Task<(HttpStatusCode Status, string? AllowOrigin)> GetWithOrigin(HttpClient client, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        request.Headers.TryAddWithoutValidation("Origin", origin);
        var response = await client.SendAsync(request);
        return (response.StatusCode,
            response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.FirstOrDefault() : null);
    }
}
