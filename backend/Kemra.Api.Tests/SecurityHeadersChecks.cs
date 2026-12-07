using Kemra.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>No-database checks for baseline response headers and Production host filtering.</summary>
public static class SecurityHeadersChecks
{
    private const string SafeConnection =
        "Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;";

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await withAppAsync("Development", async (_, client) =>
        {
            await checkAsync("Every response has nosniff, DENY frame protection and no-referrer", async () =>
            {
                using var response = await client.GetAsync("/api/v1/health");
                return HasBaselineSecurityHeaders(response);
            });

            await checkAsync("Errors and unknown routes receive baseline security headers", async () =>
            {
                using var response = await client.GetAsync("/no-such-route");
                return response.StatusCode == System.Net.HttpStatusCode.NotFound
                    && HasBaselineSecurityHeaders(response);
            });

            await checkAsync("Admin responses are Cache-Control no-store", async () =>
            {
                using var response = await client.GetAsync("/api/v1/admin/auth/session");
                return response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    && response.Headers.CacheControl?.NoStore == true;
            });

            await checkAsync("Admin cache protection is case-insensitive; public catalog is not forced no-store", async () =>
            {
                using var admin = await client.GetAsync("/API/v1/ADMIN/auth/session");
                using var publicResponse = await client.GetAsync("/api/v1/health");
                return admin.Headers.CacheControl?.NoStore == true
                    && publicResponse.Headers.CacheControl?.NoStore != true;
            });
        }, null, null);
    }

    public static async Task RunProductionAllowedHostsChecksAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("Production rejects AllowedHosts '*' with a clear startup error", async () =>
            await ProductionRejectsWildcardOrEmpty("*"));

        await checkAsync("Production rejects empty AllowedHosts with a clear startup error", async () =>
            await ProductionRejectsWildcardOrEmpty(string.Empty));

        await checkAsync("Production accepts an explicitly configured host without inventing a domain", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "kemra-allowed-hosts-dp-" + Guid.NewGuid().ToString("N"));
            WebApplication? app = null;
            try
            {
                app = CreateProductionProbe("localhost", directory);
                return true;
            }
            finally
            {
                if (app is not null) await app.DisposeAsync();
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        });

        await checkAsync("Production placeholder keeps AllowedHosts empty and documents no invented domain", () =>
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var productionSettings = File.ReadAllText(Path.Combine(repoRoot, "backend", "Kemra.Api", "appsettings.Production.json"));
            return Task.FromResult(
                productionSettings.Contains("\"AllowedHosts\": \"\"", StringComparison.Ordinal));
        });
    }

    private static async Task<bool> ProductionRejectsWildcardOrEmpty(string allowedHosts)
    {
        try
        {
            var app = CreateProductionProbe(allowedHosts, keysDirectory: null);
            await app.DisposeAsync();
            return false;
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message.Contains("AllowedHosts", StringComparison.Ordinal)
                && exception.Message.Contains("explicit hosts", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool HasBaselineSecurityHeaders(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff)
        && nosniff.Contains("nosniff", StringComparer.OrdinalIgnoreCase)
        && response.Headers.TryGetValues("X-Frame-Options", out var frame)
        && frame.Contains("DENY", StringComparer.OrdinalIgnoreCase)
        && response.Headers.TryGetValues("Referrer-Policy", out var referrer)
        && referrer.Contains("no-referrer", StringComparer.OrdinalIgnoreCase);

    private static WebApplication CreateProductionProbe(string allowedHosts, string? keysDirectory)
    {
        var apiContentRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));
        var args = new List<string>
        {
            "--environment", "Production",
            "--contentRoot", apiContentRoot,
            "--ConnectionStrings:Kemra=" + SafeConnection,
            "--AllowedHosts=" + allowedHosts,
            "--Logging:EventLog:LogLevel:Default=None",
            "--Logging:LogLevel:Default=None",
        };
        if (keysDirectory is not null) args.Add("--DataProtection:KeysDirectory=" + keysDirectory);
        return KemraApi.CreateApp(args.ToArray());
    }
}
