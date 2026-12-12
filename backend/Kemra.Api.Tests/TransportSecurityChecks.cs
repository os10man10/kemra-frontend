using System.Net;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Focused non-SQL checks for HTTPS-first transport policy. These verify middleware/options
/// wiring in the test harness; real TLS termination/cert provisioning remain deployment concerns.
/// </summary>
public static class TransportSecurityChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync,
        Func<string, Func<HttpClient, HttpClient, Task>, string[]?, Task>? withHttpAndHttpsAppAsync = null)
    {
        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("Development does not emit HSTS header", async () =>
            {
                using var response = await client.GetAsync(HealthEndpoints.Route);
                return response.StatusCode == HttpStatusCode.OK
                    && !response.Headers.Contains("Strict-Transport-Security");
            });

            await checkAsync("Forwarded headers options process X-Forwarded-For and X-Forwarded-Proto with limit 1", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
                return Task.FromResult(
                    options.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedFor)
                    && options.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedProto)
                    && options.ForwardLimit == 1);
            });

            await checkAsync("Forwarded headers keep loopback defaults when no trusted proxy is configured", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
                return Task.FromResult(
                    options.KnownProxies.Any(p => IPAddress.IsLoopback(p))
                    || options.KnownIPNetworks.Any());
            });

            await checkAsync("Discount validation is rate limited (429 once the catalog window is exhausted)", async () =>
            {
                var sawTooMany = false;
                for (var attempt = 0; attempt < 140 && !sawTooMany; attempt++)
                {
                    using var response = await client.GetAsync("/api/v1/discounts/validate?code=TESTCODE&subtotal=10");
                    sawTooMany = response.StatusCode == HttpStatusCode.TooManyRequests;
                }
                return sawTooMany;
            });
        }, null, null);

        await withAppAsync("Production", async (app, client) =>
        {
            await checkAsync("Production emits HSTS for HTTPS forwarded by a trusted proxy", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, HealthEndpoints.Route);
                request.Headers.Host = "example.test";
                request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
                using var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.OK
                    && response.Headers.TryGetValues("Strict-Transport-Security", out var values)
                    && values.Any(v => v.Contains("max-age=", StringComparison.OrdinalIgnoreCase));
            });

            await checkAsync("Production HSTS enables includeSubDomains with one-year max-age and no preload", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<HstsOptions>>().Value;
                return Task.FromResult(!options.Preload && options.IncludeSubDomains && options.MaxAge == TimeSpan.FromDays(365));
            });

            await checkAsync("Production HTTPS redirection options are present", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<HttpsRedirectionOptions>>().Value;
                return Task.FromResult(options is not null);
            });
        }, null, null);

        await withAppAsync("Production", async (app, _) =>
        {
            await checkAsync("ForwardedHeaders explicit trusted config replaces defaults", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
                var hasConfiguredNetwork = options.KnownIPNetworks.Any(n => n.ToString().Contains("10.0.0.0", StringComparison.Ordinal));
                var hasLoopback = options.KnownProxies.Any(IPAddress.IsLoopback) || options.KnownIPNetworks.Any(n => n.ToString().Contains("127.0.0.1", StringComparison.Ordinal));
                return Task.FromResult(hasConfiguredNetwork && !hasLoopback && options.ForwardLimit == 1);
            });
        }, null, new[]
        {
            "--ForwardedHeaders:KnownNetworks:0=10.0.0.0/8",
            "--ForwardedHeaders:KnownProxies:0=10.1.2.3"
        });

        await checkAsync("Invalid configured proxy/network entries are not trusted", async () =>
        {
            try
            {
                await withAppAsync("Production", (_, _) => Task.CompletedTask, null, new[]
                {
                    "--ForwardedHeaders:KnownNetworks:0=not-a-network",
                    "--ForwardedHeaders:KnownProxies:0=999.999.999.999"
                });
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        });

        if (withHttpAndHttpsAppAsync is not null)
        {
            await withHttpAndHttpsAppAsync("Production", async (httpClient, httpsClient) =>
            {
                await checkAsync("Production redirects HTTP to HTTPS preserving path and query", async () =>
                {
                    using var response = await httpClient.GetAsync("/api/v1/health?probe=1&x=2");
                    var location = response.Headers.Location;
                    return (response.StatusCode == HttpStatusCode.TemporaryRedirect
                            || response.StatusCode == HttpStatusCode.PermanentRedirect)
                        && location is not null
                        && string.Equals(location.Scheme, "https", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(location.AbsolutePath, "/api/v1/health", StringComparison.Ordinal)
                        && location.Query == "?probe=1&x=2";
                });

                await checkAsync("Production HTTPS requests are not redirected again", async () =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health?probe=1");
                    request.Headers.Host = "example.test";
                    using var response = await httpsClient.SendAsync(request);
                    return response.StatusCode == HttpStatusCode.OK
                        && response.Headers.Location is null;
                });
            }, null);

            // Gap 2: untrusted spoofing. When trusted networks exclude loopback, a spoofed X-Forwarded-Proto from loopback must be ignored.
            await withHttpAndHttpsAppAsync("Production", async (httpClient, _) =>
            {
                await checkAsync("Untrusted client spoofed X-Forwarded-Proto is ignored (still redirects HTTP to HTTPS)", async () =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
                    request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
                    using var response = await httpClient.SendAsync(request);
                    var location = response.Headers.Location;
                    return (response.StatusCode == HttpStatusCode.TemporaryRedirect
                            || response.StatusCode == HttpStatusCode.PermanentRedirect)
                        && location is not null
                        && string.Equals(location.Scheme, "https", StringComparison.OrdinalIgnoreCase);
                });
            }, new[] { "--ForwardedHeaders:KnownNetworks:0=10.0.0.0/8" });

            await withHttpAndHttpsAppAsync("Development", async (httpClient, httpsClient) =>
            {
                await checkAsync("Development HTTP behavior remains unchanged (no HTTPS redirect)", async () =>
                {
                    using var response = await httpClient.GetAsync("/api/v1/health?probe=1");
                    return response.StatusCode == HttpStatusCode.OK
                        && response.Headers.Location is null;
                });

                await checkAsync("Development HTTPS behavior remains unchanged (no HSTS)", async () =>
                {
                    using var response = await httpsClient.GetAsync(HealthEndpoints.Route);
                    return response.StatusCode == HttpStatusCode.OK
                        && !response.Headers.Contains("Strict-Transport-Security");
                });
            }, null);
        }
    }
}
