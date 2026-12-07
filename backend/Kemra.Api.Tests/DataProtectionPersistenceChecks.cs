using Kemra.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>No-secret, no-network checks for persistent, shared Data Protection keys.</summary>
public static class DataProtectionPersistenceChecks
{
    private const string SafeConnection =
        "Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("Data Protection uses the shared Kemra application name", async () =>
            await ApplicationNameFor(environment: "Development") == "Kemra");

        await checkAsync("Development and Testing do not require a keys directory", async () =>
            await CanCreate(environment: "Development") && await CanCreate(environment: "Testing"));

        await checkAsync("non-Development/Testing fails fast when key persistence is missing", async () =>
        {
            var production = TryCreate(environment: "Production", keysDirectory: "", out var productionError);
            if (production is not null) await production.DisposeAsync();
            var staging = TryCreate(environment: "Staging", keysDirectory: "", out var stagingError);
            if (staging is not null) await staging.DisposeAsync();
            return
                production is null
                && productionError?.Contains("Data Protection keys directory", StringComparison.OrdinalIgnoreCase) == true
                && productionError.Contains("DataProtection:KeysDirectory", StringComparison.Ordinal)
                && staging is null
                && stagingError?.Contains("Data Protection keys directory", StringComparison.OrdinalIgnoreCase) == true;
        });

        await checkAsync("DataProtection:KeysDirectory selects persistent file keys in Production", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "kemra-dp-check-" + Guid.NewGuid().ToString("N"));
            WebApplication? app = null;
            try
            {
                app = CreateApp("Production", directory);
                var repository = app.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;
                return
                    repository?.GetType().Name == "FileSystemXmlRepository"
                    && ApplicationName(app) == "Kemra";
            }
            finally
            {
                if (app is not null) await app.DisposeAsync();
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        await checkAsync("SmokeDataProtectionStartup + KEMRA_SMOKE_DP_KEY_DIRECTORY remains compatible", () =>
            Task.FromResult(
                SmokeDataProtectionStartup.HostingStartupSetting == "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"
                && SmokeDataProtectionStartup.KeyDirectorySetting == "KEMRA_SMOKE_DP_KEY_DIRECTORY"
                && SmokeDataProtectionStartup.TestAssemblyName == "Kemra.Api.Tests"));
    }

    private static async Task<string?> ApplicationNameFor(string environment)
    {
        WebApplication? app = null;
        try
        {
            app = CreateApp(environment, keysDirectory: null);
            return ApplicationName(app);
        }
        finally
        {
            if (app is not null) await app.DisposeAsync();
        }
    }

    private static string? ApplicationName(WebApplication app) =>
        app.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator;

    private static async Task<bool> CanCreate(string environment)
    {
        var app = TryCreate(environment, keysDirectory: "", out _);
        if (app is null) return false;
        await app.DisposeAsync();
        return true;
    }

    private static WebApplication? TryCreate(string environment, string keysDirectory, out string? error)
    {
        try
        {
            error = null;
            return CreateApp(environment, keysDirectory);
        }
        catch (InvalidOperationException exception)
        {
            error = exception.Message;
            return null;
        }
    }

    private static WebApplication CreateApp(string environment, string? keysDirectory)
    {
        var apiContentRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));
        var args = new List<string>
        {
            "--environment", environment,
            "--contentRoot", apiContentRoot,
            "--ConnectionStrings:Kemra=" + SafeConnection,
            "--Logging:EventLog:LogLevel:Default=None",
            "--Logging:LogLevel:Default=None",
        };
        if (keysDirectory is not null)
        {
            args.Add("--DataProtection:KeysDirectory=" + keysDirectory);
            args.Add("--DataProtection:KeyStoragePath=" + keysDirectory);
        }
        if (environment == "Production") args.Add("--AllowedHosts=localhost");

        var previousHostingStartup = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting);
        var previousSmokeKeyDirectory = Environment.GetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting);
        try
        {
            Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting, null);
            Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, null);
            return KemraApi.CreateApp(args.ToArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.HostingStartupSetting, previousHostingStartup);
            Environment.SetEnvironmentVariable(SmokeDataProtectionStartup.KeyDirectorySetting, previousSmokeKeyDirectory);
        }
    }
}
