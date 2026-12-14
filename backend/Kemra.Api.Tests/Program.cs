using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Kemra.Api.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Dependency-free smoke test: no test framework packages are available in the local
// NuGet cache, so this console project exercises the real app pipeline over HTTP.
var failures = new List<string>();

// Optional individual suite selection. Validate before starting any app or accessing a database.
const string P2SqlSuite = "admin-product-p2-sql";
const string P2DeleteSqlSuite = "admin-product-delete-sql";
const string Phase2FinalSuite = "phase2-final";
const string Phase2MediaSuite = "phase2-media";
const string P1UnitSuite = "admin-product-p1-unit";
const string P2UnitSuite = "admin-product-p2-unit";
const string H01InventorySuite = "h01-inventory-unit";
const string H01InventorySqlSuite = "h01-inventory-sql";
const string StoreSettingsUnitSuite = "store-settings-unit";
const string CheckoutConcurrencyUnitSuite = "checkout-concurrency-unit";
const string CheckoutReservationSqlSuite = "checkout-reservation-sql";
const string DiscountUnitSuite = "discount-unit";
const string DiscountUsageSqlSuite = "discount-usage-sql";
const string DiscountUsageGroupASqlSuite = "discount-usage-a-sql";
const string DiscountUsageGroupBSqlSuite = "discount-usage-b-sql";
const string DiscountUsageGroupCSqlSuite = "discount-usage-c-sql";
const string CategorySqlSuite = "admin-category-sql";
const string CollectionSqlSuite = "admin-collection-sql";
const string SqlGatePolicySuite = "admin-sql-gate-policy";
const string MssqlSrvDisposableSuite = "admin-mssqlsrv-disposable";
const string Phase14cSqlSuite = "admin-catalog-phase-1-4c-sql";
const string TransportSecuritySuite = "transport-security";
const string AdminCatalogHttpContractSuite = "admin-catalog-http-contract";
const string CatalogSqlSuite = "admin-catalog-public-sql";
const string AdminOwnerSessionSuite = "admin-owner-session";
const string AdminReadinessSuite = "admin-readiness";
const string AdminCatalogIntegritySuite = "admin-catalog-integrity";
const string SmokeIsolationSuite = "admin-smoke-isolation";
const string DisposableOwnerCsrfSuite = "disposable-owner-csrf";
const string AdminSqlLifecycleSuite = "admin-sql-lifecycle";
const string AdminSqlOwnerRaceSuite = "admin-sql-owner-race";
const string TestSelectorDispatchSuite = "test-selector-dispatch";
const string KemraHttpE2ESuite = "admin-kemra-http-e2e";
const string BannerModelSuite = "banner-model";
const string BannerApiSuite = "banner-api";
const string BannerIntegrationSuite = "banner-integration-sql";
const string CorsDevSuite = "cors-dev";
const string MediaUploadValidatorSuite = "media-upload-validator";
const string AdminPermissionMatrixSuite = "admin-permission-matrix";
const string G4Migration15RunnerSuite = "admin-g4-migration15-runner";
const string G4Migration15PreflightLiveSuite = "admin-g4-migration15-preflight-live";
const string G4Migration14RunnerSuite = "admin-g4-migration14-runner";
const string AdminAuthEndpointsSuite = "admin-auth-endpoints";
const string PartyModelSuite = "party-model";
const string PartyEndpointsSuite = "party-endpoints";
const string PartySqlSuite = "party-sql";
const string Ph02SqlSuite = "ph02-sql";
const string KemraDevMigrationExecutorSuite = "kemra-dev-migration-executor";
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
            Console.Error.WriteLine("--suite requires a suite name. Supported suites: admin-product-p2-sql, admin-product-delete-sql, admin-product-p1-unit, admin-product-p2-unit, h01-inventory-unit, h01-inventory-sql, store-settings-unit, checkout-concurrency-unit, checkout-reservation-sql, discount-unit, discount-usage-sql, discount-usage-a-sql, discount-usage-b-sql, discount-usage-c-sql, admin-category-sql, admin-collection-sql, admin-sql-gate-policy, admin-catalog-phase-1-4c-sql, transport-security, admin-catalog-http-contract, admin-catalog-public-sql, admin-owner-session, admin-readiness, admin-catalog-integrity, admin-smoke-isolation, banner-model, banner-api, banner-integration-sql, cors-dev, media-upload-validator, phase2-media, admin-mssqlsrv-disposable, admin-permission-matrix, admin-g4-migration15-runner, admin-g4-migration15-preflight-live, party-model, party-endpoints, party-sql, ph02-sql.");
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
    && !string.Equals(selectedSuite, P2DeleteSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, P1UnitSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, P2UnitSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, H01InventorySuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, H01InventorySqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, StoreSettingsUnitSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CheckoutConcurrencyUnitSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CheckoutReservationSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DiscountUnitSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DiscountUsageSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DiscountUsageGroupASqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DiscountUsageGroupBSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DiscountUsageGroupCSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CategorySqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CollectionSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, SqlGatePolicySuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, Phase14cSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, TransportSecuritySuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminCatalogHttpContractSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CatalogSqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminOwnerSessionSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminAuthEndpointsSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, KemraDevMigrationExecutorSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminReadinessSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminCatalogIntegritySuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, SmokeIsolationSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, DisposableOwnerCsrfSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminSqlLifecycleSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminSqlOwnerRaceSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, TestSelectorDispatchSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, KemraHttpE2ESuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, BannerModelSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, BannerApiSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, BannerIntegrationSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, CorsDevSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, AdminPermissionMatrixSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, G4Migration15RunnerSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, G4Migration15PreflightLiveSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, G4Migration14RunnerSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, MediaUploadValidatorSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, Phase2FinalSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, Phase2MediaSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, PartyModelSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, PartyEndpointsSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, PartySqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, Ph02SqlSuite, StringComparison.Ordinal)
    && !string.Equals(selectedSuite, MssqlSrvDisposableSuite, StringComparison.Ordinal))
{
    Console.Error.WriteLine("Unknown test suite. Supported suites: admin-product-p2-sql, admin-product-delete-sql, admin-product-p1-unit, admin-product-p2-unit, h01-inventory-unit, h01-inventory-sql, store-settings-unit, checkout-concurrency-unit, checkout-reservation-sql, discount-unit, discount-usage-sql, discount-usage-a-sql, discount-usage-b-sql, discount-usage-c-sql, admin-category-sql, admin-collection-sql, admin-sql-gate-policy, admin-catalog-phase-1-4c-sql, transport-security, admin-catalog-http-contract, admin-catalog-public-sql, admin-owner-session, admin-readiness, admin-catalog-integrity, admin-smoke-isolation, banner-model, banner-api, banner-integration-sql, cors-dev, media-upload-validator, phase2-media, admin-mssqlsrv-disposable, admin-permission-matrix, admin-g4-migration15-runner, admin-g4-migration15-preflight-live, admin-auth-endpoints, admin-g4-migration14-runner, kemra-dev-migration-executor, party-model, party-endpoints, party-sql, ph02-sql.");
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

// Replaces every EF-backed Identity store with one shared in-memory persisted store so
// auth smoke apps never open a SQL connection (login, cookie validation and session
// validation all resolve UserManager/SignInManager over this same store instance).
void RegisterInMemoryIdentityStores(IServiceCollection services)
{
    var store = new TestPersistedIdentityStore();
    services.RemoveAll<IUserStore<ApplicationUser>>();
    services.AddSingleton<IUserStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserRoleStore<ApplicationUser>>();
    services.AddSingleton<IUserRoleStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserPasswordStore<ApplicationUser>>();
    services.AddSingleton<IUserPasswordStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserSecurityStampStore<ApplicationUser>>();
    services.AddSingleton<IUserSecurityStampStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserLockoutStore<ApplicationUser>>();
    services.AddSingleton<IUserLockoutStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserEmailStore<ApplicationUser>>();
    services.AddSingleton<IUserEmailStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserClaimStore<ApplicationUser>>();
    services.AddSingleton<IUserClaimStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IUserLoginStore<ApplicationUser>>();
    services.AddSingleton<IUserLoginStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IQueryableUserStore<ApplicationUser>>();
    services.AddSingleton<IQueryableUserStore<ApplicationUser>>(store.Users);
    services.RemoveAll<IRoleStore<ApplicationRole>>();
    services.AddSingleton<IRoleStore<ApplicationRole>>(store.Roles);
    services.RemoveAll<IRoleClaimStore<ApplicationRole>>();
    services.AddSingleton<IRoleClaimStore<ApplicationRole>>(store.Roles);
    // PH02: login/logout audit writes go through the scoped DbContext; swap it
    // to a shared-nothing InMemory provider so auth smoke apps still never
    // open a SQL connection.
    services.RemoveAll<DbContextOptions<KemraDbContext>>();
    services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
    services.AddDbContext<KemraDbContext>(options =>
    {
        options.UseInMemoryDatabase("kemra-auth-harness-" + Guid.NewGuid().ToString("N"));
        options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning));
    });
}

