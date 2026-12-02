using System.Net;
using System.Reflection;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Pure harness checks proving that a smoke app uses temporary Data Protection keys and a
/// Console-only logging pipeline. No SQL connection, database or permanent key store is used.
/// </summary>
public static class SmokeIsolationChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, Task> withAppAsync)
    {
        var previousConnectionStrings = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        var previousDedicatedSql = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        try
        {
            // Unsafe inherited test values must not reach a non-SQL app or SQL gate.
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", "not-a-real-inherited-connection");
            Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, "not-a-real-inherited-sql-setting");
            await WithUnsafeInheritedEnvironmentAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", previousConnectionStrings);
            Environment.SetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting, previousDedicatedSql);
        }

        async Task WithUnsafeInheritedEnvironmentAsync()
        {
        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("non-SQL harness clears inherited database connections and dedicated SQL opt-in", () =>
                Task.FromResult(
                    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__Kemra"))
                    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting))
                    && !string.Equals(app.Configuration["ConnectionStrings:Kemra"], "not-a-real-inherited-connection", StringComparison.Ordinal)));

            await checkAsync("smoke Data Protection uses a temporary file repository", () =>
            {
                var repository = app.Services.GetRequiredService<IOptions<KeyManagementOptions>>()
                    .Value.XmlRepository;
                if (repository is null
                    || !string.Equals(repository.GetType().Name, "FileSystemXmlRepository", StringComparison.Ordinal))
                {
                    return Task.FromResult(false);
                }

                var expected = SmokeDataProtectionStartup.CurrentKeyDirectory;
                if (string.IsNullOrWhiteSpace(expected))
                {
                    return Task.FromResult(false);
                }

                var directoryField = repository.GetType()
                    .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .FirstOrDefault(field => field.FieldType == typeof(DirectoryInfo));
                var directory = directoryField?.GetValue(repository) as DirectoryInfo;

                return Task.FromResult(
                    directory is not null
                    && string.Equals(
                        directory.FullName,
                        Path.GetFullPath(expected),
                        StringComparison.OrdinalIgnoreCase));
            });

            await checkAsync("smoke logging keeps Console and drops the EventLog provider", () =>
            {
                var providerNames = app.Services.GetServices<ILoggerProvider>()
                    .Select(provider => provider.GetType().Name)
                    .ToArray();
                return Task.FromResult(
                    providerNames.Any(name => name.Contains("Console", StringComparison.OrdinalIgnoreCase))
                    && !providerNames.Any(name => name.Contains("EventLog", StringComparison.OrdinalIgnoreCase)));
            });

            var response = await client.GetAsync(AuthEndpoints.CsrfRoute);
            await checkAsync("CSRF succeeds with isolated Data Protection keys", () =>
                Task.FromResult(response.StatusCode == HttpStatusCode.OK));

            await checkAsync("isolated Data Protection directory receives a generated key", () =>
            {
                var directory = SmokeDataProtectionStartup.CurrentKeyDirectory;
                return Task.FromResult(
                    !string.IsNullOrWhiteSpace(directory)
                    && Directory.EnumerateFiles(directory, "*.xml", SearchOption.TopDirectoryOnly).Any());
            });
        }, null);
        }
    }
}
