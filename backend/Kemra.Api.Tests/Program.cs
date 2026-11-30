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

// Optional individual suite selection. Validate before starting any app or accessing a database.
const string P2SqlSuite = "admin-product-p2-sql";
const string P2UnitSuite = "admin-product-p2-unit";
string? selectedSuite = null;
for (var index = 0; index < args.Length; index++)
{
    var argument = args[index];
    if (string.Equals(argument, "--suite", StringComparison.Ordinal))
    {
        if (index + 1 >= args.Length
            || string.IsNullOrWhiteSpace(args[index + 1])
            || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("--suite requires a suite name. Supported suites: admin-product-p2-sql, admin-product-p2-unit.");
            return 1;
        }

        if (selectedSuite is not null)
        {
            Console.Error.WriteLine("--suite may only be specified once.");
            return 1;
        }

        selectedSuite = args[++index];
    }
    else if (argument.StartsWith("--suite=", StringComparison.Ordinal))
    {
        if (selectedSuite is not null)
        {
            Console.Error.WriteLine("--suite may only be specified once.");
            return 1;
        }

        selectedSuite = argument["--suite=".Length..];
    }
}

if (selectedSuite is not null
    && !string.Equals(selectedSuite, P2SqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, P2UnitSuite, StringComparison.Ordinal))
{
    Console.Error.WriteLine("Unknown test suite. Supported suites: admin-product-p2-sql, admin-product-p2-unit.");
    return 1;
}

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
        // Secure cookies are never sent over plain http by the .NET cookie jar. Test apps
        // therefore use the local development certificate over https. Kestrel rejects
        // dynamic ports with the "localhost" host name, so bind the loopback IP directly.
        "--urls", "https://127.0.0.1:0",
        "--contentRoot", apiContentRoot,
        // Test process only: even the default provider configuration must not depend on
        // Windows Event Log access. SmokeIsolationChecks also clears the provider list.
        "--Logging:EventLog:LogLevel:Default=None"
    };
    args.AddRange(extraArgs ?? []);

    // Per-app temporary key directory. The hosting startup below reads these values while
    // WebApplication.CreateBuilder is still running, before KemraApi.CreateApp calls Build.
    var keyDirectory = Path.Combine(
        Path.GetTempPath(),
        $"kemra-smoke-dp-{Guid.NewGuid():N}");
    Directory.CreateDirectory(keyDirectory);

    var previousHostingStartup = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting);
    var previousKeyDirectory = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting);
    Environment.SetEnvironmentVariable(
        SmokeDataProtectionStartup.HostingStartupSetting,
        SmokeDataProtectionStartup.TestAssemblyName);
    Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, keyDirectory);
    SmokeDataProtectionStartup.CurrentKeyDirectory = keyDirectory;

    WebApplication? app = null;
    try
    {
        app = KemraApi.CreateApp(args.ToArray());

        configure?.Invoke(app);
        await app.StartAsync();

        var boundAddress = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(boundAddress))
        {
            throw new InvalidOperationException("Kestrel did not report a bound address.");
        }

        // Test-only certificate acceptance: the harness never changes the machine trust
        // store and never writes a certificate or secret into the repository.
        using var client = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        {
            BaseAddress = new Uri(boundAddress)
        };
        await runChecks(app, client);
    }
    finally
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        Environment.SetEnvironmentVariable(
            SmokeDataProtectionStartup.HostingStartupSetting,
            previousHostingStartup);
        Environment.SetEnvironmentVariable(
            SmokeDataProtectionStartup.KeyDirectorySetting,
            previousKeyDirectory);
        SmokeDataProtectionStartup.CurrentKeyDirectory = null;

        if (Directory.Exists(keyDirectory))
        {
            try
            {
                Directory.Delete(keyDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort only; never touch the permanent user-profile key store.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort only; never touch the permanent user-profile key store.
            }
        }
    }
}

int Complete()
{
    if (failures.Count > 0)
    {
        Console.Error.WriteLine($"Smoke tests failed: {string.Join(", ", failures)}");
        return 1;
    }

    Console.WriteLine("All smoke tests passed.");
    return 0;
}

if (string.Equals(selectedSuite, P2UnitSuite, StringComparison.Ordinal))
{
    // Non-SQL P2-only mode: no SQL integration suite is invoked; no database connection.
    await AdminProductP2EndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, P2SqlSuite, StringComparison.Ordinal))
{
    // P2-only mode: reuse CheckAsync + WithAppAsync and do not invoke any other suite.
    await AdminProductP2SqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

// Default full-suite mode retains the original order: pure model checks run first.
await CatalogModelChecks.RunAsync(CheckAsync);
await InventoryModelChecks.RunAsync(CheckAsync);
await OrderModelChecks.RunAsync(CheckAsync);
await IdentityModelChecks.RunAsync(CheckAsync);
await BannerModelChecks.RunAsync(CheckAsync);
await StoreSettingsModelChecks.RunAsync(CheckAsync);
await DiscountModelChecks.RunAsync(CheckAsync);
await OwnerProvisioningChecks.RunAsync(CheckAsync);

// Harness-only auth checks add a test scheme and probe endpoint to a test app instance.
await AuthInfrastructureChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure));

// CSRF, CORS-credentials, rate limiting and Owner-only logout are exercised over HTTP.
// Credential checks against the real Identity store stay deferred until a disposable database.
await AuthEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure));

// Regression: the real local API runs on http://localhost:5080, so Development must not
// reject CSRF issuance with 500 just because the cookie policy is strict elsewhere.
await AuthEndpointChecks.RunDevelopmentHttpCsrfCheckAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Test-only isolation: temporary Data Protection keys and Console-only logging for every app.
await SmokeIsolationChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure));

// Admin catalog read slice: authorization and DTO/query checks need no database. The
// SQL-backed 200 check needs a dedicated test connection naming the documented test DB.
await AdminCatalogEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Admin collections slice: the same isolation rules and the same explicit SQL opt-in.
await AdminCatalogCollectionEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Admin product list/create slice: DTO, validation, authorization and CSRF checks need no
// database. No SQL-backed happy path is enabled because migrations are not applied here.
await AdminProductEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Admin product P2 details/update/delete: no-DB route, DTO, validation, ETag, CSRF and
// authorization checks. No SQL concurrency or deletion happy-path is enabled here.
await AdminProductP2EndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Optional SQL Server deletion checks use only a migrated disposable test DB; never production.
await AdminProductP2SqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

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
        // WithAppAsync already neutralises EventLog for every smoke app; no production
        // configuration is changed to achieve that.
        extraArgs: []);
}

await CheckAsync("smoke Data Protection temporary directories are removed", () =>
    Task.FromResult(
        !Directory.EnumerateDirectories(
            Path.GetTempPath(),
            "kemra-smoke-dp-*",
            SearchOption.TopDirectoryOnly).Any()));

return Complete();
