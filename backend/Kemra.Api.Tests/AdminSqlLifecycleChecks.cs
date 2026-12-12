using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api.Tests;

/// <summary>
/// SQL-backed Admin Lifecycle integration checks (Batch A close-out): the REAL app pipeline
/// + REAL EF Core SQL Server Identity store + REAL transactional audit writers, against a
/// genuinely isolated disposable LocalDB database gated by
/// <see cref="SqlTestConnectionGate.EvaluateDisposableLocalDb"/>. Covers lifecycle HTTP
/// behavior, literal auth-cookie replay, all six audit event types, and SQL transaction
/// rollback when the audit write is forced to fail (test-only interceptor). This suite is
/// NOT part of default execution; it runs only when explicitly selected AND the dedicated
/// disposable connection setting is present. No other database is ever contacted: the
/// connection string is used only after the strict gate accepts it, and is never printed.
/// </summary>
public static class AdminSqlLifecycleChecks
{
    private const string CsrfHeader = AuthEndpoints.CsrfHeaderName;
    private const string AuthCookieName = ".AspNetCore.Identity.Application";
    private const string TestPassword = "SqlLifecycle1!";

    /// <summary>Test-only SaveChanges interceptor: when armed, any save touching an added
    /// AuditLog fails, proving the lifecycle transaction rolls back as a unit on SQL Server.</summary>
    private sealed class ControlledAuditFailureInterceptor : SaveChangesInterceptor
    {
        public static volatile bool FailAuditSaves;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailAuditSaves && eventData.Context is not null
                && eventData.Context.ChangeTracker.Entries().Any(e => e.Entity is AuditLog))
            {
                throw new InvalidOperationException("controlled audit failure (test injection)");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string? disposableConnection)
    {
        if (!SqlTestConnectionGate.EvaluateDisposableLocalDb(disposableConnection).IsAccepted)
        {
            await checkAsync("Admin SQL lifecycle setup rejected by strict disposable gate", () => Task.FromResult(false));
            return;
        }

        var unique = Guid.NewGuid().ToString("N")[..8];
        var previousEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var previousConnection = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        var previousDataProtectionPath = Environment.GetEnvironmentVariable("DataProtection__KeyStoragePath");
        var dp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kemra-sql-lifecycle-dp-" + unique)).FullName;
        WebApplication? app = null;
        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", disposableConnection); // gate-validated; never printed
            Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", dp);

            app = KemraApi.CreateApp(
                [$"--urls", "http://127.0.0.1:0", "--DataProtection:ApplicationName=Kemra.Api.Tests.SqlLifecycle"],
                services =>
                {
                    // Same gated SQL connection, plus the test-only audit failure interceptor.
                    services.RemoveAll<DbContextOptions<KemraDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
                    services.AddDbContext<KemraDbContext>(options =>
                    {
                        options.UseSqlServer(disposableConnection);
                        options.AddInterceptors(new ControlledAuditFailureInterceptor());
                    });
                });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            var baseAddress = new Uri(address);
            Console.WriteLine($"      [evidence] disposable database={new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(disposableConnection!).InitialCatalog}");

            string ownerEmail, targetEmail;
            int targetId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();

                // G-01 preflight guard: on the SAME gate-approved connection, verify the exact
                // authorized target identity and total emptiness BEFORE any migration or write.
                // Any mismatch aborts the suite (fail-closed); nothing is cleaned or repaired.
                // Known residual gap: check-then-migrate is not atomic against a concurrent
                // writer on this database (single-operator drill; no other writer is expected).
                bool guardPassed = false;
                try
                {
                    var conn = db.Database.GetDbConnection();
                    await conn.OpenAsync();
                    try
                    {
                        await using var cmd = conn.CreateCommand();
                        // CAST every numeric to INT so SqlDataReader.GetInt32 never meets
                        // SMALLINT storage (the previous drill died here with InvalidCastException).
                        // Expected identity is derived from the gate-validated disposable
                        // connection itself (fresh temp DBs per verification run); the
                        // emptiness requirements below remain the hard guard.
                        var expectedDatabase = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(disposableConnection!).InitialCatalog;
                        cmd.CommandText =
                            "SELECT DB_NAME(), CAST(DB_ID() AS INT), CAST((SELECT COUNT(*) FROM sys.tables) AS INT), CAST((SELECT COUNT(*) FROM sys.views) AS INT), CAST(OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') AS INT);";
                        await using var reader = await cmd.ExecuteReaderAsync();
                        guardPassed = await reader.ReadAsync()
                            && string.Equals(reader.GetString(0), expectedDatabase, StringComparison.OrdinalIgnoreCase)
                            && reader.GetInt32(1) > 0
                            && reader.GetInt32(2) == 0
                            && reader.GetInt32(3) == 0
                            && reader.IsDBNull(4);
                    }
                    finally
                    {
                        await conn.CloseAsync();
                    }
                }
                catch (Exception ex)
                {
                    await checkAsync($"G-01 preflight guard failed ({ex.GetType().Name}); refusing to migrate", () => Task.FromResult(false));
                    return;
                }
                if (!guardPassed)
                {
                    await checkAsync("G-01 preflight guard failed: target identity or emptiness mismatch; refusing to migrate", () => Task.FromResult(false));
                    return;
                }

                await db.Database.MigrateAsync(); // isolated disposable DB only (gate-approved name + G-01 guard passed)

                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (!await roles.RoleExistsAsync(AdminRoles.Owner))
                {
                    if (!(await roles.CreateAsync(new ApplicationRole { Name = AdminRoles.Owner })).Succeeded)
                        throw new InvalidOperationException("owner role create failed (disposable)");
                }
                if (!await roles.RoleExistsAsync("CatalogReader"))
                    await roles.CreateAsync(new ApplicationRole { Name = "CatalogReader" });
                var readerRole = await roles.FindByNameAsync("CatalogReader");
                if (!(await roles.AddClaimAsync(readerRole!, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead))).Succeeded)
                    throw new InvalidOperationException("catalog.read grant failed (disposable)");

