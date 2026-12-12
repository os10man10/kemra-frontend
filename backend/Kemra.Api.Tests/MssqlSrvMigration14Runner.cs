using Kemra.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Protected single-migration application vehicle for #14 (PH01FoundationPrep only).
/// Mirrors <see cref="MssqlSrvMigration15Runner"/>: all connection handling goes through
/// <see cref="SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions"/>; there is
/// deliberately no direct-connection path and no all-migrations path in this type.
/// Execution mode is disabled until a separate approval flips the flag.
/// </summary>
public static class MssqlSrvMigration14Runner
{
    public const string TargetMigrationId = "20261211084158_PH01FoundationPrep";
    public const string RequiredPreviousMigrationId = "20261209130000_ExpandBannersForHeroContent";

    // Same pinned disposable target as the #15 runner: the drill database is created once,
    // #14 is applied first, then #15 runs against the same verified target.
    public const string ExpectedWindowsIdentity = @"DESKTOP-OJ3U2B4\KemraMigRunner";
    public const string ExpectedDatabaseName = "Kemra_Phase1_MSSQLSrv_20261210_PH01B001";
    public const int ExpectedDbId = 9;

    /// <summary>Execution stays disabled until an explicit approval flips this flag.</summary>
    public const bool ExecuteEnabled = false;

    public sealed record ValidationResult(bool IsValid, string Reason)
    {
        public static ValidationResult Ok() => new(true, string.Empty);
        public static ValidationResult Fail(string reason) => new(false, reason);
    }

    internal static SqlTestConnectionGate.MssqlServerTargetExpectation ExpectedTarget() =>
        new(ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, ExpectedDatabaseName, ExpectedDbId);

    public static bool TryCreateVerifiedOptions(
        string? connectionString,
        out DbContextOptions<KemraDbContext>? options,
        out string reason) =>
        SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(connectionString, ExpectedTarget(), out options, out reason);

    /// <summary>
    /// Pure preflight-state validation (no database access): the baseline migration must be
    /// applied, #14 must not be applied yet, and #14 must be the first pending migration.
    /// </summary>
    public static ValidationResult ValidateMigrationState(
        IReadOnlyList<string> appliedMigrationIds, IReadOnlyList<string> pendingMigrationIds)
    {
        if (!appliedMigrationIds.Contains(RequiredPreviousMigrationId, StringComparer.Ordinal))
        {
            return ValidationResult.Fail("Baseline migration 20261209130000_ExpandBannersForHeroContent is not recorded as applied.");
        }

        if (appliedMigrationIds.Contains(TargetMigrationId, StringComparer.Ordinal))
        {
            return ValidationResult.Fail("Migration #14 (PH01FoundationPrep) is already applied.");
        }

        if (pendingMigrationIds.Count == 0
            || !string.Equals(pendingMigrationIds[0], TargetMigrationId, StringComparison.Ordinal))
        {
            return ValidationResult.Fail("Pending migrations must start with Migration #14 (PH01FoundationPrep).");
        }

        return ValidationResult.Ok();
    }

    public sealed record MigrationStateResult(
        IReadOnlyList<string> AppliedMigrationIds,
        IReadOnlyList<string> PendingMigrationIds,
        ValidationResult Validation);

    /// <summary>Live EF read-only state probe (applied/pending lists only) through the protected factory.</summary>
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

    public static async Task<ValidationResult> PreflightAsync(
        string? connectionString, CancellationToken cancellationToken = default) =>
        (await GetMigrationStateAsync(connectionString, cancellationToken)).Validation;

