using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[assembly: HostingStartup(typeof(Kemra.Api.Tests.SmokeDataProtectionStartup))]

namespace Kemra.Api.Tests;

/// <summary>
/// Test-only hosting startup. It runs inside WebApplication.CreateBuilder, before
/// KemraApi.CreateApp calls Build. The smoke harness sets the environment variables below
/// immediately before creating each app, so no production or API setting is changed and the
/// permanent user-profile Data Protection key store is never read or written.
/// </summary>
public sealed class SmokeDataProtectionStartup : IHostingStartup
{
    internal const string HostingStartupSetting = "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES";
    internal const string KeyDirectorySetting = "KEMRA_SMOKE_DP_KEY_DIRECTORY";
    internal const string TestAssemblyName = "Kemra.Api.Tests";

    /// <summary>Path selected for the app currently being built; used only by smoke checks.</summary>
    internal static string? CurrentKeyDirectory { get; set; }

    public void Configure(IWebHostBuilder builder)
    {
        // Keep Console logging available for diagnostics, but remove the Windows EventLog
        // provider before the default providers can make smoke depend on Event Log access.
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddConsole();
        });

        var keyDirectory = Environment.GetEnvironmentVariable(KeyDirectorySetting);
        if (string.IsNullOrWhiteSpace(keyDirectory))
        {
            return;
        }

        var directory = Directory.CreateDirectory(keyDirectory);
        builder.ConfigureServices(services =>
        {
            services.AddDataProtection()
                .PersistKeysToFileSystem(directory)
                .SetApplicationName("Kemra.Api.Tests.Smoke");
        });
    }
}