                ownerEmail = "sql-owner-" + unique + "@example.test";
                targetEmail = "sql-target-" + unique + "@example.test";
                await ProvisionAsync(users, ownerEmail, AdminRoles.Owner);
                var target = await ProvisionAsync(users, targetEmail, "CatalogReader");
                targetId = target.Id;
            }

            using var owner = NewClient(baseAddress);
            var ownerLogin = await LoginAsync(owner, ownerEmail);
            var ownerCsrf = await FetchCsrfAsync(owner);
            using var create = await SendAsync(owner, HttpMethod.Post, "/api/v1/admin/users",
                new { email = "sql-created-" + unique + "@example.test", password = TestPassword, roleName = "CatalogReader", permissions = new[] { "orders.read" } }, ownerCsrf);
            var createBody = await create.Content.ReadAsStringAsync();

            using var targetClient = NewClient(baseAddress);
            var targetLogin = await LoginAsync(targetClient, targetEmail);
            var rawCookie = CaptureAuthCookie(targetLogin);
            using var sessionBefore = await targetClient.GetAsync(AuthEndpoints.SessionRoute);
            using var catalogBefore = await targetClient.GetAsync("/api/v1/admin/catalog/products");

            var ownerCsrf2 = await FetchCsrfAsync(owner);
            using var disable = await SendAsync(owner, HttpMethod.Post, $"/api/v1/admin/users/{targetId}/disable", null, ownerCsrf2);

            // Literal replay: fresh client WITHOUT cookie container, raw Cookie header only.
            using var replay = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = baseAddress };
            var replayReq = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.SessionRoute);
            replayReq.Headers.Add("Cookie", $"{AuthCookieName}={rawCookie}");
            using var replayResp = await replay.SendAsync(replayReq);
            var replayBody = await replayResp.Content.ReadAsStringAsync();

            using var disabledLoginClient = NewClient(baseAddress);
            var disabledLoginToken = await FetchCsrfAsync(disabledLoginClient);
            using var disabledLogin = await PostLoginRawAsync(disabledLoginClient, targetEmail, disabledLoginToken);

            var ownerCsrf3 = await FetchCsrfAsync(owner);
            using var enable = await SendAsync(owner, HttpMethod.Post, $"/api/v1/admin/users/{targetId}/enable", null, ownerCsrf3);
            var replayReq2 = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.SessionRoute);
            replayReq2.Headers.Add("Cookie", $"{AuthCookieName}={rawCookie}");
            using var replayResp2 = await replay.SendAsync(replayReq2);

            using var freshClient = NewClient(baseAddress);
            var freshLogin = await LoginAsync(freshClient, targetEmail);
            using var sessionAfterFresh = await freshClient.GetAsync(AuthEndpoints.SessionRoute);

            await checkAsync("SQL lifecycle: create+login succeed, protected access works before disable", () =>
                Task.FromResult(create.StatusCode == HttpStatusCode.Created
                    && targetLogin.StatusCode == HttpStatusCode.OK
                    && !string.IsNullOrEmpty(rawCookie)
                    && sessionBefore.StatusCode == HttpStatusCode.OK
                    && catalogBefore.StatusCode == HttpStatusCode.OK));

            await checkAsync("SQL literal replay: original cookie rejected after real disable, no protected content", () =>
                Task.FromResult(disable.StatusCode == HttpStatusCode.OK
                    && replayResp.StatusCode == HttpStatusCode.Unauthorized
                    && !replayBody.Contains("\"authenticated\":true", StringComparison.OrdinalIgnoreCase)));

            await checkAsync("SQL lifecycle: disabled login rejected with no auth cookie issued", () =>
                Task.FromResult(disabledLogin.StatusCode == HttpStatusCode.Unauthorized
                    && !HasAuthCookie(disabledLogin)));

            await checkAsync("SQL literal replay after re-enable: original cookie still rejected, fresh login succeeds", () =>
                Task.FromResult(enable.StatusCode == HttpStatusCode.OK
                    && replayResp2.StatusCode == HttpStatusCode.Unauthorized
                    && freshLogin.StatusCode == HttpStatusCode.OK
                    && sessionAfterFresh.StatusCode == HttpStatusCode.OK));

            // Role + permission lifecycle with audit assertions (same transaction set).
            var ownerCsrf4 = await FetchCsrfAsync(owner);
            using var rolesChange = await SendAsync(owner, HttpMethod.Put, $"/api/v1/admin/users/{targetId}/roles",
                new { roles = new[] { "CatalogReader" } }, ownerCsrf4);
            var ownerCsrf5 = await FetchCsrfAsync(owner);
            using var grant = await SendAsync(owner, HttpMethod.Post, "/api/v1/admin/users/roles/permissions",
                new { roleName = "CatalogReader", permissions = new[] { "orders.read" } }, ownerCsrf5);
            var ownerCsrf6 = await FetchCsrfAsync(owner);
            using var revoke = await SendAsync(owner, HttpMethod.Post, "/api/v1/admin/users/roles/permissions/revoke",
                new { roleName = "CatalogReader", permissions = new[] { "orders.read" } }, ownerCsrf6);

            await checkAsync("SQL audit: all six lifecycle events persisted with actor/target and no secrets", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var rows = await db.AuditLogs.AsNoTracking().ToListAsync();
                string[] expected = ["AdminUserCreated", "AdminUserDisabled", "AdminUserEnabled", "AdminRolesChanged", "RolePermissionsGranted", "RolePermissionsRevoked"];
                var createdUser = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == "sql-created-" + unique + "@example.test");
                var secrets = new[] { TestPassword, createdUser?.PasswordHash, createdUser?.SecurityStamp }
                    .Where(s => !string.IsNullOrEmpty(s)).ToArray();
                return rolesChange.StatusCode == HttpStatusCode.OK
                    && grant.StatusCode == HttpStatusCode.OK
                    && revoke.StatusCode == HttpStatusCode.OK
                    && expected.All(action => rows.Count(r => r.Action == action) == 1)
                    && rows.All(r => r.ActorKind == "Admin" && r.AdminUserId is not null && r.CorrelationId != Guid.Empty)
                    && rows.All(r => secrets.All(s => !(r.BeforeJson ?? string.Empty).Contains(s!, StringComparison.Ordinal)
                        && !(r.AfterJson ?? string.Empty).Contains(s!, StringComparison.Ordinal)));
            });

            // Owner guards over HTTP on SQL.
            var ownerCsrf7 = await FetchCsrfAsync(owner);
            using var selfDisable = await SendAsync(owner, HttpMethod.Post, "/api/v1/admin/users/1/disable", null, ownerCsrf7);
            int ownerId;
            using (var scope = app.Services.CreateScope())
            {
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                ownerId = (await um.FindByEmailAsync(ownerEmail))!.Id;
            }
            var ownerCsrf8 = await FetchCsrfAsync(owner);
            using var selfDemote = await SendAsync(owner, HttpMethod.Put, $"/api/v1/admin/users/{ownerId}/roles",
                new { roles = new[] { "CatalogReader" } }, ownerCsrf8);
            await checkAsync("SQL guards: self-disable and last-Owner demotion rejected", () =>
                Task.FromResult(selfDisable.StatusCode == HttpStatusCode.BadRequest
                    && selfDemote.StatusCode == HttpStatusCode.BadRequest));

            // Rollback proof: force audit persistence to fail -> lifecycle change must NOT stick.
            int disabledAuditCountBefore;
            string? originalSecurityStamp;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                disabledAuditCountBefore = await db.AuditLogs.AsNoTracking()
                    .CountAsync(a => a.Action == "AdminUserDisabled" && a.EntityId == targetId.ToString());
                originalSecurityStamp = await db.Users.AsNoTracking()
                    .Where(u => u.Id == targetId).Select(u => u.SecurityStamp).FirstAsync();
            }
            ControlledAuditFailureInterceptor.FailAuditSaves = true;
            HttpStatusCode rollbackAttemptStatus;
            string rollbackAttemptBody;
            try
            {
                var ownerCsrf9 = await FetchCsrfAsync(owner);
                using var failedDisable = await SendAsync(owner, HttpMethod.Post, $"/api/v1/admin/users/{targetId}/disable", null, ownerCsrf9);
                rollbackAttemptStatus = failedDisable.StatusCode;
                rollbackAttemptBody = await failedDisable.Content.ReadAsStringAsync();
            }
            finally
            {
                ControlledAuditFailureInterceptor.FailAuditSaves = false;
            }
            await checkAsync("SQL rollback: forced audit failure rolls back disable and writes no audit row", async () =>
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var target = await db.Users.AsNoTracking().FirstAsync(u => u.Id == targetId);
                var after = await db.AuditLogs.AsNoTracking()
                    .CountAsync(a => a.Action == "AdminUserDisabled" && a.EntityId == targetId.ToString());
                return rollbackAttemptStatus == HttpStatusCode.InternalServerError
                    && !rollbackAttemptBody.Contains("controlled audit failure", StringComparison.OrdinalIgnoreCase)
                    && !rollbackAttemptBody.Contains(nameof(InvalidOperationException), StringComparison.Ordinal)
                    && target.IsEnabled
                    && target.SecurityStamp == originalSecurityStamp
                    && after == disabledAuditCountBefore;
            });

            // Finding #1: concurrent cross-disable of the only two enabled Owners must
            // serialize — at most one succeeds and at least one enabled Owner survives.
            // A serialization/deadlock rejection counts as a safe refusal, never success.
            int secondOwnerId;
            using (var scope = app.Services.CreateScope())
            {
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var secondOwner = await ProvisionAsync(um, "sql-owner2-" + unique + "@example.test", AdminRoles.Owner);
                secondOwnerId = secondOwner.Id;
            }

            using var raceBarrier = new Barrier(2);
            async Task<(bool Success, Exception? Error)> RaceDisableAsync(int actorId2, int target)
            {
                using var raceScope = app.Services.CreateScope();
                var um = raceScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var rm = raceScope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var raceDb = raceScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = await um.FindByIdAsync(actorId2.ToString());
                var svc = new AdminAccountLifecycleService(um, rm, raceDb);
                raceBarrier.SignalAndWait();
                try
                {
                    var result = await svc.DisableAsync(actor!, target);
                    return (result.Success, null);
                }
                catch (Exception ex)
                {
                    return (false, ex);
                }
            }

            var raceResults = await Task.WhenAll(
                RaceDisableAsync(ownerId, secondOwnerId),
                RaceDisableAsync(secondOwnerId, ownerId));
            int enabledOwnersAfter;
            using (var scope = app.Services.CreateScope())
            {
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var owners = await um.GetUsersInRoleAsync(AdminRoles.Owner);
                enabledOwnersAfter = owners.Count(u => u.IsEnabled);
            }

            await checkAsync("SQL concurrency Finding #1: cross-disable race of last two Owners leaves at least one enabled Owner and at most one success", () =>
                Task.FromResult(enabledOwnersAfter >= 1 && raceResults.Count(r => r.Success) <= 1));
        }
        finally
        {
            if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", previousEnvironment);
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", previousConnection);
            Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", previousDataProtectionPath);
            try { Directory.Delete(dp, true); } catch { }
        }
    }

    private static async Task<ApplicationUser> ProvisionAsync(UserManager<ApplicationUser> users, string email, string role)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        if (!(await users.CreateAsync(user, TestPassword)).Succeeded)
            throw new InvalidOperationException("disposable SQL user create failed");
        if (!(await users.AddToRoleAsync(user, role)).Succeeded)
            throw new InvalidOperationException("disposable SQL role assign failed");
        return user;
    }

    private static HttpClient NewClient(Uri baseAddress) =>
        new(new HttpClientHandler { UseCookies = true, AllowAutoRedirect = false })
        { BaseAddress = baseAddress };

    private static async Task<string> FetchCsrfAsync(HttpClient client)
    {
        var resp = await client.GetAsync(AuthEndpoints.CsrfRoute);
        var payload = await resp.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload!.Token;
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email)
    {
        var token = await FetchCsrfAsync(client);
        return await PostLoginRawAsync(client, email, token);
    }

    private static async Task<HttpResponseMessage> PostLoginRawAsync(HttpClient client, string email, string csrfToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LoginRoute)
        {
            Content = JsonContent.Create(new { email, password = TestPassword })
        };
        req.Headers.Add(CsrfHeader, csrfToken);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string csrfToken)
    {
        using var req = new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body)
        };
        req.Headers.Add(CsrfHeader, csrfToken);
        return await client.SendAsync(req);
    }

    private static string CaptureAuthCookie(HttpResponseMessage loginResponse)
    {
        if (!loginResponse.Headers.TryGetValues("Set-Cookie", out var values)) { return string.Empty; }
        foreach (var value in values)
        {
            if (value.StartsWith(AuthCookieName + "=", StringComparison.OrdinalIgnoreCase))
            {
                var pair = value.Split(';')[0];
                var eq = pair.IndexOf('=');
                return eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            }
        }
        return string.Empty;
    }

    private static bool HasAuthCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
        && values.Any(v => v.Contains(AuthCookieName, StringComparison.OrdinalIgnoreCase));
}
