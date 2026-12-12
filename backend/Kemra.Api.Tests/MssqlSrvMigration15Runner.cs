using Kemra.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Protected single-migration application vehicle for G4 (PH01B001, Migration #15 only).
/// All connection handling goes through <see cref="SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions"/>
/// (string-only factory + live identity/DB_ID verification interceptor); there is deliberately
/// no direct-connection path and no all-migrations path in this type. Execution mode is disabled
/// until a separate G4-B approval — <see cref="ApplyAsync"/> refuses to run while disabled.
/// </summary>
public static class MssqlSrvMigration15Runner
{
    public const string TargetMigrationId = "20261211104709_AddAdminAccountLifecycle";
    public const string RequiredPreviousMigrationId = "20261211084158_PH01FoundationPrep";
    public const string ExpectedWindowsIdentity = @"DESKTOP-OJ3U2B4\KemraMigRunner";
    public const string ExpectedDatabaseName = "Kemra_Phase1_MSSQLSrv_20261210_PH01B001";
    public const int ExpectedDbId = 9;

    /// <summary>G4-A: execution stays disabled until an explicit G4-B approval flips this flag.</summary>
    public const bool ExecuteEnabled = false;

    public sealed record ValidationResult(bool IsValid, string Reason)
    {
        public static ValidationResult Ok() => new(true, string.Empty);
        public static ValidationResult Fail(string reason) => new(false, reason);
    }

    internal static SqlTestConnectionGate.MssqlServerTargetExpectation ExpectedTarget() =>
        new(ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, ExpectedDatabaseName, ExpectedDbId);

    /// <summary>Builds options ONLY through the protected string-only factory.</summary>
    public static bool TryCreateVerifiedOptions(
        string? connectionString,
        out DbContextOptions<KemraDbContext>? options,
        out string reason) =>
        SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(connectionString, ExpectedTarget(), out options, out reason);

    /// <summary>
    /// Pure preflight-state validation over applied/pending lists (no database access):
    /// #14 must be applied, #15 must not be applied yet, and pending must be exactly [#15].
    /// </summary>
    public static ValidationResult ValidateMigrationState(
        IReadOnlyList<string> appliedMigrationIds, IReadOnlyList<string> pendingMigrationIds)
    {
        if (!appliedMigrationIds.Contains(RequiredPreviousMigrationId, StringComparer.Ordinal))
        {
            return ValidationResult.Fail("Migration #14 (PH01FoundationPrep) is not recorded as applied.");
        }

        if (appliedMigrationIds.Contains(TargetMigrationId, StringComparer.Ordinal))
        {
            return ValidationResult.Fail("Migration #15 is already applied.");
        }

        if (pendingMigrationIds.Count != 1
            || !string.Equals(pendingMigrationIds[0], TargetMigrationId, StringComparison.Ordinal))
        {
            return ValidationResult.Fail("Pending migrations must contain Migration #15 alone.");
        }

        return ValidationResult.Ok();
    }

    public sealed record MigrationStateResult(
        IReadOnlyList<string> AppliedMigrationIds,
        IReadOnlyList<string> PendingMigrationIds,
        ValidationResult Validation);

    /// <summary>
    /// Live EF read-only state probe (applied/pending lists only): accepts ONLY a connection
    /// string and builds options internally through the protected factory — callers can never
    /// supply DbContextOptions or a connection. Identity/DB_ID are proven by the gate
    /// interceptor on first connection. Never applies anything.
    /// </summary>
    public static async Task<MigrationStateResult> GetMigrationStateAsync(
        string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            return new MigrationStateResult([], [], ValidationResult.Fail($"Protected factory refused options: {reason}"));
        }

        await using var context = new KemraDbContext(options);
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
        var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        return new MigrationStateResult(applied, pending, ValidateMigrationState(applied, pending));
    }

    /// <summary>Live preflight (G4-B only): validation view over <see cref="GetMigrationStateAsync"/>.</summary>
    public static async Task<ValidationResult> PreflightAsync(
        string? connectionString, CancellationToken cancellationToken = default) =>
        (await GetMigrationStateAsync(connectionString, cancellationToken)).Validation;

    /// <summary>
    /// Applies ONLY the pinned target migration via IMigrator (never all migrations).
    /// Accepts ONLY a connection string (options are built internally via the protected factory);
    /// refuses outright while <see cref="ExecuteEnabled"/> is false (G4-A phase).
    /// </summary>
    public static async Task ApplyAsync(
        string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!ExecuteEnabled)
        {
            throw new InvalidOperationException(
                "G4 migration execution is disabled pending separate G4-B approval.");
        }

        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            throw new InvalidOperationException($"Protected factory refused options: {reason}");
        }

        var preflight = await PreflightAsync(connectionString, cancellationToken);
        if (!preflight.IsValid)
        {
            throw new InvalidOperationException($"Preflight failed: {preflight.Reason}");
        }

        await using var context = new KemraDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(TargetMigrationId, cancellationToken);
    }
}

