using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Kemra.Api.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

// Dependency-free smoke test: no test framework packages are available in the local
// NuGet cache, so this console project exercises the real app pipeline over HTTP.
var failures = new List<string>();

async Task CheckAsync(string name, Func<Task<bool>> assertion)
{
    try
    {
        if (await assertion())
        {
            Console.WriteLine($"PASS  {name}");
        }
        else
        {
            failures.Add(name);
            Console.WriteLine($"FAIL  {name}");
        }
    }
    catch (Exception ex)
    {
        failures.Add(name);
        Console.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

await CatalogModelChecks.RunAsync(CheckAsync);

// Point every test app at the API project's own appsettings files, regardless of the
// directory from which `dotnet run` was invoked.
var apiContentRoot = Path.GetFullPath(
    Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));

string[] expectedDevelopmentOrigins =
[
    "http://localhost:5173",
    "http://127.0.0.1:5173",
    "http://localhost:4173",
    "http://127.0.0.1:4173"
];

async Task WithAppAsync(
    string environment,
    Func<WebApplication, HttpClient, Task> runChecks,
    Action<WebApplication>? configure = null,
    string[]? extraArgs = null)
{
    var args = new List<string>
    {
        "--environment", environment,
        "--urls", "http://127.0.0.1:0",
        "--contentRoot", apiContentRoot
    };
    args.AddRange(extraArgs ?? []);

    var app = KemraApi.CreateApp(args.ToArray());

    configure?.Invoke(app);
    await app.StartAsync();

    try
    {
        var boundAddress = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(boundAddress))
        {
            throw new InvalidOperationException("Kestrel did not report a bound address.");
        }

        using var client = new HttpClient { BaseAddress = new Uri(boundAddress) };
        await runChecks(app, client);
    }
    finally
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

// Read-only catalog checks use the same app pipeline with ConnectionStrings__Kemra
// supplied by the process environment; no rows are created or changed.
await CatalogEndpointChecks.RunAsync(CheckAsync, (environment, runChecks) =>
    WithAppAsync(environment, runChecks));

static string[] GetAllowedOrigins(WebApplication app) =>
    app.Configuration.GetSection("Cors:AllowedOrigins")
        .GetChildren()
        .Select(section => section.Value ?? string.Empty)
        .ToArray();

static async Task<string?> GetAllowOriginAsync(HttpClient client, string origin, string path)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    request.Headers.TryAddWithoutValidation("Origin", origin);
    using var response = await client.SendAsync(request);
    return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values)
        ? values.FirstOrDefault()
        : null;
}

// Test-only route: it is mapped on the smoke-test app instance below, never in Kemra.Api.
static string ThrowSmokeException() =>
    throw new InvalidOperationException("smoke-test exception");

await WithAppAsync("Development", async (app, client) =>
{
    await CheckAsync("Development CORS configuration allows only the four Vite origins", () =>
        Task.FromResult(GetAllowedOrigins(app)
            .SequenceEqual(expectedDevelopmentOrigins, StringComparer.Ordinal)));

    await CheckAsync("GET /api/v1/health returns HTTP 200", async () =>
    {
        var response = await client.GetAsync(HealthEndpoints.Route);
        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
        return response.StatusCode == HttpStatusCode.OK;
    });

    await CheckAsync("health payload has status, service and checkedAt", async () =>
    {
        var payload = await client.GetFromJsonAsync<HealthResponse>(HealthEndpoints.Route);
        return payload is { Status: "ok", Service: "kemra-api" } && payload.CheckedAt != default;
    });

    await CheckAsync("CORS returns Access-Control-Allow-Origin for each configured Vite origin", async () =>
    {
        foreach (var origin in expectedDevelopmentOrigins)
        {
            var allowed = await GetAllowOriginAsync(client, origin, HealthEndpoints.Route);
            if (!string.Equals(allowed, origin, StringComparison.Ordinal)) return false;
        }

        return true;
    });

    await CheckAsync("CORS omits Access-Control-Allow-Origin for a disallowed origin", async () =>
    {
        var allowed = await GetAllowOriginAsync(client, "https://not-allowed.example", HealthEndpoints.Route);
        return allowed is null;
    });

    await CheckAsync("OpenAPI document exposes the health path in Development", async () =>
    {
        var response = await client.GetAsync("/openapi/v1.json");
        Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
        if (response.StatusCode != HttpStatusCode.OK) return false;

        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        return document.TryGetProperty("paths", out var paths)
            && paths.TryGetProperty(HealthEndpoints.Route, out _);
    });
});

foreach (var environment in new[] { "Testing", "Production" })
{
    await WithAppAsync(
        environment,
        async (app, client) =>
        {
            await CheckAsync($"{environment} CORS configuration allows no origins", () =>
                Task.FromResult(GetAllowedOrigins(app).Length == 0));

            await CheckAsync($"{environment} CORS omits Access-Control-Allow-Origin", async () =>
            {
                var allowed = await GetAllowOriginAsync(client, "http://localhost:5173", HealthEndpoints.Route);
                return allowed is null;
            });

            if (environment == "Production")
            {
                await CheckAsync("Production smoke app disables the Windows EventLog provider", () =>
                    Task.FromResult(string.Equals(
                        app.Configuration["Logging:EventLog:LogLevel:Default"],
                        "None",
                        StringComparison.OrdinalIgnoreCase)));

                await CheckAsync("OpenAPI document is not exposed in Production", async () =>
                {
                    var response = await client.GetAsync("/openapi/v1.json");
                    Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                    return response.StatusCode == HttpStatusCode.NotFound;
                });

                await CheckAsync("Problem Details handles an exception as unified JSON", async () =>
                {
                    var response = await client.GetAsync("/__smoke/throw");
                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                    Console.WriteLine($"      content-type = {mediaType}");

                    if (response.StatusCode != HttpStatusCode.InternalServerError
                        || !string.Equals(mediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"      body = {await response.Content.ReadAsStringAsync()}");
                        return false;
                    }

                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var problem = document.RootElement;
                    return problem.ValueKind == JsonValueKind.Object
                        && problem.TryGetProperty("type", out _)
                        && problem.TryGetProperty("title", out var title)
                        && title.GetString() is { Length: > 0 }
                        && problem.TryGetProperty("status", out var status)
                        && status.GetInt32() == 500;
                });
            }
        },
        app =>
        {
            if (environment == "Production")
            {
                app.MapGet("/__smoke/throw", ThrowSmokeException);
            }
        },
        // EventLog needs OS write permissions on Windows; the smoke app must not use it.
        extraArgs: environment == "Production"
            ? ["--Logging:EventLog:LogLevel:Default=None"]
            : []);
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"Smoke tests failed: {string.Join(", ", failures)}");
    return 1;
}

Console.WriteLine("All smoke tests passed.");
return 0;
