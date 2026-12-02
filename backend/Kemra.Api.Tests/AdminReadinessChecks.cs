using System.Net;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>Readiness verified with a substitute probe; no SQL Server is contacted.</summary>
public static class AdminReadinessChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("Readiness returns 200 ready when substitute dependency is ready", async () =>
        {
            var (status, body) = await ProbeAsync(ready: true);
            return status == HttpStatusCode.OK && body.Contains("\"status\":\"ready\"", StringComparison.OrdinalIgnoreCase);
        });

        await checkAsync("Readiness returns safe 503 without dependency details when not ready", async () =>
        {
            var (status, body) = await ProbeAsync(ready: false);
            return status == HttpStatusCode.ServiceUnavailable
                && !body.Contains("SqlException", StringComparison.OrdinalIgnoreCase)
                && !body.Contains("password", StringComparison.OrdinalIgnoreCase)
                && !body.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase);
        });

        await checkAsync("Liveness remains separate and does not require database", async () =>
        {
            var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
            await using var app = builder.Build();
            app.MapHealthEndpoints();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            using var response = await client.GetAsync(HealthEndpoints.Route);
            return response.StatusCode == HttpStatusCode.OK;
        });
    }

    private static async Task<(HttpStatusCode Status, string Body)> ProbeAsync(bool ready)
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        builder.Services.AddSingleton<IDatabaseReadinessProbe>(new FakeReadinessProbe(ready));
        await using var app = builder.Build();
        app.MapHealthEndpoints();
        await app.StartAsync();
        var address = app.Urls.First();
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        using var response = await client.GetAsync(HealthEndpoints.ReadinessRoute);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private sealed class FakeReadinessProbe(bool ready) : IDatabaseReadinessProbe
    {
        public Task<bool> IsReadyAsync(CancellationToken cancellationToken = default) => Task.FromResult(ready);
    }
}