    /// <summary>
    /// Applies ONLY the pinned target migration via IMigrator (never all migrations).
    /// Accepts ONLY a connection string; refuses outright while <see cref="ExecuteEnabled"/> is false.
    /// </summary>
    public static async Task ApplyAsync(
        string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!ExecuteEnabled)
        {
            throw new InvalidOperationException(
                "Migration #14 execution is disabled pending separate approval.");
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
/// No-DB checks for the #14 runner: expectation matching and pure state validation without
/// opening any connection; execution mode is proven disabled (it throws before any database contact).
/// </summary>
public static class MssqlSrvMigration14RunnerChecks
{
    private const string TargetDb = MssqlSrvMigration14Runner.ExpectedDatabaseName;

    private static string Conn(string ds, string db, string extra = "") =>
        $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False{extra}";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        string[] baseline =
        [
            "20261125170935_InitialCatalog",
            MssqlSrvMigration14Runner.RequiredPreviousMigrationId,
        ];

        await checkAsync("G4-14 runner: exact identity/server/DB/DB_ID expectation is accepted by the gate matcher", () =>
            Task.FromResult(SqlTestConnectionGate.MatchesMssqlServerTarget(
                MssqlSrvMigration14Runner.ExpectedTarget(),
                MssqlSrvMigration14Runner.ExpectedWindowsIdentity,
                SqlTestConnectionGate.RequiredDataSource,
                TargetDb, 9,
                MssqlSrvMigration14Runner.ExpectedWindowsIdentity,
                MssqlSrvMigration14Runner.ExpectedWindowsIdentity,
                out _)));

        await checkAsync("G4-14 runner: unexpected database name or DB_ID is rejected (incl. KemraDev)", () =>
            Task.FromResult(
                !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration14Runner.ExpectedTarget(),
                    MssqlSrvMigration14Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, "KemraDev", 9,
                    MssqlSrvMigration14Runner.ExpectedWindowsIdentity, MssqlSrvMigration14Runner.ExpectedWindowsIdentity, out _)
                && !SqlTestConnectionGate.MatchesMssqlServerTarget(MssqlSrvMigration14Runner.ExpectedTarget(),
                    MssqlSrvMigration14Runner.ExpectedWindowsIdentity, SqlTestConnectionGate.RequiredDataSource, TargetDb, 10,
                    MssqlSrvMigration14Runner.ExpectedWindowsIdentity, MssqlSrvMigration14Runner.ExpectedWindowsIdentity, out _)));

        await checkAsync("G4-14 runner: missing baseline is rejected", () =>
            Task.FromResult(!MssqlSrvMigration14Runner.ValidateMigrationState(
                ["20261125170935_InitialCatalog"], [MssqlSrvMigration14Runner.TargetMigrationId]).IsValid));

        await checkAsync("G4-14 runner: #14 already applied is rejected", () =>
            Task.FromResult(!MssqlSrvMigration14Runner.ValidateMigrationState(
                [.. baseline, MssqlSrvMigration14Runner.TargetMigrationId],
                [MssqlSrvMigration14Runner.TargetMigrationId]).IsValid));

        await checkAsync("G4-14 runner: #14 first pending (with baseline applied) is accepted", () =>
            Task.FromResult(MssqlSrvMigration14Runner.ValidateMigrationState(
                baseline, [MssqlSrvMigration14Runner.TargetMigrationId, "20261211104709_AddAdminAccountLifecycle"]).IsValid));

        await checkAsync("G4-14 runner: verified-options factory rejects wrong-database strings without connecting", () =>
            Task.FromResult(
                !MssqlSrvMigration14Runner.TryCreateVerifiedOptions(null, out _, out _)
                && !MssqlSrvMigration14Runner.TryCreateVerifiedOptions("not-a-connection", out _, out _)
                && !MssqlSrvMigration14Runner.TryCreateVerifiedOptions(Conn(SqlTestConnectionGate.RequiredDataSource, "KemraDev"), out _, out _)));

        await checkAsync("G4-14 runner: execution mode is disabled and refuses before any database contact", async () =>
        {
            if (MssqlSrvMigration14Runner.ExecuteEnabled) { return false; }
            try
            {
                await MssqlSrvMigration14Runner.ApplyAsync(Conn(SqlTestConnectionGate.RequiredDataSource, TargetDb));
                return false;
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase);
            }
        });

        await checkAsync("G4-14 runner: pinned constants cannot drift (target identity, database, DB_ID, disabled execution)", () =>
            Task.FromResult(
                MssqlSrvMigration14Runner.TargetMigrationId == "20261211084158_PH01FoundationPrep"
                && MssqlSrvMigration14Runner.RequiredPreviousMigrationId == "20261209130000_ExpandBannersForHeroContent"
                && MssqlSrvMigration14Runner.ExpectedWindowsIdentity == @"DESKTOP-OJ3U2B4\KemraMigRunner"
                && MssqlSrvMigration14Runner.ExpectedDatabaseName == "Kemra_Phase1_MSSQLSrv_20261210_PH01B001"
                && MssqlSrvMigration14Runner.ExpectedDbId == 9
                && !MssqlSrvMigration14Runner.ExecuteEnabled));

        await checkAsync("G4-14 runner: source uses only the protected factory, pinned IMigrator target, and no bypass paths", () =>
        {
            var sourcePath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api.Tests", "MssqlSrvMigration14Runner.cs"));
            if (!File.Exists(sourcePath)) { return Task.FromResult(false); }
            var source = File.ReadAllText(sourcePath).Replace("\r\n", "\n");
            var runnerSection = source.Split("public static class MssqlSrvMigration14RunnerChecks")[0];
            return Task.FromResult(
                runnerSection.Contains("TryCreateMssqlServerVerifiedOptions", StringComparison.Ordinal)
                && runnerSection.Contains("MigrateAsync(TargetMigrationId", StringComparison.Ordinal)
                && runnerSection.Contains("ExecuteEnabled = false", StringComparison.Ordinal)
                && !runnerSection.Contains("Database.Migrate(", StringComparison.Ordinal)
                && !runnerSection.Contains("MigrateAsync()", StringComparison.Ordinal)
                && !runnerSection.Contains("new SqlConnection", StringComparison.Ordinal)
                && !runnerSection.Contains("SqlConnectionStringBuilder", StringComparison.Ordinal));
        });
    }

}