async Task WithAppAsync(
    string environment,
    Func<WebApplication, HttpClient, Task> runChecks,
    Action<WebApplication>? configure = null,
    string[]? extraArgs = null,
    Action<IServiceCollection>? configureServices = null)
{
    // API behavior suites use HTTP; only the dedicated transport suite exercises HTTPS.
    // This keeps ordinary endpoint tests independent of machine certificate setup.
    var keyDirectory = Path.Combine(Path.GetTempPath(), $"kemra-smoke-dp-{Guid.NewGuid():N}");
    Directory.CreateDirectory(keyDirectory);

    var args = new List<string>
    {
        "--environment", environment,
        "--urls", "http://127.0.0.1:0",
        "--contentRoot", apiContentRoot,
        // Test process only: even the default provider configuration must not depend on
        // Windows Event Log access. SmokeIsolationChecks also clears the provider list.
        "--Logging:EventLog:LogLevel:Default=None"
    };

    // Capture ORIGINAL process-level values FIRST, before any clearing.
    var previousConnectionStrings = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
    var previousDedicatedSql = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
    var previousHostingStartup = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting);
    var previousKeyDirectory = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting);
    var previousCurrentKeyDirectory = SmokeDataProtectionStartup.CurrentKeyDirectory;

    // Hard isolation from inherited database settings for every non-SQL test app. Clear before
    // constructing the application. Explicit SQL callers append only gate-accepted arguments
    // afterwards; no machine/user env is modified. Original values are restored in finally.
    Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", null);
    Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, null);

    // Safe test configuration: explicit but never opened; no inherited real DB can be reached;
    // no fallback connection string in production code. `Database=NoDatabase` is test-only.
    args.Add("--ConnectionStrings:Kemra=Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;");

    if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
    {
        // Test-only no-op placeholder; no query is performed and no real DB is named.
        args.Add("--AllowedHosts=localhost;127.0.0.1;example.test");
        // Production-labelled test apps boot through the real keys-directory gate (the
        // smoke env-var bypass is honored only in Testing; see KemraApi security fix).
        args.Add($"--DataProtection:KeysDirectory={keyDirectory}");
    }

    args.AddRange(extraArgs ?? []);

    // Per-app temporary key directory. The hosting startup below reads these values while
    // WebApplication.CreateBuilder is still running, before KemraApi.CreateApp calls Build.
    Environment.SetEnvironmentVariable(
        SmokeDataProtectionStartup.HostingStartupSetting,
        SmokeDataProtectionStartup.TestAssemblyName);
    Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, keyDirectory);
    SmokeDataProtectionStartup.CurrentKeyDirectory = keyDirectory;

    WebApplication? app = null;
    try
    {
        app = KemraApi.CreateApp(args.ToArray(), configureServices);

        configure?.Invoke(app);
        await app.StartAsync();

        var boundAddress = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(boundAddress))
        {
            throw new InvalidOperationException("Kestrel did not report a bound address.");
        }

        using var client = new HttpClient()
        {
            BaseAddress = new Uri(boundAddress)
        };
        try
        {
            await runChecks(app, client);
        }
        catch (Exception exception)
        {
            failures.Add($"{environment} smoke request: {exception.GetType().Name}: {exception.Message}");
            Console.WriteLine($"FAIL  {environment} smoke request: {exception}");
        }
    }
    finally
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        // Restore EXACT originals, including null when originally absent, even on throw.
        Environment.SetEnvironmentVariable(
            SmokeDataProtectionStartup.HostingStartupSetting,
            previousHostingStartup);
        Environment.SetEnvironmentVariable(
            SmokeDataProtectionStartup.KeyDirectorySetting,
            previousKeyDirectory);
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", previousConnectionStrings);
        Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, previousDedicatedSql);
        SmokeDataProtectionStartup.CurrentKeyDirectory = previousCurrentKeyDirectory;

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
static int GetFreeTcpPort()
{
    var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

async Task WithHttpAndHttpsAppAsync(
    string environment,
    Func<HttpClient, HttpClient, Task> runChecks,
    string[]? extraArgs = null)
{
    var httpsPort = GetFreeTcpPort();
    var args = new List<string>
    {
        "--environment", environment,
        "--urls", "http://127.0.0.1:0",
        "--HttpsRedirection:HttpsPort", httpsPort.ToString(),
        "--contentRoot", apiContentRoot,
        "--Logging:EventLog:LogLevel:Default=None"
    };

    // Safe explicit test connection; never opened; no inherited real DB; no fallback.
    args.Add("--ConnectionStrings:Kemra=Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;");

    if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
    {
        args.Add("--AllowedHosts=localhost;127.0.0.1;example.test");
    }

    args.AddRange(extraArgs ?? []);

    var keyDirectory = Path.Combine(Path.GetTempPath(), $"kemra-smoke-dp-{Guid.NewGuid():N}");
    Directory.CreateDirectory(keyDirectory);
    if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
    {
        args.Add($"--DataProtection:KeysDirectory={keyDirectory}");
    }

    var previousHostingStartup = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting);
    var previousKeyDirectory = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting);
    var previousConnectionStrings = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
    var previousDedicatedSql = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
    Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting, SmokeDataProtectionStartup.TestAssemblyName);
    Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, keyDirectory);
    Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", null);
    Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, null);
    SmokeDataProtectionStartup.CurrentKeyDirectory = keyDirectory;

    WebApplication? app = null;
    try
    {
        app = KemraApi.CreateApp(
            args.ToArray(),
            services => services.AddHttpsRedirection(options => options.HttpsPort = httpsPort));
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()?.Addresses.ToArray() ?? [];
        var httpAddress = addresses.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(httpAddress))
        {
            throw new InvalidOperationException("Kestrel did not report an HTTP address.");
        }

        // The app sits behind a TLS-terminating proxy in deployment. Exercise the app's
        // trusted forwarded-scheme handling without requiring an OS-installed test cert.
        using var httpsClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(httpAddress) };
        httpsClient.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-Proto", "https");

        using var httpClient = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false
        })
        { BaseAddress = new Uri(httpAddress) };

        try
        {
            await runChecks(httpClient, httpsClient);
        }
        catch (Exception exception)
        {
            failures.Add($"{environment} HTTP/forwarded-scheme smoke request: {exception.GetType().Name}: {exception.Message}");
            Console.WriteLine($"FAIL  {environment} HTTP/forwarded-scheme smoke request: {exception.GetType().Name}: {exception.Message}");
        }
    }
    finally
    {
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting, previousHostingStartup);
        Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, previousKeyDirectory);
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", previousConnectionStrings);
        Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, previousDedicatedSql);
        SmokeDataProtectionStartup.CurrentKeyDirectory = null;

        if (Directory.Exists(keyDirectory))
        {
            try { Directory.Delete(keyDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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

if (string.Equals(selectedSuite, SqlGatePolicySuite, StringComparison.Ordinal))
{
    // Isolated non-SQL gate checks: no app startup, no database connection, no SQL suite.
    await SqlTestConnectionGateChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, G4Migration15RunnerSuite, StringComparison.Ordinal))
{
    // G4-A protected migration runner checks: pure validation + disabled-execution proof. No app
    // startup, no connection, and the runner's Execute mode is disabled in this phase by design.
    await MssqlSrvMigration15RunnerChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, G4Migration14RunnerSuite, StringComparison.Ordinal))
{
    await MssqlSrvMigration14RunnerChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, G4Migration15PreflightLiveSuite, StringComparison.Ordinal))
{
    // G4-B.3 LIVE preflight only: proves EF applied/pending state through the protected factory
    // (interceptor verifies identity/server/DB/DB_ID on first connection). Read-only APIs only —
    // GetAppliedMigrationsAsync/GetPendingMigrationsAsync; ApplyAsync is never called here and
    // ExecuteEnabled remains false. Requires the dedicated env settings; fails closed without them.
    var liveConn = Environment.GetEnvironmentVariable(SqlTestConnectionGate.MssqlServerDisposableTestConnectionSetting);
    var liveDbIdSetting = Environment.GetEnvironmentVariable(SqlTestConnectionGate.MssqlServerExpectedDbIdSetting);
    var liveDbIdGate = SqlTestConnectionGate.EvaluateMssqlServerExpectedDbId(liveDbIdSetting);
    await CheckAsync("G4 preflight live: dedicated connection setting and pinned DB_ID=9 are present", () =>
        Task.FromResult(!string.IsNullOrWhiteSpace(liveConn)
            && liveDbIdGate.IsAccepted
            && string.Equals(liveDbIdGate.ConnectionString, "9", StringComparison.Ordinal)));
    await CheckAsync("G4 preflight live: process identity is exactly KemraMigRunner", () =>
        Task.FromResult(string.Equals(
            System.Security.Principal.WindowsIdentity.GetCurrent().Name,
            MssqlSrvMigration15Runner.ExpectedWindowsIdentity,
            StringComparison.OrdinalIgnoreCase)));
    await CheckAsync("G4 preflight live: execution remains disabled", () =>
        Task.FromResult(!MssqlSrvMigration15Runner.ExecuteEnabled));
    await CheckAsync("G4 preflight live: EF applied/pending state is exactly #14 applied and #15 alone pending", async () =>
    {
        var state = await MssqlSrvMigration15Runner.GetMigrationStateAsync(liveConn);
        Console.WriteLine($"      [evidence] applied=[{string.Join(", ", state.AppliedMigrationIds)}]");
        Console.WriteLine($"      [evidence] pending=[{string.Join(", ", state.PendingMigrationIds)}]");
        Console.WriteLine($"      [evidence] validation={(state.Validation.IsValid ? "VALID" : state.Validation.Reason)}");
        return state.Validation.IsValid;
    });
    return Complete();
}

