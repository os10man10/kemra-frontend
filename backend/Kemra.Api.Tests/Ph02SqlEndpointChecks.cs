using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api.Tests;

/// <summary>
/// Real SQL Server coverage for PH02 identity behavior on a disposable
/// database gated exclusively by <see cref="SqlTestConnectionGate.EvaluatePh02Sql"/>:
/// Owner password reset (+stamp/session invalidation, policy enforcement),
/// transactional rollback when audit persistence fails (test-only interceptor,
/// no production hooks), login/logout audit events with fail-closed success
/// semantics, and reset/login concurrency consistency. Uses real cookie auth
/// (no test-scheme override) and synthetic identities only; every fixture is
/// test-owned and removed by exact id. Nothing runs without
/// KEMRA_ADMIN_CATALOG_TEST_CONNECTION naming the authorized disposable DB.
/// NOT executed by default; requires separate execution authorization.
///
/// Harness shape (F-02/F-03 remediation): each logical group runs in its own
/// fresh app instance so the production in-memory login rate limiter
/// (5/min/IP) resets naturally with app lifetime — at most five HTTP logins
/// per app instance, no IP spoofing, no production bypass. Fixtures are
/// seeded once (first app) and cleaned exactly once by an outermost finally
/// after every dependent group, including failure paths. Concurrency overlap
/// is established by hot dispatch from independent clients; server-side
/// simultaneity is probable but not instrumented (assertions prove final
/// consistent state, not measured overlap).
/// </summary>
public static class Ph02SqlEndpointChecks
{
    private sealed class ThrowOnAuditInterceptor : SaveChangesInterceptor
    {
        public static bool Enabled;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context.ChangeTracker.Entries().Any(e => e.Entity is AuditLog && e.State == EntityState.Added))
            {
                throw new InvalidOperationException("test-injected audit persistence failure");
            }
            return ValueTask.FromResult(result);
        }
    }

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Action<IServiceCollection>?, Task> withAppAsync)
    {
        var connection = Environment.GetEnvironmentVariable(SqlTestConnectionGate.TestConnectionSetting);
        var gate = SqlTestConnectionGate.EvaluatePh02Sql(connection, SqlTestConnectionGate.Ph02SqlSuiteName);
        if (!gate.IsAccepted)
        {
            Console.WriteLine($"SKIP  PH02 SQL Server checks: {gate.Reason}.");
            return;
        }

        var appArgs = new[] { $"--ConnectionStrings:Kemra={gate.ConnectionString}" };
        var marker = Guid.NewGuid().ToString("N")[..8];
        var userIds = new List<int>();
        var roleIds = new List<int>();
        var cleanedUp = false;
        var mainAppCompleted = false;

        int ownerId = 0, employeeId = 0, employee2Id = 0, lockId = 0, employee3Id = 0;
        string ownerEmail = $"ph02-owner-{marker}@example.test";
        string employeeEmail = $"ph02-employee-{marker}@example.test";
        string employee2Email = $"ph02-employee2-{marker}@example.test";
        string employee3Email = $"ph02-employee3-{marker}@example.test";
        string lockEmail = $"ph02-lock-{marker}@example.test";
        const string OwnerPassword = "OwnerPassword!234";
        const string EmployeePassword = "EmployeePassword!1";
        const string Employee2Password = "SecondPassword!234";
        const string Employee3Password = "ThirdPassword!234";
        const string LockPassword = "LockMePassword!234";
        string stampBeforeReset = string.Empty;

        async Task CleanupAsync(IServiceProvider services)
        {
            if (cleanedUp || userIds.Count == 0 && roleIds.Count == 0) { cleanedUp = true; return; }
            cleanedUp = true;
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
            var audits = await db.AuditLogs.Where(a => userIds.Contains(a.AdminUserId ?? 0)).ToListAsync();
            db.AuditLogs.RemoveRange(audits);
            var joins = await db.UserRoles.Where(r => userIds.Contains(r.UserId)).ToListAsync();
            db.UserRoles.RemoveRange(joins);
            var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToListAsync();
            db.Users.RemoveRange(users);
            var roleClaims = await db.RoleClaims.Where(c => roleIds.Contains(c.RoleId)).ToListAsync();
            db.RoleClaims.RemoveRange(roleClaims);
            var roles = await db.Roles.Where(r => roleIds.Contains(r.Id)).ToListAsync();
            db.Roles.RemoveRange(roles);
            await db.SaveChangesAsync();
        }

        try
        {
            // ---- App 1: hard identity gate (pre-seed abort) + seed + session payload ----
            await withAppAsync("Development", async (app, client) =>
            {
                // F-01: hard identity gate — evaluated before ANY seeding/mutation;
                // a mismatch aborts the suite loudly (never converted to a skip).
                var identityOk = false;
                await using (var identityScope = app.Services.CreateAsyncScope())
                {
                    var identityDb = identityScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var conn = identityDb.Database.GetDbConnection();
                    if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT @@SERVERNAME, DB_NAME(), DB_ID();";
                    await using var reader = await cmd.ExecuteReaderAsync();
                    identityOk = await reader.ReadAsync()
                        && string.Equals(reader.GetString(0), SqlTestConnectionGate.RequiredDataSource, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(reader.GetString(1), SqlTestConnectionGate.Ph02VerificationDatabase, StringComparison.OrdinalIgnoreCase)
                        && Convert.ToInt32(reader.GetValue(2)) > 0;
                }
                await checkAsync("PH02 SQL identity: server/database/DB_ID are the authorized disposable target", () =>
                    Task.FromResult(identityOk));
                if (!identityOk)
                {
                    throw new InvalidOperationException(
                        "PH02 disposable database identity mismatch — aborting before any seeding or mutation.");
                }

                await checkAsync("PH02 SQL seed: synthetic owner/employee identities created", async () =>
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var hasher = new PasswordHasher<ApplicationUser>();
                    var ownerRole = new ApplicationRole { Name = "Owner", NormalizedName = "OWNER" };
                    var employeeRole = new ApplicationRole { Name = "Employee", NormalizedName = "EMPLOYEE" };
                    db.Roles.AddRange(ownerRole, employeeRole);
                    await db.SaveChangesAsync();
                    roleIds.AddRange([ownerRole.Id, employeeRole.Id]);
                    db.RoleClaims.Add(new IdentityRoleClaim<int>
                    {
                        RoleId = employeeRole.Id,
                        ClaimType = AdminPermissions.ClaimType,
                        ClaimValue = AdminPermissions.CustomersRead,
                    });

                    ApplicationUser MakeUser(string email) => new()
                    {
                        UserName = email,
                        NormalizedUserName = email.ToUpperInvariant(),
                        Email = email,
                        NormalizedEmail = email.ToUpperInvariant(),
                        EmailConfirmed = true,
                        IsEnabled = true,
                        // Mirror UserManager.CreateAsync defaults (AllowedForNewUsers):
                        // without this, AccessFailedAsync is a no-op and lockout never engages.
                        LockoutEnabled = true,
                        SecurityStamp = Guid.NewGuid().ToString(),
                        ConcurrencyStamp = Guid.NewGuid().ToString(),
                    };

                    var owner = MakeUser(ownerEmail);
                    owner.PasswordHash = hasher.HashPassword(owner, OwnerPassword);
                    var employee = MakeUser(employeeEmail);
                    employee.PasswordHash = hasher.HashPassword(employee, EmployeePassword);
                    var employee2 = MakeUser(employee2Email);
                    employee2.PasswordHash = hasher.HashPassword(employee2, Employee2Password);
                    var lockUser = MakeUser(lockEmail);
                    lockUser.PasswordHash = hasher.HashPassword(lockUser, LockPassword);
                    var employee3 = MakeUser(employee3Email);
                    employee3.PasswordHash = hasher.HashPassword(employee3, Employee3Password);
                    db.Users.AddRange(owner, employee, employee2, lockUser, employee3);
                    await db.SaveChangesAsync();
                    ownerId = owner.Id; employeeId = employee.Id; employee2Id = employee2.Id; lockId = lockUser.Id; employee3Id = employee3.Id;
                    userIds.AddRange([owner.Id, employee.Id, employee2.Id, lockUser.Id, employee3.Id]);
                    db.UserRoles.Add(new IdentityUserRole<int> { UserId = owner.Id, RoleId = ownerRole.Id });
                    db.UserRoles.Add(new IdentityUserRole<int> { UserId = employee.Id, RoleId = employeeRole.Id });
                    db.UserRoles.Add(new IdentityUserRole<int> { UserId = employee2.Id, RoleId = employeeRole.Id });
                    db.UserRoles.Add(new IdentityUserRole<int> { UserId = lockId, RoleId = employeeRole.Id });
                    db.UserRoles.Add(new IdentityUserRole<int> { UserId = employee3.Id, RoleId = employeeRole.Id });
                    await db.SaveChangesAsync();
                    return ownerId > 0 && employeeId > 0;
                });

                await checkAsync("PH02 SQL session: Owner login returns full catalog; employee login returns granted permissions only", async () =>
                {
                    using var ownerClient = CreateCookieClient(client);
                    var ownerLogin = await LoginAsync(ownerClient, ownerEmail, OwnerPassword);
                    var ownerSession = await GetSessionAsync(ownerClient);
                    using var employeeClient = CreateCookieClient(client);
                    var employeeLogin = await LoginAsync(employeeClient, employeeEmail, EmployeePassword);
                    var employeeSession = await GetSessionAsync(employeeClient);
                    return ownerLogin == HttpStatusCode.OK
                        && ownerSession is { Status: HttpStatusCode.OK }
                        && ownerSession.Roles.Contains("Owner")
                        && ownerSession.Permissions.Length == AdminPermissions.All.Count
                        && employeeLogin == HttpStatusCode.OK
                        && employeeSession is { Status: HttpStatusCode.OK }
                        && employeeSession.Permissions.SequenceEqual([AdminPermissions.CustomersRead]);
                });

                mainAppCompleted = true;
            }, null, appArgs, null);

            if (!mainAppCompleted)
            {
                throw new InvalidOperationException(
                    "PH02 main app did not complete (identity gate or startup failure) — aborting before dependent scenarios.");
            }

            // ---- App 2: password reset + session invalidation (fresh limiter) ----
            await withAppAsync("Development", async (app, client) =>
            {
                await checkAsync("PH02 SQL reset: non-Owner rejected (403/401), Owner reset works, old password dies, stamp rotates, sessions invalidated", async () =>
                {
                    using var employeeClient = CreateCookieClient(client);
                    var employeeLogin = await LoginAsync(employeeClient, employeeEmail, EmployeePassword);
                    if (employeeLogin != HttpStatusCode.OK) return false;
                    var beforeProbe = await GetSessionAsync(employeeClient);
                    if (beforeProbe is not { Status: HttpStatusCode.OK }) return false;

                    var employeeToken = await GetTokenAsync(employeeClient);
                    var denied = await SendJsonAsync(employeeClient, employeeToken, HttpMethod.Post,
                        $"/api/v1/admin/users/{employeeId}/reset-password", new { newPassword = "Attempted!2345" });

                    await using (var scope = app.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        stampBeforeReset = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                    }

                    using var ownerClient = CreateCookieClient(client);
                    if (await LoginAsync(ownerClient, ownerEmail, OwnerPassword) != HttpStatusCode.OK) return false;
                    var ownerToken = await GetTokenAsync(ownerClient);
                    var reset = await SendJsonAsync(ownerClient, ownerToken, HttpMethod.Post,
                        $"/api/v1/admin/users/{employeeId}/reset-password", new { newPassword = "ResetPassword!234" });
                    if (reset.Status != HttpStatusCode.OK) return false;

                    await using var verifyScope = app.Services.CreateAsyncScope();
                    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var stampAfter = (await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                    var auditExists = await verifyDb.AuditLogs.AsNoTracking().AnyAsync(a =>
                        a.Action == "AdminUserPasswordReset" && a.EntityId == employeeId.ToString()
                        && a.AdminUserId == ownerId
                        && (a.AfterJson ?? string.Empty).Contains("ResetPassword!234") == false);

                    var staleProbe = await GetSessionAsync(employeeClient);
                    using var oldPwClient = CreateCookieClient(client);
                    var oldLogin = await LoginAsync(oldPwClient, employeeEmail, EmployeePassword);
                    using var newPwClient = CreateCookieClient(client);
                    var newLogin = await LoginAsync(newPwClient, employeeEmail, "ResetPassword!234");

                    return (denied.Status == HttpStatusCode.Forbidden || denied.Status == HttpStatusCode.Unauthorized)
                        && stampBeforeReset.Length > 0 && stampAfter != stampBeforeReset
                        && auditExists
                        && staleProbe is { Status: HttpStatusCode.Unauthorized }
                        && oldLogin == HttpStatusCode.Unauthorized
                        && newLogin == HttpStatusCode.OK;
                });
            }, null, appArgs, null);

            // ---- App 3: weak-password atomicity (fresh limiter) ----
            await withAppAsync("Development", async (app, client) =>
            {
                await checkAsync("PH02 SQL atomicity: weak-password reset fails policy and leaves the current password valid (removal rolled back)", async () =>
                {
                    using var ownerClient = CreateCookieClient(client);
                    if (await LoginAsync(ownerClient, ownerEmail, OwnerPassword) != HttpStatusCode.OK) return false;
                    var token = await GetTokenAsync(ownerClient);
                    var weak = await SendJsonAsync(ownerClient, token, HttpMethod.Post,
                        $"/api/v1/admin/users/{employeeId}/reset-password", new { newPassword = "short" });
                    using var verifyClient = CreateCookieClient(client);
                    var stillWorks = await LoginAsync(verifyClient, employeeEmail, "ResetPassword!234");
                    return weak.Status == HttpStatusCode.BadRequest && stillWorks == HttpStatusCode.OK;
                });
            }, null, appArgs, null);

            // ---- App 4: login audit + logout audit (fresh limiter; 4 HTTP logins) ----
            await withAppAsync("Development", async (app, client) =>
            {
                await checkAsync("PH02 SQL login audit: success, invalid password, disabled, unknown-email generic; logout audited + session dead", async () =>
                {
                    using var client2 = CreateCookieClient(client);
                    var (wrong, wrongBody) = await LoginWithBodyAsync(client2, employeeEmail, "WrongPassword!999");
                    using var unknownClient = CreateCookieClient(client);
                    var (unknown, unknownBody) = await LoginWithBodyAsync(unknownClient, $"nobody-{marker}@example.test", "Whatever!2345");
                    var genericTitlesEqual = ProblemTitle(wrongBody) == ProblemTitle(unknownBody)
                        && ProblemTitle(wrongBody) == "Invalid credentials.";

                    await using (var disableScope = app.Services.CreateAsyncScope())
                    {
                        var db = disableScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var user = await db.Users.SingleAsync(u => u.Id == employee2Id);
                        user.IsEnabled = false;
                        await db.SaveChangesAsync();
                    }
                    using var disabledClient = CreateCookieClient(client);
                    var disabledLogin = await LoginAsync(disabledClient, employee2Email, Employee2Password);

                    using var logoutClient = CreateCookieClient(client);
                    if (await LoginAsync(logoutClient, employeeEmail, "ResetPassword!234") != HttpStatusCode.OK) return false;
                    var logoutToken = await GetTokenAsync(logoutClient);
                    var logout = await SendJsonAsync(logoutClient, logoutToken, HttpMethod.Post,
                        AuthEndpoints.LogoutRoute, null);
                    var probeAfterLogout = await GetSessionAsync(logoutClient);

                    await using var auditScope = app.Services.CreateAsyncScope();
                    var db2 = auditScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var actions = await db2.AuditLogs.AsNoTracking()
                        .Where(a => a.EntityType == "AdminUser" && (a.EntityId == employeeId.ToString() || a.EntityId == employee2Id.ToString()))
                        .Select(a => a.Action + "|" + (a.AfterJson ?? string.Empty))
                        .ToListAsync();
                    return wrong == HttpStatusCode.Unauthorized
                        && unknown == HttpStatusCode.Unauthorized
                        && genericTitlesEqual
                        && disabledLogin == HttpStatusCode.Unauthorized
                        && logout.Status == HttpStatusCode.OK
                        && probeAfterLogout is { Status: HttpStatusCode.Unauthorized }
                        && actions.Any(a => a.StartsWith("AdminUserSignedIn|", StringComparison.Ordinal))
                        && actions.Any(a => a.Contains("invalid_password", StringComparison.Ordinal))
                        && actions.Any(a => a.Contains("disabled", StringComparison.Ordinal))
                        && actions.Any(a => a.StartsWith("AdminUserSignedOut|", StringComparison.Ordinal));
                });
            }, null, appArgs, null);

            // ---- App 5: lockout (fresh limiter; 4 HTTP wrong + 1 direct manager failure -> lockout, then 1 HTTP correct) ----
            await withAppAsync("Development", async (app, client) =>
            {
                await checkAsync("PH02 SQL lockout: repeated wrong passwords lock the account and audit locked_out", async () =>
                {
                    using var client3 = CreateCookieClient(client);
                    for (var i = 0; i < 4; i++)
                    {
                        await LoginAsync(client3, lockEmail, "NopePassword!111");
                    }
                    // Fifth failure via the real SignInManager (direct, not HTTP): persists
                    // the lockout in SQL without consuming HTTP rate-limit budget.
                    await using (var lockScope = app.Services.CreateAsyncScope())
                    {
                        var lockUsers = lockScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                        var lockSignIn = lockScope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
                        var lockUser = await lockUsers.FindByEmailAsync(lockEmail);
                        if (lockUser is null) return false;
                        await lockSignIn.CheckPasswordSignInAsync(lockUser, "NopePassword!111", lockoutOnFailure: true);
                    }
                    // Persisted mid-state (fresh scope): the direct fifth failure must
                    // have engaged lockout in SQL (counter reset to 0 by Identity).
                    await using (var midScope = app.Services.CreateAsyncScope())
                    {
                        var midDb = midScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var midState = await midDb.Users.AsNoTracking().SingleAsync(u => u.Id == lockId);
                        if (midState.LockoutEnd is null || midState.LockoutEnd <= DateTimeOffset.UtcNow) return false;
                    }
                    var correctAfterLockout = await LoginAsync(client3, lockEmail, LockPassword);
                    await using var scope = app.Services.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var lockedAudited = await db.AuditLogs.AsNoTracking().AnyAsync(a =>
                        a.EntityId == lockId.ToString() && a.Action == "AdminUserSignInFailed"
                        && a.AfterJson != null && a.AfterJson.Contains("locked_out"));
                    var lockState = await db.Users.AsNoTracking().SingleAsync(u => u.Id == lockId);
                    return correctAfterLockout == HttpStatusCode.Unauthorized
                        && lockState.LockoutEnd is not null && lockState.LockoutEnd > DateTimeOffset.UtcNow
                        && lockState.AccessFailedCount == 0
                        && lockedAudited;
                });
            }, null, appArgs, null);

            // ---- App 6: concurrency (fresh limiter; exactly 5 HTTP logins) ----
            await withAppAsync("Development", async (app, client) =>
            {
                await checkAsync("PH02 SQL concurrency: parallel resets settle on exactly one final password; parallel reset+login never 5xx", async () =>
                {
                    // F-03/F-05: independent cookie clients per operation; both reset
                    // requests are dispatched (hot) before either is awaited, and a
                    // login is dispatched alongside. Overlap is established at the
                    // client-dispatch level; server-side simultaneity is probable
                    // but not instrumented, so this proves consistency, not timing.
                    string stampBefore;
                    int resetAuditsBefore;
                    await using (var beforeScope = app.Services.CreateAsyncScope())
                    {
                        var db = beforeScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        stampBefore = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == employee3Id)).SecurityStamp ?? string.Empty;
                        resetAuditsBefore = await db.AuditLogs.CountAsync(a =>
                            a.Action == "AdminUserPasswordReset" && a.EntityId == employee3Id.ToString());
                    }

                    using var ownerClientA = CreateCookieClient(client);
                    using var ownerClientB = CreateCookieClient(client);
                    if (await LoginAsync(ownerClientA, ownerEmail, OwnerPassword) != HttpStatusCode.OK) return false;
                    if (await LoginAsync(ownerClientB, ownerEmail, OwnerPassword) != HttpStatusCode.OK) return false;
                    var tokenA = await GetTokenAsync(ownerClientA);
                    var tokenB = await GetTokenAsync(ownerClientB);
                    using var loginClient = CreateCookieClient(client);
                    var resetA = SendJsonAsync(ownerClientA, tokenA, HttpMethod.Post,
                        $"/api/v1/admin/users/{employee3Id}/reset-password", new { newPassword = "ConcurrentA!234" });
                    var resetB = SendJsonAsync(ownerClientB, tokenB, HttpMethod.Post,
                        $"/api/v1/admin/users/{employee3Id}/reset-password", new { newPassword = "ConcurrentB!234" });
                    var loginDuring = LoginAsync(loginClient, employee3Email, Employee3Password);
                    var resultA = await resetA;
                    var resultB = await resetB;
                    var loginStatus = await loginDuring;
                    var resetStatuses = new[] { resultA.Status, resultB.Status };

                    using var verifyA = CreateCookieClient(client);
                    var loginA = await LoginAsync(verifyA, employee3Email, "ConcurrentA!234");
                    using var verifyB = CreateCookieClient(client);
                    var loginB = await LoginAsync(verifyB, employee3Email, "ConcurrentB!234");
                    var exactlyOneWorks = (loginA == HttpStatusCode.OK) != (loginB == HttpStatusCode.OK);
                    var successes = resetStatuses.Count(s => s == HttpStatusCode.OK);

                    await using var afterScope = app.Services.CreateAsyncScope();
                    var afterDb = afterScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                    var stampAfter = (await afterDb.Users.AsNoTracking().SingleAsync(u => u.Id == employee3Id)).SecurityStamp ?? string.Empty;
                    var resetAuditsAfter = await afterDb.AuditLogs.CountAsync(a =>
                        a.Action == "AdminUserPasswordReset" && a.EntityId == employee3Id.ToString());
                    return resetStatuses.All(s => s is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
                        && loginStatus is HttpStatusCode.OK or HttpStatusCode.Unauthorized
                        && successes >= 1
                        && exactlyOneWorks
                        && stampAfter != stampBefore
                        && resetAuditsAfter - resetAuditsBefore == successes;
                });
            }, null, appArgs, null);

            // ---- App 7: audit-failure atomicity + logout-audit-failure (interceptor) ----
            ThrowOnAuditInterceptor.Enabled = false;
            await withAppAsync("Development", async (app, client) =>
            {
                try
                {
                    var auditBefore = 0;
                    string stampBefore = string.Empty;
                    await using (var scope = app.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        auditBefore = await db.AuditLogs.CountAsync(a => a.Action == "AdminUserPasswordReset");
                        stampBefore = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                    }

                    ThrowOnAuditInterceptor.Enabled = true;
                    using var ownerClient = CreateCookieClient(client);
                    var loginStatus = await LoginAsync(ownerClient, ownerEmail, OwnerPassword);
                    ThrowOnAuditInterceptor.Enabled = false;
                    var blockedLogin = loginStatus is HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError;

                    using var ownerClient2 = CreateCookieClient(client);
                    int resetStatusValue;
                    try
                    {
                        if (await LoginAsync(ownerClient2, ownerEmail, OwnerPassword) == HttpStatusCode.OK)
                        {
                            var token = await GetTokenAsync(ownerClient2);
                            ThrowOnAuditInterceptor.Enabled = true;
                            var reset = await SendJsonAsync(ownerClient2, token, HttpMethod.Post,
                                $"/api/v1/admin/users/{employeeId}/reset-password", new { newPassword = "RolledBack!234" });
                            resetStatusValue = (int)reset.Status;
                        }
                        else
                        {
                            resetStatusValue = -1;
                        }
                    }
                    finally
                    {
                        ThrowOnAuditInterceptor.Enabled = false;
                    }

                    await checkAsync("PH02 SQL atomicity: audit persistence failure blocks unaudited login and rolls back password reset", async () =>
                    {
                        await using var scope = app.Services.CreateAsyncScope();
                        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var stampAfter = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                        var auditAfter = await db.AuditLogs.CountAsync(a => a.Action == "AdminUserPasswordReset");
                        using var verifyClient = CreateCookieClient(client);
                        var oldStillWorks = await LoginAsync(verifyClient, employeeEmail, "ResetPassword!234");
                        using var verifyNew = CreateCookieClient(client);
                        var newRejected = await LoginAsync(verifyNew, employeeEmail, "RolledBack!234");
                        return blockedLogin
                            && resetStatusValue >= 500
                            && stampAfter == stampBefore
                            && auditAfter == auditBefore
                            && oldStillWorks == HttpStatusCode.OK
                            && newRejected == HttpStatusCode.Unauthorized;
                    });

                    await checkAsync("PH02 SQL logout audit failure: 503, stamp rotated, old cookie rejected, no logout audit row persisted", async () =>
                    {
                        using var employeeClient = CreateCookieClient(client);
                        if (await LoginAsync(employeeClient, employeeEmail, "ResetPassword!234") != HttpStatusCode.OK) return false;
                        var probeBefore = await GetSessionAsync(employeeClient);
                        if (probeBefore is not { Status: HttpStatusCode.OK }) return false;
                        var token = await GetTokenAsync(employeeClient);

                        string stampBeforeLogout;
                        int logoutAuditsBefore;
                        await using (var beforeScope = app.Services.CreateAsyncScope())
                        {
                            var db = beforeScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                            stampBeforeLogout = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                            logoutAuditsBefore = await db.AuditLogs.CountAsync(a =>
                                a.Action == "AdminUserSignedOut" && a.EntityId == employeeId.ToString());
                        }

                        HttpStatusCode logoutStatus;
                        ThrowOnAuditInterceptor.Enabled = true;
                        try
                        {
                            logoutStatus = (await SendJsonAsync(employeeClient, token, HttpMethod.Post,
                                AuthEndpoints.LogoutRoute, null)).Status;
                        }
                        finally
                        {
                            ThrowOnAuditInterceptor.Enabled = false;
                        }
                        var probeAfter = await GetSessionAsync(employeeClient);

                        await using var afterScope = app.Services.CreateAsyncScope();
                        var afterDb = afterScope.ServiceProvider.GetRequiredService<KemraDbContext>();
                        var stampAfterLogout = (await afterDb.Users.AsNoTracking().SingleAsync(u => u.Id == employeeId)).SecurityStamp ?? string.Empty;
                        var logoutAuditsAfter = await afterDb.AuditLogs.CountAsync(a =>
                            a.Action == "AdminUserSignedOut" && a.EntityId == employeeId.ToString());
                        return logoutStatus == HttpStatusCode.ServiceUnavailable
                            && probeAfter is { Status: HttpStatusCode.Unauthorized }
                            && stampAfterLogout != stampBeforeLogout
                            && logoutAuditsAfter == logoutAuditsBefore;
                    });
                }
                finally
                {
                    ThrowOnAuditInterceptor.Enabled = false;
                    await CleanupAsync(app.Services);
                }
            }, null, appArgs, services =>
            {
                services.RemoveAll<DbContextOptions<KemraDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
                services.AddDbContext<KemraDbContext>(options =>
                {
                    options.UseSqlServer(gate.ConnectionString);
                    options.AddInterceptors(new ThrowOnAuditInterceptor());
                });
            });
        }
        catch
        {
            // Outermost cleanup when failure occurs before the interceptor app
            // (whose finally normally owns cleanup). No-op if already cleaned.
            if (!cleanedUp && userIds.Count > 0)
            {
                await withAppAsync("Development", async (app, _) =>
                {
                    await CleanupAsync(app.Services);
                }, null, appArgs, null);
            }
            throw;
        }
    }

    private sealed record SessionView(HttpStatusCode Status, string[] Roles, string[] Permissions);

    private static HttpClient CreateCookieClient(HttpClient client) =>
        new(new HttpClientHandler
        {
            UseCookies = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        })
        {
            BaseAddress = client.BaseAddress,
        };

    private static async Task<string> GetTokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync(AuthEndpoints.CsrfRoute);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    // F-04: login capturing the raw problem body (timing equivalence is NOT claimed).
    private static async Task<(HttpStatusCode Status, string Body)> LoginWithBodyAsync(HttpClient client, string email, string password)
    {
        var token = await GetTokenAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LoginRoute);
        request.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
        request.Content = JsonContent.Create(new { email, password });
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string ProblemTitle(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("title", out var title) ? title.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string email, string password)
    {
        var token = await GetTokenAsync(client);
        var response = await SendJsonAsync(client, token, HttpMethod.Post, AuthEndpoints.LoginRoute,
            new { email, password });
        return response.Status;
    }

    private static async Task<SessionView?> GetSessionAsync(HttpClient client)
    {
        using var response = await client.GetAsync(AuthEndpoints.SessionRoute);
        if (!response.IsSuccessStatusCode) return new SessionView(response.StatusCode, [], []);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var roles = json.TryGetProperty("roles", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray() : [];
        var permissions = json.TryGetProperty("permissions", out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray() : [];
        return new SessionView(response.StatusCode, roles, permissions);
    }

    private sealed record SendResult(HttpStatusCode Status, JsonElement? Json);

    private static async Task<SendResult> SendJsonAsync(
        HttpClient client, string token, HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
            if (body is not null) request.Content = JsonContent.Create(body);
        }
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        JsonElement? json = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try { json = JsonDocument.Parse(text).RootElement.Clone(); } catch { json = null; }
        }
        return new SendResult(response.StatusCode, json);
    }
}
