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
        await withAppAsync("Development", async (app, client) =>
        {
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