if (string.Equals(selectedSuite, MssqlSrvDisposableSuite, StringComparison.Ordinal))
{
    // MSSQLSrv disposable wiring (fail-closed; no fallback to any other path): the suite is
    // active only when its dedicated environment variable is present. Pre-app gates run first;
    // the app-context proof below executes no query and opens no connection.
    var mssqlConn = Environment.GetEnvironmentVariable(SqlTestConnectionGate.MssqlServerDisposableTestConnectionSetting);
    var mssqlDbIdSetting = Environment.GetEnvironmentVariable(SqlTestConnectionGate.MssqlServerExpectedDbIdSetting);
    var mssqlGate = SqlTestConnectionGate.EvaluateMssqlServerDisposable(mssqlConn);
    var mssqlDbId = SqlTestConnectionGate.EvaluateMssqlServerExpectedDbId(mssqlDbIdSetting);

    await CheckAsync("MSSQLSrv suite requires its dedicated connection setting (no fallback)", () =>
        Task.FromResult(!string.IsNullOrWhiteSpace(mssqlConn)));
    await CheckAsync("MSSQLSrv suite gate accepts the configured connection string", () =>
        Task.FromResult(mssqlGate.IsAccepted));
    await CheckAsync("MSSQLSrv suite requires a valid pinned Expected DB_ID", () =>
        Task.FromResult(mssqlDbId.IsAccepted));

    var currentIdentity = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
    var pinnedDbId = mssqlDbId.IsAccepted ? int.Parse(mssqlDbId.ConnectionString!) : 0;
    string strictDbName;
    try { strictDbName = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(mssqlConn ?? string.Empty).InitialCatalog ?? string.Empty; }
    catch { strictDbName = string.Empty; }
    var strictExp = new SqlTestConnectionGate.MssqlServerTargetExpectation(
        @"DESKTOP-OJ3U2B4\KemraMigRunner",
        SqlTestConnectionGate.RequiredDataSource,
        strictDbName,
        pinnedDbId);
    await CheckAsync("MSSQLSrv strict MigRunner expectation matches only under that process", () =>
    {
        var strictOk = SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(mssqlConn, strictExp, out _, out _);
        var isMigRunner = string.Equals(currentIdentity, @"DESKTOP-OJ3U2B4\KemraMigRunner", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(strictOk == isMigRunner && (strictOk || !mssqlGate.IsAccepted || !string.Equals(currentIdentity, @"DESKTOP-OJ3U2B4\KemraMigRunner", StringComparison.OrdinalIgnoreCase) || !mssqlDbId.IsAccepted ? strictOk == isMigRunner : true));
    });

    var runWiringProof = mssqlGate.IsAccepted && mssqlDbId.IsAccepted;
    SqlTestConnectionGate.MssqlServerTargetExpectation? wiringExp = null;
    await CheckAsync("MSSQLSrv factory builds verified options under the current process identity (no connection opened)", () =>
    {
        if (!runWiringProof) { return Task.FromResult(false); }
        if (!SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(currentIdentity, mssqlConn, mssqlDbIdSetting, out wiringExp, out _)) { return Task.FromResult(false); }
        var ok = SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(mssqlConn, wiringExp, out var opts, out _);
        if (!ok || opts is null) { return Task.FromResult(false); }
        var core = opts.Extensions.OfType<CoreOptionsExtension>().SingleOrDefault();
        return Task.FromResult(core is not null
            && core.Interceptors.Count() == 1
            && core.Interceptors.First() is SqlTestConnectionGate.MssqlServerTargetVerificationInterceptor);
    });

    var isMigRunnerProcess = string.Equals(currentIdentity, @"DESKTOP-OJ3U2B4\KemraMigRunner", StringComparison.OrdinalIgnoreCase);
    await CheckAsync("MSSQLSrv live wiring requires the MigRunner process identity", () =>
        Task.FromResult(!runWiringProof || isMigRunnerProcess));

    if (runWiringProof && wiringExp is not null && isMigRunnerProcess)
    {
        var acceptedString = mssqlConn!;
        var capturedExpectation = wiringExp;
        await WithAppAsync("Development", async (app, client) =>
        {
            await CheckAsync("MSSQLSrv protected app context resolves with interceptor and accepted components (no query executed)", () =>
            {
                using var scope = app.Services.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var resolved = ctx.GetService<IDbContextOptions>();
                var core = resolved.Extensions.OfType<CoreOptionsExtension>().SingleOrDefault();
                var expected = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(acceptedString);
                var actual = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ctx.Database.GetConnectionString());
                return Task.FromResult(core is not null
                    && core.Interceptors.Count() == 1
                    && core.Interceptors.First() is SqlTestConnectionGate.MssqlServerTargetVerificationInterceptor
                    && string.Equals(actual.DataSource, expected.DataSource, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(actual.InitialCatalog, expected.InitialCatalog, StringComparison.OrdinalIgnoreCase)
                    && actual.IntegratedSecurity == expected.IntegratedSecurity
                    && actual.Encrypt == expected.Encrypt
                    && actual.TrustServerCertificate == expected.TrustServerCertificate);
            });
        },
        configure: null,
        extraArgs: [$"--ConnectionStrings:Kemra={acceptedString}"],
        configureServices: services =>
        {
            services.RemoveAll<DbContextOptions<KemraDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
            services.AddDbContext<KemraDbContext>(options =>
            {
                options.UseSqlServer(acceptedString);
                options.AddInterceptors(new SqlTestConnectionGate.MssqlServerTargetVerificationInterceptor(capturedExpectation));
            });
        });
    }
    return Complete();
}

if (string.Equals(selectedSuite, P1UnitSuite, StringComparison.Ordinal))
{
    // Non-SQL P1-only mode: no database connection.
    await AdminProductEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, P2UnitSuite, StringComparison.Ordinal))
{
    // Non-SQL P2-only mode: no SQL integration suite is invoked; no database connection.
    await AdminProductP2EndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, H01InventorySuite, StringComparison.Ordinal))
{
    // Non-SQL H-01 inventory movement/concurrency checks: pure helpers + source wiring only.
    await InventoryConcurrencyChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, H01InventorySqlSuite, StringComparison.Ordinal))
{
    // H-01-only SQL mode: opening stock, movement/no-op, Reserved, ETag, concurrency and
    // batch atomicity against the gate-approved disposable test database.
    await AdminInventoryH01SqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, DiscountUnitSuite, StringComparison.Ordinal))
{
    // Discount model + validation checks only; no database connection.
    await DiscountModelChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, DiscountUsageSqlSuite, StringComparison.Ordinal))
{
    // H-03 global usage-limit SQL mode: atomic consumption, replay, cancellation
    // restoration and limit edits against the gate-approved disposable test database.
    await DiscountUsageSqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, DiscountUsageGroupASqlSuite, StringComparison.Ordinal))
{
    // H-03 usage group A (4 checkout requests): unlimited, limit exhaustion, historical.
    await DiscountUsageSqlEndpointChecks.RunGroupAAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, DiscountUsageGroupBSqlSuite, StringComparison.Ordinal))
{
    // H-03 usage group B (5 checkout requests): last-use race, idempotency replay/hash.
    await DiscountUsageSqlEndpointChecks.RunGroupBAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, DiscountUsageGroupCSqlSuite, StringComparison.Ordinal))
{
    // H-03 usage group C (5 checkout requests): cancel restore, rename restore,
    // deactivation and limit edits.
    await DiscountUsageSqlEndpointChecks.RunGroupCAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, CheckoutConcurrencyUnitSuite, StringComparison.Ordinal))
{
    // Simulated checkout race checks only; no database connection.
    await CheckoutConcurrencyChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, CheckoutReservationSqlSuite, StringComparison.Ordinal))
{
    // H-03 conditional-reservation SQL mode: last-piece races and multi-line atomicity
    // against the gate-approved disposable test database.
    await CheckoutReservationSqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, StoreSettingsUnitSuite, StringComparison.Ordinal))
{
    // Store settings validation + schema preservation only; no database connection.
    await StoreSettingsModelChecks.RunAsync(CheckAsync);
    await StoreSettingsEndpointChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, P2DeleteSqlSuite, StringComparison.Ordinal))
{
    // Product DELETE SQL-only mode: no other SQL suites, no unrelated P2 SQL tests.
    await AdminProductP2SqlEndpointChecks.RunDeleteSqlAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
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

if (string.Equals(selectedSuite, CategorySqlSuite, StringComparison.Ordinal))
{
    // Category SQL-only mode: run only Category SQL integration checks.
    await AdminCatalogEndpointChecks.RunSqlAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, CollectionSqlSuite, StringComparison.Ordinal))
{
    // Collection SQL-only mode: run only Collection SQL integration checks.
    await AdminCatalogCollectionEndpointChecks.RunSqlAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, Phase14cSqlSuite, StringComparison.Ordinal))
{
    // Phase 1.4C SQL-only mode: only Category GET by ID + Product POST/List SQL checks.
    await AdminCatalogPhase14cSqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, TransportSecuritySuite, StringComparison.Ordinal))
{
    await TransportSecurityChecks.RunAsync(
        CheckAsync,
        (environment, runChecks, configure, extraArgs) => WithAppAsync(environment, runChecks, configure, extraArgs),
        (environment, runChecks, extraArgs) => WithHttpAndHttpsAppAsync(environment, runChecks, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, AdminCatalogHttpContractSuite, StringComparison.Ordinal))
{
    await AdminCatalogHttpContractChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, AdminOwnerSessionSuite, StringComparison.Ordinal))
{
    await AdminOwnerSessionValidatorChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, AdminAuthEndpointsSuite, StringComparison.Ordinal))
{
    await AuthEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
        WithAppAsync(environment, runChecks, configure, null, RegisterInMemoryIdentityStores));
    return Complete();
}

