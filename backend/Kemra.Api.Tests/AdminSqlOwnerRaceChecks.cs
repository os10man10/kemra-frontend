using System.Data.Common;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api.Tests;

/// <summary>
/// SQL Server concurrency proof for Finding #1 (last-enabled-Owner race) against the
/// EXISTING temporary verification database Kemra_Phase1_Disposable_20261211_SEC2601A
/// (LocalDB, DB_ID 14, migration history 15). Seeds two fresh Owners, then races
/// cross-disable and cross-demotion pairs through the real lifecycle service; the
/// Serializable transaction plus shared sp_getapplock must leave at least one enabled
/// Owner. Read-only toward project databases: this suite only ever targets the gated
/// disposable connection after verifying server/database/DB_ID/history identity.
/// </summary>
public static class AdminSqlOwnerRaceChecks
{
    private const string ExpectedDatabase = "Kemra_Phase1_Disposable_20261211_SEC2601A";
    private const int ExpectedDbId = 14;
    private const string TestPassword = "SqlLifecycle1!";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string? disposableConnection)
    {
        if (!SqlTestConnectionGate.EvaluateDisposableLocalDb(disposableConnection).IsAccepted)
        {
            await checkAsync("Admin SQL owner-race setup rejected by strict disposable gate", () => Task.FromResult(false));
            return;
        }

        var unique = Guid.NewGuid().ToString("N")[..8];
        var previousEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var previousConnection = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        var previousDataProtectionPath = Environment.GetEnvironmentVariable("DataProtection__KeyStoragePath");
        var dp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kemra-sql-owner-race-dp-" + unique)).FullName;
        WebApplication? app = null;
        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", disposableConnection);
            Environment.SetEnvironmentVariable("DataProtection__KeyStoragePath", dp);

            app = KemraApi.CreateApp(
                [$"--urls", "http://127.0.0.1:0", "--DataProtection:ApplicationName=Kemra.Api.Tests.SqlOwnerRace"],
                services =>
                {
                    services.RemoveAll<DbContextOptions<KemraDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
                    services.AddDbContext<KemraDbContext>(options => options.UseSqlServer(disposableConnection));
                });
            await app.StartAsync();

            // Identity guard: exact temp target + completed history before any write.
            bool identityOk;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var conn = db.Database.GetDbConnection();
                await conn.OpenAsync();
                try
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.CommandText =
                        "SELECT DB_NAME(), CAST(DB_ID() AS INT), CAST((SELECT COUNT(*) FROM dbo.__EFMigrationsHistory) AS INT);";
                    await using var reader = await cmd.ExecuteReaderAsync();
                    identityOk = await reader.ReadAsync()
                        && string.Equals(reader.GetString(0), ExpectedDatabase, StringComparison.Ordinal)
                        && reader.GetInt32(1) == ExpectedDbId
                        && reader.GetInt32(2) == 15;
                }
                finally
                {
                    await conn.CloseAsync();
                }
            }
            if (!identityOk)
            {
                await checkAsync("Admin SQL owner-race identity guard mismatch (server/database/DB_ID/history); refusing to run", () => Task.FromResult(false));
                return;
            }

            int ownerAId, ownerBId;
            using (var scope = app.Services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                if (!await roles.RoleExistsAsync("CatalogReader"))
                    await roles.CreateAsync(new ApplicationRole { Name = "CatalogReader" });
                ownerAId = (await ProvisionAsync(users, "race-owner-a-" + unique + "@example.test")).Id;
                ownerBId = (await ProvisionAsync(users, "race-owner-b-" + unique + "@example.test")).Id;
            }

            // The last-owner guard counts enabled Owners DB-wide; this reused temp DB has
            // accumulated owners from earlier suite runs, so disable every other enabled
            // Owner first to isolate exactly the pair under race (temp DB only).
            using (var scope = app.Services.CreateScope())
            {
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var rm = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var prepDb = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var prepSvc = new AdminAccountLifecycleService(um, rm, prepDb);
                var actorA = await um.FindByIdAsync(ownerAId.ToString());
                foreach (var other in await um.GetUsersInRoleAsync(AdminRoles.Owner))
                {
                    if (other.IsEnabled && other.Id != ownerAId && other.Id != ownerBId)
                    {
                        await prepSvc.DisableAsync(actorA!, other.Id);
                    }
                }
            }

            async Task<(bool Success, Exception? Error)> RaceDisableAsync(int actorId, int targetId, Barrier barrier)
            {
                using var scope = app.Services.CreateScope();
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var rm = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var raceDb = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = await um.FindByIdAsync(actorId.ToString());
                var svc = new AdminAccountLifecycleService(um, rm, raceDb);
                barrier.SignalAndWait();
                try
                {
                    var result = await svc.DisableAsync(actor!, targetId);
                    return (result.Success, null);
                }
                catch (Exception ex)
                {
                    return (false, ex);
                }
            }

            async Task<int> PairEnabledOwnersAsync(int firstId, int secondId)
            {
                using var scope = app.Services.CreateScope();
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                return (await um.GetUsersInRoleAsync(AdminRoles.Owner))
                    .Count(u => u.IsEnabled && (u.Id == firstId || u.Id == secondId));
            }

            using (var barrier = new Barrier(2))
            {
                // Dedicated threads: async continuations can otherwise complete
                // synchronously on one pool thread and serialize the whole race.
                var first = Task.Factory.StartNew(
                    () => RaceDisableAsync(ownerAId, ownerBId, barrier).GetAwaiter().GetResult(),
                    TaskCreationOptions.LongRunning);
                var second = Task.Factory.StartNew(
                    () => RaceDisableAsync(ownerBId, ownerAId, barrier).GetAwaiter().GetResult(),
                    TaskCreationOptions.LongRunning);
                var results = await Task.WhenAll(first, second);
                var enabledAfter = await PairEnabledOwnersAsync(ownerAId, ownerBId);
                await checkAsync($"SQL Finding #1 disable race: at least one enabled Owner survives cross-disable (successes={results.Count(r => r.Success)}, enabledAfter={enabledAfter}, errors={string.Join(",", results.Select(r => (r.Error is null ? "none" : r.Error.GetType().Name + ":" + r.Error.Message)))})",
                    () => Task.FromResult(enabledAfter >= 1 && results.Count(r => r.Success) <= 1));
            }

            // Restore both owners, then race cross-demotion (remove Owner role from each other).
            using (var scope = app.Services.CreateScope())
            {
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var rm = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var svc = new AdminAccountLifecycleService(um, rm, db);
                var actorA = await um.FindByIdAsync(ownerAId.ToString());
                var actorB = await um.FindByIdAsync(ownerBId.ToString());
                if (actorA is { IsEnabled: false })
                {
                    await svc.EnableAsync(actorB!, ownerAId);
                }
                if (actorB is { IsEnabled: false })
                {
                    var freshA = await um.FindByIdAsync(ownerAId.ToString());
                    await svc.EnableAsync(freshA!, ownerBId);
                }
            }

            async Task<(bool Success, Exception? Error)> RaceDemoteAsync(int actorId, int targetId, Barrier barrier)
            {
                using var scope = app.Services.CreateScope();
                var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var rm = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
                var raceDb = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
                var actor = await um.FindByIdAsync(actorId.ToString());
                var svc = new AdminAccountLifecycleService(um, rm, raceDb);
                barrier.SignalAndWait();
                try
                {
                    var result = await svc.SetRolesAsync(actor!, targetId, ["CatalogReader"]);
                    return (result.Success, null);
                }
                catch (Exception ex)
                {
                    return (false, ex);
                }
            }

            using (var barrier = new Barrier(2))
            {
                var first = Task.Factory.StartNew(
                    () => RaceDemoteAsync(ownerAId, ownerBId, barrier).GetAwaiter().GetResult(),
                    TaskCreationOptions.LongRunning);
                var second = Task.Factory.StartNew(
                    () => RaceDemoteAsync(ownerBId, ownerAId, barrier).GetAwaiter().GetResult(),
                    TaskCreationOptions.LongRunning);
                var results = await Task.WhenAll(first, second);
                var enabledAfter = await PairEnabledOwnersAsync(ownerAId, ownerBId);
                await checkAsync($"SQL Finding #1 demote race: at least one enabled Owner survives cross-demotion (successes={results.Count(r => r.Success)}, enabledAfter={enabledAfter}, errors={string.Join(",", results.Select(r => (r.Error is null ? "none" : r.Error.GetType().Name + ":" + r.Error.Message)))})",
                    () => Task.FromResult(enabledAfter >= 1 && results.Count(r => r.Success) <= 1));
            }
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

    private static async Task<ApplicationUser> ProvisionAsync(UserManager<ApplicationUser> users, string email)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        if (!(await users.CreateAsync(user, TestPassword)).Succeeded)
            throw new InvalidOperationException("owner-race user create failed (disposable)");
        if (!(await users.AddToRoleAsync(user, AdminRoles.Owner)).Succeeded)
            throw new InvalidOperationException("owner-race role assign failed (disposable)");
        return user;
    }
}
