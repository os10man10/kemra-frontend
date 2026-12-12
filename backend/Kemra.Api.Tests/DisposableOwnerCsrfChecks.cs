using System.Net;
using System.Net.Http.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Test-only Owner/CSRF verification against a genuinely isolated disposable SQL Server LocalDB
/// instance. REAL Kemra app pipeline + REAL ASP.NET Core Identity (UserManager/SignInManager) +
/// REAL security-stamp + Owner-role revalidation + REAL antiforgery + REAL EF SQL store. No
/// production security changed; no fake auth; no mocked DB; nothing provisioned in any existing
/// database. Gated by <see cref="SqlTestConnectionGate.EvaluateDisposableLocalDb"/>.
/// </summary>
public static class DisposableOwnerCsrfChecks
{
    private const string CsrfHeader = AuthEndpoints.CsrfHeaderName;
    private const string SignInRoute = "/__p1test/sign-in"; // test-only; not a production endpoint

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string disposableConnection)
    {
        if (!SqlTestConnectionGate.EvaluateDisposableLocalDb(disposableConnection).IsAccepted)
        {
            await checkAsync("Disposable Owner/CSRF setup rejected by strict gate", () => Task.FromResult(false));
            return;
        }

        var unique = Guid.NewGuid().ToString("N")[..8];
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", disposableConnection); // validated; never printed
        Environment.SetEnvironmentVariable(SqlTestConnectionGate.DisposableTestConnectionSetting, disposableConnection);
        var dp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kemra-p1-dp-" + unique)).FullName;
        Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", dp);

        var app = KemraApi.CreateApp(Array.Empty<string>());
        // Test-only sign-in using REAL production SignInManager against the REAL disposable DB user.
        app.MapPost(SignInRoute, async (string email, SignInManager<ApplicationUser> sm, UserManager<ApplicationUser> um) =>
        {
            var user = await um.FindByEmailAsync(email);
            if (user is null) return Results.NotFound();
            await sm.SignInAsync(user, isPersistent: false);
            return Results.Ok();
        }).AllowAnonymous();

        await app.StartAsync();
        var baseAddress = new Uri(app.Urls.FirstOrDefault() ?? "http://127.0.0.1");
        try
        {
            string ownerEmail, viewerEmail;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                await db.Database.MigrateAsync(); // disposable DB only

                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (!await roles.RoleExistsAsync(AdminRoles.Owner))
                {
                    if (!(await roles.CreateAsync(new ApplicationRole { Name = AdminRoles.Owner })).Succeeded)
                        throw new InvalidOperationException("owner role create failed (disposable)");
                }
                if (!await roles.RoleExistsAsync("Viewer"))
                    await roles.CreateAsync(new ApplicationRole { Name = "Viewer" });

                ownerEmail = await ProvisionAsync(users, "p1-owner-" + unique + "@example.test", AdminRoles.Owner);
                viewerEmail = await ProvisionAsync(users, "p1-viewer-" + unique + "@example.test", "Viewer");
            }

            var owner = await SignedInClientAsync(baseAddress, ownerEmail);
            var viewer = await SignedInClientAsync(baseAddress, viewerEmail);

            await checkAsync("Owner session probe returns 200 with no personal data", async () =>
            {
                var resp = await owner.GetAsync(AuthEndpoints.SessionRoute);
                var body = await resp.Content.ReadAsStringAsync();
                return resp.StatusCode == HttpStatusCode.OK
                    && body.Contains("\"authenticated\":true", StringComparison.OrdinalIgnoreCase)
                    && !body.Contains("@", StringComparison.Ordinal)
                    && !body.Contains("owner", StringComparison.OrdinalIgnoreCase);
            });

            await checkAsync("CSRF fetched after login works for the Owner-only logout", async () =>
            {
                var csrf = await FetchCsrfAsync(owner);
                using var req = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                req.Headers.Add(CsrfHeader, csrf);
                var resp = await owner.SendAsync(req);
                return resp.StatusCode == HttpStatusCode.OK;
            });

            await checkAsync("Logout without CSRF is rejected for an authenticated Owner", async () =>
            {
                var fresh = await SignedInClientAsync(baseAddress, ownerEmail);
                var resp = await fresh.PostAsync(AuthEndpoints.LogoutRoute, null); // no CSRF
                return resp.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("Logout with CSRF rejects a session that is no longer Owner", async () =>
            {
                var csrf = await FetchCsrfAsync(viewer);
                using var req = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                req.Headers.Add(CsrfHeader, csrf);
                var resp = await viewer.SendAsync(req);
                return resp.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("Session probe rejects a session that is no longer Owner", async () =>
            {
                var resp = await viewer.GetAsync(AuthEndpoints.SessionRoute);
                return resp.StatusCode == HttpStatusCode.Unauthorized;
            });

            owner.Dispose();
            viewer.Dispose();
        }
        finally
        {
            await app.StopAsync();
            try { Directory.Delete(dp, true); } catch { /* temp */ }
        }
    }

    private static async Task<string> ProvisionAsync(UserManager<ApplicationUser> users, string email, string role)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        if (!(await users.CreateAsync(user, "P1!Disposable#" + Guid.NewGuid().ToString("N")[..12])).Succeeded)
            throw new InvalidOperationException("disposable user create failed");
        if (!(await users.AddToRoleAsync(user, role)).Succeeded)
            throw new InvalidOperationException("disposable role assign failed");
        return email;
    }

    private static async Task<HttpClient> SignedInClientAsync(Uri baseAddress, string email)
    {
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        var client = new HttpClient(handler) { BaseAddress = baseAddress };
        var resp = await client.PostAsync(SignInRoute + "?email=" + Uri.EscapeDataString(email), null);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("disposable sign-in failed");
        return client;
    }

    private static async Task<string> FetchCsrfAsync(HttpClient client)
    {
        var resp = await client.GetAsync(AuthEndpoints.CsrfRoute);
        var payload = await resp.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload!.Token;
    }
}