if (string.Equals(selectedSuite, KemraDevMigrationExecutorSuite, StringComparison.Ordinal))
{
    // Pure safety checks only: no connection, no migration, no execution (disabled by design).
    await KemraDevMigrationExecutorChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, AdminReadinessSuite, StringComparison.Ordinal))
{
    await AdminReadinessChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, AdminCatalogIntegritySuite, StringComparison.Ordinal))
{
    await AdminCatalogIntegrityChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, KemraHttpE2ESuite, StringComparison.Ordinal))
{
    await KemraHttpE2EChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, PartyModelSuite, StringComparison.Ordinal))
{
    // Batch 1 party EF model checks only; no database connection.
    await PartyModelChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, PartyEndpointsSuite, StringComparison.Ordinal))
{
    // Batch 1 party validator/wiring checks only; no database connection.
    await PartyEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, Ph02SqlSuite, StringComparison.Ordinal))
{
    // PH02 SQL checks: dedicated gate (EvaluatePh02Sql) + disposable DB only, separately authorized.
    await Ph02SqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, PartySqlSuite, StringComparison.Ordinal))
{
    // Batch 1 party SQL checks: gated disposable database only, separately authorized.
    await PartySqlEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
        WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));
    return Complete();
}

if (string.Equals(selectedSuite, BannerModelSuite, StringComparison.Ordinal))
{
    await BannerModelChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, BannerApiSuite, StringComparison.Ordinal))
{
    await BannerEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, BannerIntegrationSuite, StringComparison.Ordinal))
{
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await BannerIntegrationChecks.RunAsync(CheckAsync, disposable);
    return Complete();
}