/// <summary>
/// No-DB checks for the G4 runner: expectation matching and pure state validation are exercised
/// without opening any connection; execution mode is proven disabled (it throws before any
/// database contact). Source-scan checks pin the absence of bypass paths in the runner itself.
/// </summary>
public static class MssqlSrvMigration15RunnerChecks
{
    private const string TargetDb = MssqlSrvMigration15Runner.ExpectedDatabaseName;

    private static string Conn(string ds, string db, string extra = "") =>
        $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False{extra}";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        string[] baseline =
        [
            "20261125170935_InitialCatalog",
            MssqlSrvMigration15Runner.RequiredPreviousMigrationId,
        ];

        await checkAsync("G4 runner: exact identity/server/DB/DB_ID expectation is accepted by the gate matcher", () =>
            Task.FromResult(SqlTestConnectionGate.MatchesMssqlServerTarget(
                MssqlSrvMigration15Runner.ExpectedTarget(),
                MssqlSrvMigration15Runner.ExpectedWindowsIdentity,
                SqlTestConnectionGate.RequiredDataSource,
                TargetDb, 9,
                MssqlSrvMigration15Runner.ExpectedWindowsIdentity,
                MssqlSrvMigration15Runner.ExpectedWindowsIdentity,
                out _)));

        await checkAsync("G4 runner: unexpected Windows identity is rejected", () =>
            Task.FromResult(
                !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    @"DESKTOP-OJ3U2B4\dell", SqlTestConnectionGate.RequiredDataSource, TargetDb, 9,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)
                && !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, TargetDb, 9,
                    @"DESKTOP-OJ3U2B4\dell", MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)));

        await checkAsync("G4 runner: unexpected SQL Server name is rejected", () =>
            Task.FromResult(
                !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, "OTHER-PC", TargetDb, 9,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)
                && !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, @"DESKTOP-OJ3U2B4\SQLEXPRESS", TargetDb, 9,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)));

        await checkAsync("G4 runner: unexpected database name or DB_ID is rejected (incl. restore DB_ID 10 and KemraDev)", () =>
            Task.FromResult(
                !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, "KemraDev", 9,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)
                && !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, TargetDb, 10,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)
                && !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration15Runner.ExpectedTarget(),
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource,
                    "Kemra_Phase1_MSSQLSrv_20261210_PH01B001_RestoreG2_20261211", 10,
                    MssqlSrvMigration15Runner.ExpectedWindowsIdentity, MssqlSrvMigration15Runner.ExpectedWindowsIdentity, out _)));

        await checkAsync("G4 runner: missing #14 is rejected", () =>
            Task.FromResult(!MssqlSrvMigration15Runner.ValidateMigrationState(
                ["20261125170935_InitialCatalog"], [MssqlSrvMigration15Runner.TargetMigrationId]).IsValid));

        await checkAsync("G4 runner: #15 already applied is rejected", () =>
            Task.FromResult(!MssqlSrvMigration15Runner.ValidateMigrationState(
                [.. baseline, MssqlSrvMigration15Runner.TargetMigrationId],
                [MssqlSrvMigration15Runner.TargetMigrationId]).IsValid));

        await checkAsync("G4 runner: extra or missing pending migrations are rejected", () =>
            Task.FromResult(
                !MssqlSrvMigration15Runner.ValidateMigrationState(baseline,
                    [MssqlSrvMigration15Runner.TargetMigrationId, "20270101000000_Unexpected"]).IsValid
                && !MssqlSrvMigration15Runner.ValidateMigrationState(baseline, []).IsValid
                && !MssqlSrvMigration15Runner.ValidateMigrationState(baseline, ["20270101000000_Unexpected"]).IsValid));

        await checkAsync("G4 runner: pending containing #15 alone (with #14 applied) is accepted", () =>
            Task.FromResult(MssqlSrvMigration15Runner.ValidateMigrationState(
                baseline, [MssqlSrvMigration15Runner.TargetMigrationId]).IsValid));

        await checkAsync("G4 runner: verified-options factory rejects null, malformed and wrong-database strings without connecting", () =>
            Task.FromResult(
                !MssqlSrvMigration15Runner.TryCreateVerifiedOptions(null, out _, out _)
                && !MssqlSrvMigration15Runner.TryCreateVerifiedOptions("not-a-connection", out _, out _)
                && !MssqlSrvMigration15Runner.TryCreateVerifiedOptions(Conn(SqlTestConnectionGate.RequiredDataSource, "KemraDev"), out _, out _)
                && !MssqlSrvMigration15Runner.TryCreateVerifiedOptions(Conn("OTHER-PC", TargetDb), out _, out _)));

        await checkAsync("G4 runner: execution mode is disabled and refuses before any database contact", async () =>
        {
            if (MssqlSrvMigration15Runner.ExecuteEnabled) { return false; }
            try
            {
                // Even a perfectly shaped connection string must be refused before factory/DB use.
                await MssqlSrvMigration15Runner.ApplyAsync(Conn(SqlTestConnectionGate.RequiredDataSource, TargetDb));
                return false;
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase);
            }
        });

        await checkAsync("G4 runner: public API accepts no caller-supplied options or connections (string-only entry points)", () =>
        {
            var publicMethods = typeof(MssqlSrvMigration15Runner).GetMethods(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            bool AcceptsOptions(System.Reflection.ParameterInfo p) =>
                p.ParameterType == typeof(DbContextOptions<KemraDbContext>) && !p.IsOut;
            bool AcceptsConnection(System.Reflection.ParameterInfo p) =>
                typeof(System.Data.Common.DbConnection).IsAssignableFrom(p.ParameterType);

            var apply = typeof(MssqlSrvMigration15Runner).GetMethod(nameof(MssqlSrvMigration15Runner.ApplyAsync));
            var preflight = typeof(MssqlSrvMigration15Runner).GetMethod(nameof(MssqlSrvMigration15Runner.PreflightAsync));

            return Task.FromResult(
                apply is not null
                && apply.GetParameters().FirstOrDefault()?.ParameterType == typeof(string)
                && preflight is not null
                && preflight.GetParameters().FirstOrDefault()?.ParameterType == typeof(string)
                && publicMethods.All(m => m.GetParameters().All(p => !AcceptsOptions(p) && !AcceptsConnection(p))));
        });

        await checkAsync("G4 runner: preflight with missing or malformed connection string fails closed without connecting", async () =>
        {
            var nullResult = await MssqlSrvMigration15Runner.PreflightAsync(null);
            var garbageResult = await MssqlSrvMigration15Runner.PreflightAsync("not-a-connection");
            var wrongDbResult = await MssqlSrvMigration15Runner.PreflightAsync(
                Conn(SqlTestConnectionGate.RequiredDataSource, "KemraDev"));
            return !nullResult.IsValid && !garbageResult.IsValid && !wrongDbResult.IsValid;
        });

        await checkAsync("G4 runner: pinned constants cannot drift (target identity, database, DB_ID, disabled execution)", () =>
            Task.FromResult(
                MssqlSrvMigration15Runner.TargetMigrationId == "20261211104709_AddAdminAccountLifecycle"
                && MssqlSrvMigration15Runner.RequiredPreviousMigrationId == "20261211084158_PH01FoundationPrep"
                && MssqlSrvMigration15Runner.ExpectedWindowsIdentity == @"DESKTOP-OJ3U2B4\KemraMigRunner"
                && MssqlSrvMigration15Runner.ExpectedDatabaseName == "Kemra_Phase1_MSSQLSrv_20261210_PH01B001"
                && MssqlSrvMigration15Runner.ExpectedDbId == 9
                && !MssqlSrvMigration15Runner.ExecuteEnabled));

        await checkAsync("G4 runner: source uses only the protected factory, pinned IMigrator target, and no bypass paths", () =>
        {
            var sourcePath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api.Tests", "MssqlSrvMigration15Runner.cs"));
            if (!File.Exists(sourcePath)) { return Task.FromResult(false); }
            var source = File.ReadAllText(sourcePath).Replace("\r\n", "\n");
            var runnerSection = source.Split("public static class MssqlSrvMigration15RunnerChecks")[0];
            var preflightStart = runnerSection.IndexOf("Task<ValidationResult> PreflightAsync", StringComparison.Ordinal);
            var applyStart = runnerSection.IndexOf("public static async Task ApplyAsync", StringComparison.Ordinal);
            var preflightSegment = preflightStart >= 0 && applyStart > preflightStart
                ? runnerSection[preflightStart..applyStart]
                : string.Empty;
            return Task.FromResult(
                runnerSection.Contains("TryCreateMssqlServerVerifiedOptions", StringComparison.Ordinal)
                && runnerSection.Contains("Task ApplyAsync(\n        string? connectionString", StringComparison.Ordinal)
                && runnerSection.Contains("PreflightAsync(\n        string? connectionString", StringComparison.Ordinal)
                && !runnerSection.Contains("DbContextOptions<KemraDbContext> options, CancellationToken", StringComparison.Ordinal)
                && runnerSection.Contains("GetAppliedMigrationsAsync", StringComparison.Ordinal)
                && runnerSection.Contains("GetPendingMigrationsAsync", StringComparison.Ordinal)
                && preflightSegment.Contains("GetMigrationStateAsync", StringComparison.Ordinal)
                && !preflightSegment.Contains("MigrateAsync(", StringComparison.Ordinal)
                && runnerSection.Contains("MigrateAsync(TargetMigrationId", StringComparison.Ordinal)
                && runnerSection.Contains("ExecuteEnabled = false", StringComparison.Ordinal)
                && !runnerSection.Contains("Database.Migrate(", StringComparison.Ordinal)
                && !runnerSection.Contains("MigrateAsync()", StringComparison.Ordinal)
                && !runnerSection.Contains("new SqlConnection", StringComparison.Ordinal)
                && !runnerSection.Contains("SqlConnectionStringBuilder", StringComparison.Ordinal)
                && !runnerSection.Contains("database update", StringComparison.OrdinalIgnoreCase));
        });
    }
}