if (string.Equals(selectedSuite, CorsDevSuite, StringComparison.Ordinal))
{
    await CorsDevChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, AdminPermissionMatrixSuite, StringComparison.Ordinal))
{
    await AdminPermissionMatrixChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
        WithAppAsync(environment, runChecks, configure, extraArgs));
    return Complete();
}

if (string.Equals(selectedSuite, MediaUploadValidatorSuite, StringComparison.Ordinal))
{
    await MediaUploadValidatorChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, TestSelectorDispatchSuite, StringComparison.Ordinal))
{
    await TestSelectorDispatchChecks.RunAsync(CheckAsync);
    return Complete();
}

if (string.Equals(selectedSuite, SmokeIsolationSuite, StringComparison.Ordinal))
{
    await SmokeIsolationChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
        WithAppAsync(environment, runChecks, configure));
    return Complete();
}

if (string.Equals(selectedSuite, DisposableOwnerCsrfSuite, StringComparison.Ordinal))
{
    // Explicit test-only disposable connection; never a fallback; never printed.
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await DisposableOwnerCsrfChecks.RunAsync(CheckAsync, disposable);
    return Complete();
}

if (string.Equals(selectedSuite, AdminSqlLifecycleSuite, StringComparison.Ordinal))
{
    // Explicit disposable-LocalDB SQL lifecycle suite; never a fallback; never printed.
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await AdminSqlLifecycleChecks.RunAsync(CheckAsync, disposable);
    return Complete();
}

if (string.Equals(selectedSuite, AdminSqlOwnerRaceSuite, StringComparison.Ordinal))
{
    // Finding #1 concurrency proof on the existing SEC2601A temp DB only; identity-guarded inside.
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await AdminSqlOwnerRaceChecks.RunAsync(CheckAsync, disposable);
    return Complete();
}

if (string.Equals(selectedSuite, Phase2FinalSuite, StringComparison.Ordinal))
{
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await Phase2FinalChecks.RunAsync(CheckAsync, disposable);
    return Complete();
}
if (string.Equals(selectedSuite, Phase2MediaSuite, StringComparison.Ordinal))
{
    var disposable = Environment.GetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting);
    await Phase2FinalChecks.RunMediaOnlyAsync(CheckAsync, disposable);
    return Complete();
}
if (string.Equals(selectedSuite, CatalogSqlSuite, StringComparison.Ordinal))
{
    // Explicit read-only SQL selector; never part of default non-SQL execution. Isolated:
    // runs only CatalogEndpointChecks' intended non-SQL prerequisites + explicitly gated SQL.
    await CatalogEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, extraArgs) =>
        WithAppAsync(environment, runChecks, null, extraArgs));
    return Complete();
}

// Default full-suite mode retains the original order: pure model checks run first.
await CatalogModelChecks.RunAsync(CheckAsync);
await CatalogModelChecks.RunHierarchyAsync(CheckAsync);
await InventoryModelChecks.RunAsync(CheckAsync);
await OrderModelChecks.RunAsync(CheckAsync);
await FoundationPrepModelChecks.RunAsync(CheckAsync);
await IdentityModelChecks.RunAsync(CheckAsync);
await BannerModelChecks.RunAsync(CheckAsync);
await StoreSettingsModelChecks.RunAsync(CheckAsync);
await DiscountModelChecks.RunAsync(CheckAsync);
await MediaUploadValidatorChecks.RunAsync(CheckAsync);
await LocalMediaStorageChecks.RunAsync(CheckAsync);
await OwnerProvisioningChecks.RunAsync(CheckAsync);

// Harness-only auth checks add a test scheme and probe endpoint to a test app instance.
await AuthInfrastructureChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure));

// Chained login rate limiting (per-IP + service-wide) without network access.
await LoginRateLimitingChecks.RunAsync(CheckAsync);

// CSRF, CORS-credentials, rate limiting and Owner-only logout are exercised over HTTP.
// Credential checks against the real Identity store stay deferred until a disposable database.
await AuthEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure, null, RegisterInMemoryIdentityStores));

// Regression: the real local API runs on http://localhost:5080, so Development must not
// reject CSRF issuance with 500 just because the cookie policy is strict elsewhere.
await AuthEndpointChecks.RunDevelopmentHttpCsrfCheckAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Persistent shared Data Protection keys, application name, fail-fast and smoke compatibility.
await DataProtectionPersistenceChecks.RunAsync(CheckAsync);

// Test-only isolation: temporary Data Protection keys and Console-only logging for every app.
await SmokeIsolationChecks.RunAsync(CheckAsync, (environment, runChecks, configure) =>
    WithAppAsync(environment, runChecks, configure));

// Baseline response headers + Production allowed-host safeguards.
await SecurityHeadersChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));
await SecurityHeadersChecks.RunProductionAllowedHostsChecksAsync(CheckAsync);

// Focused non-SQL transport security checks (HSTS/forwarded headers behavior).
await TransportSecurityChecks.RunAsync(
    CheckAsync,
    (environment, runChecks, configure, extraArgs) => WithAppAsync(environment, runChecks, configure, extraArgs),
    (environment, runChecks, extraArgs) => WithHttpAndHttpsAppAsync(environment, runChecks, extraArgs));

// Public catalog protection: bounded query fields + per-IP flood limits, no database.
await CatalogProtectionChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));
await CatalogProtectionChecks.RunRateLimitChecksAsync(CheckAsync, (environment, runChecks, configure, extraArgs) =>
    WithAppAsync(environment, runChecks, configure, extraArgs));

// Focused AdminOrderDto ETag serialization + If-Match contract; no database.
await AdminOrderEtagChecks.RunAsync(CheckAsync);

// Checkout concurrency replay: simulated race outcomes + exception wiring; no SQL Server.
await CheckoutConcurrencyChecks.RunAsync(CheckAsync);

// H-01 inventory movement/reserved/concurrency/transaction checks; no database.
await InventoryConcurrencyChecks.RunAsync(CheckAsync);

// Store settings: validation + schema preservation; no database. Owner/CSRF route guards
// are covered by AuthInfrastructureChecks + MapAdminGroup.
await StoreSettingsEndpointChecks.RunAsync(CheckAsync);

// Admin catalog read slice: authorization and DTO/query checks need no database. The
// SQL-backed 200 check needs a dedicated test connection naming the documented test DB.
await AdminCatalogEndpointChecks.RunAsync(CheckAsync, (environment, runChecks, configure, extraArgs, configureServices) =>
    WithAppAsync(environment, runChecks, configure, extraArgs, configureServices));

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

// SQL Server checks are explicit selectors only; default full-suite mode never activates SQL.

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
                    // FallbackPolicy denies anonymous access before routing reveals absence.
                    return response.StatusCode == HttpStatusCode.Unauthorized;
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
                app.MapGet("/__smoke/throw", ThrowSmokeException).AllowAnonymous();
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
