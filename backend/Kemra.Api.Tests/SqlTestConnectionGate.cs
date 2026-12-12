using System.Data;
using System.Data.Common;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Kemra.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kemra.Api.Tests;

/// <summary>
/// Shared non-connecting validation for the dedicated SQL integration-test connection.
/// Accepts only the documented disposable test database on the required server with
/// Windows Integrated Authentication and required transport security. No connection is opened.
/// </summary>
internal static class SqlTestConnectionGate
{
    internal const string TestConnectionSetting = "KEMRA_ADMIN_CATALOG_TEST_CONNECTION";
    internal const string DocumentedTestDatabase = "KemraMigrationCheck_20261126";
    /// <summary>
    /// The ONLY database the Path-A gate now accepts: the isolated verification temp
    /// database created for the final security verification (2026-12-12). The legacy
    /// documented name above is retired and rejected (retained evidence DB, DB_ID 8).
    /// </summary>
    internal const string ApprovedVerificationDatabase = "Kemra_Phase1_MSSQLSrv_20261211_SEC2605E";
    internal const string RequiredDataSource = "DESKTOP-OJ3U2B4";

    /// <summary>
    /// Batch 1 verification: the ONLY suite name the Batch1VerificationDatabase
    /// path accepts. Callers must pass this explicitly; there is no inference.
    /// </summary>
    internal const string PartySqlSuiteName = "party-sql";

    /// <summary>
    /// Exact disposable database authorized solely for the party-sql suite via
    /// <see cref="EvaluatePartySql"/>. Path A (<see cref="Evaluate"/>) does not
    /// accept this database, and no other suite may use this path.
    /// </summary>
    internal const string Batch1VerificationDatabase = "KemraBatch1Verification_20261212";

    /// <summary>PH02 SQL verification suite identity (see <see cref="EvaluatePh02Sql"/>).</summary>
    internal const string Ph02SqlSuiteName = "ph02-sql";

    /// <summary>
    /// Exact disposable database authorized solely for the ph02-sql suite via
    /// <see cref="EvaluatePh02Sql"/>. No other suite or gate path accepts it.
    /// </summary>
    internal const string Ph02VerificationDatabase = "KemraPH02Verification_20261212";

    // ---- Strictly isolated disposable-LocalDB test-only path (separate from the gate above). ----
    /// <summary>Explicit test-only env var; no fallback to application ConnectionStrings:Kemra.</summary>
    internal const string DisposableTestConnectionSetting = "KEMRA_DISPOSABLE_LOCALDB_TEST_CONNECTION";
    /// <summary>Exact required LocalDB instance name (normalized). No other LocalDB instance is accepted.</summary>
    internal const string DisposableLocalDbInstance = "(localdb)\\KEMRA-P1-Verify";
    /// <summary>Disposable databases must start with this prefix; nothing else is accepted.</summary>
    internal const string DisposableDatabasePrefix = "Kemra_Phase1_";

    // ---- MSSQLSERVER default-instance disposable test-only path (separate from both gates above). ----
    internal const string MssqlServerDisposableTestConnectionSetting = "KEMRA_MSSQLSERVER_DISPOSABLE_CONNECTION";
    /// <summary>
    /// Expected-DB_ID pin for the MSSQLServer disposable path. This is an operational pin, not a
    /// secret and not tamper-proof by itself: the value must be recorded at database creation under
    /// separate approval and supplied by the operator; the name pattern alone never proves identity.
    /// </summary>
    internal const string MssqlServerExpectedDbIdSetting = "KEMRA_MSSQLSERVER_EXPECTED_DB_ID";

    // Step 5A D1/D2: closed-purpose strict disposable naming (purpose + yyyyMMdd + 8-char unique
    // suffix, anchors \A/\z) plus an explicit retained/protected denylist that rejects regardless
    // of any future pattern relaxation. The pattern alone never proves a database is disposable.
    // Governance: never reuse a previous run's name, and add any database retained for evidence
    // to the denylist below in the same change that retains it.
    private static readonly Regex DisposableDatabasePattern = new(
        @"\AKemra_Phase1_(Auth|Banners|OwnerLock|Media|Phase2Final|Disposable)_[0-9]{8}_[A-Za-z0-9]{8}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MssqlServerDisposableDatabasePattern = new(
        @"\AKemra_Phase1_MSSQLSrv_[0-9]{8}_[A-Za-z0-9]{8}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ForbiddenDisposableDatabases = new(StringComparer.OrdinalIgnoreCase)
    {
        "KemraDev",
        "KemraDb",
        "KemraMigrationCheck_20261126",
        "Kemra_Phase1_Media_20261209",
        "Kemra_Phase1_Preupgrade_20261209_202012",
        "Kemra_Phase1_OwnerLock_20261210_R1",
        "Kemra_Phase1_OwnerLock_20261210_R2",
        "Kemra_Phase1_Banners_20261209_2024",
        "Kemra_Phase1_Banners_20261209_2028",
        "Kemra_Phase1_Banners_20261209_2037",
        "Kemra_Phase1_Banners_20261209_2038",
        "master",
        "tempdb",
        "model",
        "msdb",
    };

    /// <summary>
    /// Test-only acceptance for a genuinely isolated SQL Server LocalDB instance created for this
    /// phase. Fail-closed: accepts ONLY <see cref="DisposableLocalDbInstance"/> +
    /// the strict disposable name pattern (never a retained/protected database), integrated auth, no username/password, no remote
    /// server, no other LocalDB instance, no forbidden/existing database, and NO fallback.
    /// Requires an explicitly supplied dedicated connection string; nothing is read from app config.
    /// The original <see cref="Evaluate"/> gate is unchanged and still rejects this target.
    /// </summary>
    internal static SqlTestConnectionGateResult EvaluateDisposableLocalDb(string? dedicatedConnection)
    {
        if (string.IsNullOrWhiteSpace(dedicatedConnection))
        {
            return SqlTestConnectionGateResult.Reject($"{DisposableTestConnectionSetting} is not configured");
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(dedicatedConnection);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return SqlTestConnectionGateResult.Reject($"{DisposableTestConnectionSetting} is not a valid SQL connection setting");
        }

        // DataSource: exact normalized match for the one disposable LocalDB instance.
        var dataSource = NormalizeLocalDbDataSource(builder.DataSource);
        if (!string.Equals(dataSource, DisposableLocalDbInstance, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject($"DataSource must be exactly {DisposableLocalDbInstance}");
        }

        // Database: explicit retained/protected denylist first, then the strict disposable
        // name pattern (closed purpose list + date + unique suffix). Never a shared prefix.
        var database = builder.InitialCatalog?.Trim() ?? string.Empty;
        if (database.Length == 0 || ForbiddenDisposableDatabases.Contains(database))
        {
            return SqlTestConnectionGateResult.Reject("forbidden or system database name");
        }

        if (!DisposableDatabasePattern.IsMatch(database))
        {
            return SqlTestConnectionGateResult.Reject("database must match the strict disposable name pattern");
        }

        // Integrated auth only; no credentials.
        if (!builder.IntegratedSecurity)
        {
            return SqlTestConnectionGateResult.Reject("IntegratedSecurity must be true");
        }
        if (!string.IsNullOrWhiteSpace(builder.UserID) || !string.IsNullOrWhiteSpace(builder.Password))
        {
            return SqlTestConnectionGateResult.Reject("SQL username/password must not be supplied");
        }

        // No attached-file database; keep it strictly server-managed disposable.
        if (!string.IsNullOrWhiteSpace(builder.AttachDBFilename))
        {
            return SqlTestConnectionGateResult.Reject("AttachDBFilename is not allowed");
        }

        // Closed key whitelist (Step 5A D4 + Step 6B): enforced by a conservative unconditional
        // raw ';' split (every fragment must be an allowed group; duplicates reject), so a key
        // hidden inside quotes/braces from a quote-aware manual parser still rejects. Target
        // fields above are read from the builder SqlClient will actually use. Path A is unchanged.
        var keyValidation = ValidateDisposableKeys(dedicatedConnection);
        if (keyValidation is not null)
        {
            return keyValidation;
        }

        // Encryption policy (Step 5A D3): Encrypt=True and TrustServerCertificate=False are
        // mandatory, explicit, and non-duplicated. Never loosen on a LocalDB compatibility
        // surprise; stop for a separate decision instead.
        var explicitSettings = InspectExplicitSecuritySettings(dedicatedConnection);
        if (!explicitSettings.IsValid)
        {
            return SqlTestConnectionGateResult.Reject(explicitSettings.Reason);
        }

        if (!explicitSettings.HasEncrypt)
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be explicitly set to true");
        }

        if (!explicitSettings.HasTrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be explicitly set to false");
        }

        var encrypt = builder.Encrypt.ToString();
        if (!string.Equals(encrypt, "True", StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be true");
        }

        if (builder.TrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be false");
        }

        return SqlTestConnectionGateResult.Accept(dedicatedConnection);
    }

    // ---- MSSQLSERVER default-instance disposable test-only path (separate from both gates above). ----
    // String-only validation, mirroring the disposable-LocalDB path with a distinct server literal
    // and database-name pattern. This gate does NOT prove the actual Windows identity, the connected
    // server, or the DB_ID at runtime; operational harnesses must additionally verify the process
    // Windows identity and the connected @@SERVERNAME / DB_NAME() / DB_ID() / login before any
    // migration or test runs. No fallback to any other connection string is permitted.
    internal static SqlTestConnectionGateResult EvaluateMssqlServerDisposable(string? dedicatedConnection)
    {
        if (string.IsNullOrWhiteSpace(dedicatedConnection))
        {
            return SqlTestConnectionGateResult.Reject($"{MssqlServerDisposableTestConnectionSetting} is not configured");
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(dedicatedConnection);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return SqlTestConnectionGateResult.Reject($"{MssqlServerDisposableTestConnectionSetting} is not a valid SQL connection setting");
        }

        var dataSource = builder.DataSource?.Trim() ?? string.Empty;
        if (!string.Equals(dataSource, RequiredDataSource, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject($"DataSource must be exactly {RequiredDataSource}");
        }

        var database = builder.InitialCatalog?.Trim() ?? string.Empty;
        if (database.Length == 0 || ForbiddenDisposableDatabases.Contains(database))
        {
            return SqlTestConnectionGateResult.Reject("forbidden or system database name");
        }

        if (!MssqlServerDisposableDatabasePattern.IsMatch(database))
        {
            return SqlTestConnectionGateResult.Reject("database must match the strict MSSQLSrv disposable name pattern");
        }

        if (!builder.IntegratedSecurity)
        {
            return SqlTestConnectionGateResult.Reject("IntegratedSecurity must be true");
        }
        if (!string.IsNullOrWhiteSpace(builder.UserID) || !string.IsNullOrWhiteSpace(builder.Password))
        {
            return SqlTestConnectionGateResult.Reject("SQL username/password must not be supplied");
        }

        if (!string.IsNullOrWhiteSpace(builder.AttachDBFilename))
        {
            return SqlTestConnectionGateResult.Reject("AttachDBFilename is not allowed");
        }

        var keyValidation = ValidateDisposableKeys(dedicatedConnection);
        if (keyValidation is not null)
        {
            return keyValidation;
        }

        var explicitSettings = InspectExplicitSecuritySettings(dedicatedConnection);
        if (!explicitSettings.IsValid)
        {
            return SqlTestConnectionGateResult.Reject(explicitSettings.Reason);
        }

        if (!explicitSettings.HasEncrypt)
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be explicitly set to true");
        }

        if (!explicitSettings.HasTrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be explicitly set to false");
        }

        var encrypt = builder.Encrypt.ToString();
        if (!string.Equals(encrypt, "True", StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be true");
        }

        if (builder.TrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be false");
        }

        return SqlTestConnectionGateResult.Accept(dedicatedConnection);
    }

    /// <summary>
    /// Validates the pinned expected DB_ID for the MSSQLServer disposable path (no connection).
    /// Missing or non-positive/invalid values are rejected; there is no default or fallback.
    /// On acceptance the trimmed setting text is carried in ConnectionString for the caller to parse.
    /// </summary>
    internal static SqlTestConnectionGateResult EvaluateMssqlServerExpectedDbId(string? expectedDbIdSetting)
    {
        if (string.IsNullOrWhiteSpace(expectedDbIdSetting))
        {
            return SqlTestConnectionGateResult.Reject($"{MssqlServerExpectedDbIdSetting} is not configured");
        }

        var trimmed = expectedDbIdSetting.Trim();
        if (!int.TryParse(trimmed, out var dbId) || dbId <= 0)
        {
            return SqlTestConnectionGateResult.Reject($"{MssqlServerExpectedDbIdSetting} must be a positive integer DB_ID");
        }

        return SqlTestConnectionGateResult.Accept(trimmed);
    }

    // ---- Post-connection target verification (MSSQLServer disposable path) ----
    // String validation above never proves the live connection. The interceptor below verifies
    // every connection EF opens, on that very connection, before EF runs any command on it.
    // It holds no "already verified" state: every (re)open is verified again, and no verified
    // state survives a close, dispose, or replacement of the connection object.
    internal sealed record MssqlServerTargetExpectation(
        string ExpectedWindowsIdentity, string ExpectedServerName, string ExpectedDatabaseName, int ExpectedDbId);

    internal static bool TryCreateMssqlServerTargetExpectation(
        string? expectedWindowsIdentity,
        string? acceptedConnectionString,
        string? expectedDbIdSetting,
        out MssqlServerTargetExpectation? expectation,
        out string reason)
    {
        expectation = null;
        if (string.IsNullOrWhiteSpace(expectedWindowsIdentity))
        {
            reason = "expected Windows identity is not configured";
            return false;
        }

        var gate = EvaluateMssqlServerDisposable(acceptedConnectionString);
        if (!gate.IsAccepted)
        {
            reason = gate.Reason;
            return false;
        }

        var dbIdResult = EvaluateMssqlServerExpectedDbId(expectedDbIdSetting);
        if (!dbIdResult.IsAccepted)
        {
            reason = dbIdResult.Reason;
            return false;
        }

        var builder = new SqlConnectionStringBuilder(acceptedConnectionString);
        expectation = new MssqlServerTargetExpectation(
            expectedWindowsIdentity.Trim(),
            RequiredDataSource,
            (builder.InitialCatalog ?? string.Empty).Trim(),
            int.Parse(dbIdResult.ConnectionString!, System.Globalization.CultureInfo.InvariantCulture));
        reason = string.Empty;
        return true;
    }

    internal static bool MatchesMssqlServerTarget(
        MssqlServerTargetExpectation expected,
        string? windowsIdentity,
        string? serverName,
        string? databaseName,
        int? dbId,
        string? originalLogin,
        string? suserName,
        out string reason)
    {
        bool Eq(string? actual, string exp) =>
            !string.IsNullOrWhiteSpace(actual) && string.Equals(actual!.Trim(), exp, StringComparison.OrdinalIgnoreCase);

        if (!Eq(windowsIdentity, expected.ExpectedWindowsIdentity)) { reason = "windows process identity mismatch"; return false; }
        if (!Eq(serverName, expected.ExpectedServerName)) { reason = "server name mismatch"; return false; }
        if (!Eq(databaseName, expected.ExpectedDatabaseName)) { reason = "database name mismatch"; return false; }
        if (dbId is null || dbId.Value != expected.ExpectedDbId) { reason = "DB_ID mismatch"; return false; }
        if (!Eq(originalLogin, expected.ExpectedWindowsIdentity)) { reason = "ORIGINAL_LOGIN mismatch"; return false; }
        if (!Eq(suserName, expected.ExpectedWindowsIdentity)) { reason = "SUSER_SNAME mismatch"; return false; }
        reason = string.Empty;
        return true;
    }

    internal static void EnsureConnectionNotPreOpened(DbConnection connection)
    {
        if (connection.State == ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "Pre-opened unverified connections are rejected; pass a closed connection so EF opens it through the verification interceptor.");
        }
    }

    internal sealed class MssqlServerTargetVerificationInterceptor : DbConnectionInterceptor
    {
        private readonly MssqlServerTargetExpectation _expectation;
        private readonly string _processIdentity;

        public MssqlServerTargetVerificationInterceptor(MssqlServerTargetExpectation expectation)
        {
            _expectation = expectation;
            _processIdentity = WindowsIdentity.GetCurrent().Name;
        }

        public override InterceptionResult ConnectionOpening(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            EnsureConnectionNotPreOpened(connection);
            return result;
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT @@SERVERNAME, DB_NAME(), DB_ID(), ORIGINAL_LOGIN(), SUSER_SNAME();";
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new InvalidOperationException("MSSQLServer target verification returned no row");
                }

                var serverName = reader.IsDBNull(0) ? null : reader.GetString(0);
                var databaseName = reader.IsDBNull(1) ? null : reader.GetString(1);
                int? dbId = reader.IsDBNull(2) ? null : Convert.ToInt32(reader.GetValue(2));
                var originalLogin = reader.IsDBNull(3) ? null : reader.GetString(3);
                var suserName = reader.IsDBNull(4) ? null : reader.GetString(4);

                if (!MatchesMssqlServerTarget(_expectation, _processIdentity, serverName, databaseName, dbId, originalLogin, suserName, out var reason))
                {
                    throw new InvalidOperationException($"MSSQLServer target verification failed: {reason}");
                }
            }
            catch (InvalidOperationException)
            {
                try { connection.Close(); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                try { connection.Close(); } catch { }
                throw new InvalidOperationException($"MSSQLServer target verification failed: {ex.Message}", ex);
            }
        }
    }

    /// <summary>
    /// The ONLY sanctioned way to build DbContext options for the protected MSSQLServer disposable
    /// path. Accepts a connection STRING only — there is intentionally no overload accepting a
    /// SqlConnection/DbConnection, so a pre-opened unverified connection cannot enter this path
    /// through the factory at all. The string must pass EvaluateMssqlServerDisposable, its database
    /// must match the expectation, and the current process Windows identity must equal the expected
    /// identity (compared after trim, ordinal-ignore-case; unregistered UPN/FQDN forms do not match).
    /// Building options never opens a connection.
    /// </summary>
    internal static bool TryCreateMssqlServerVerifiedOptions(
        string? acceptedConnectionString,
        MssqlServerTargetExpectation? expectation,
        out DbContextOptions<KemraDbContext>? options,
        out string reason)
    {
        options = null;
        if (expectation is null)
        {
            reason = "target expectation is not configured";
            return false;
        }

        if (expectation.ExpectedDbId <= 0)
        {
            reason = "expected DB_ID must be a positive integer";
            return false;
        }

        var gate = EvaluateMssqlServerDisposable(acceptedConnectionString);
        if (!gate.IsAccepted)
        {
            reason = gate.Reason;
            return false;
        }

        var processIdentity = WindowsIdentity.GetCurrent().Name;
        if (!string.Equals(processIdentity.Trim(), expectation.ExpectedWindowsIdentity, StringComparison.OrdinalIgnoreCase))
        {
            reason = "windows process identity mismatch";
            return false;
        }

        var builder = new SqlConnectionStringBuilder(acceptedConnectionString);
        var databaseName = (builder.InitialCatalog ?? string.Empty).Trim();
        if (!string.Equals(databaseName, expectation.ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            reason = "database name mismatch";
            return false;
        }

        options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer(acceptedConnectionString)
            .AddInterceptors(new MssqlServerTargetVerificationInterceptor(expectation))
            .Options;
        reason = string.Empty;
        return true;
    }

    // Disposable-path key validation (Step 6B): an unconditional raw ';' split treats every
    // fragment as a potential key, so a key hidden inside a quoted/braced value from a
    // quote-aware manual parser still rejects (fail-closed; disposable strings never need
    // quoted semicolons). builder.Keys is deliberately NOT enumerated: SqlConnectionStringBuilder
    // reports unset default keys (e.g. an empty Failover Partner) that are not user-supplied.
    // Target fields are validated from builder values by the caller. Path A validation above
    // is unchanged.
    private static SqlTestConnectionGateResult? ValidateDisposableKeys(string dedicatedConnection)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in dedicatedConnection.Split(';'))
        {
            var trimmed = segment.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var equalsIndex = trimmed.IndexOf('=');
            if (equalsIndex < 0)
            {
                return SqlTestConnectionGateResult.Reject("malformed connection setting segment");
            }

            var rawKey = trimmed[..equalsIndex].Trim();
            var group = CanonicalAllowedKeyGroup(rawKey);
            if (group is null)
            {
                return SqlTestConnectionGateResult.Reject($"connection setting key '{rawKey}' is not allowed");
            }

            if (!seen.Add(group))
            {
                return SqlTestConnectionGateResult.Reject($"{group} must not be duplicated or conflicting");
            }
        }

        return null;
    }

    /// <summary>Trim + lowercase + collapse separators so (LocalDB)\Name variants compare safely.</summary>
    private static string NormalizeLocalDbDataSource(string? dataSource)
    {
        var trimmed = (dataSource ?? string.Empty).Trim();
        // accept '(localdb)\X' / '(LocalDB)\X' / '(localdb)/X' spacing variants
        var s = trimmed.Replace("/", "\\", StringComparison.Ordinal);
        // remove optional leading pipe etc.? no — keep strict; only normalize case + duplicate backslashes
        while (s.Contains("\\\\", StringComparison.Ordinal))
        {
            s = s.Replace("\\\\", "\\", StringComparison.Ordinal);
        }
        return s;
    }

    internal static SqlTestConnectionGateResult Evaluate(string? dedicatedConnection)
    {
        return EvaluateExactDatabase(dedicatedConnection, ApprovedVerificationDatabase);
    }

    /// <summary>
    /// Batch 1 verification path: accepts ONLY the exact
    /// <see cref="Batch1VerificationDatabase"/> on the required local server,
    /// and ONLY when the caller explicitly identifies as the party-sql suite.
    /// Every other validation (integrated security, explicit encryption,
    /// certificate trust off, key whitelist) is identical to Path A. No
    /// connection is opened; this is string validation only.
    /// </summary>
    internal static SqlTestConnectionGateResult EvaluatePartySql(string? dedicatedConnection, string? suiteName)
    {
        if (!string.Equals(suiteName, PartySqlSuiteName, StringComparison.Ordinal))
        {
            return SqlTestConnectionGateResult.Reject("the Batch 1 verification database is authorized only for the party-sql suite");
        }

        return EvaluateExactDatabase(dedicatedConnection, Batch1VerificationDatabase);
    }

    /// <summary>
    /// PH02 SQL verification path: accepts ONLY the exact
    /// <see cref="Ph02VerificationDatabase"/> on the required local server,
    /// and ONLY when the caller explicitly identifies as the ph02-sql suite.
    /// All other validation is identical to Path A. String validation only —
    /// no connection is opened. Fail-closed on any ambiguity; there is no
    /// fallback to any other database.
    /// </summary>
    internal static SqlTestConnectionGateResult EvaluatePh02Sql(string? dedicatedConnection, string? suiteName)
    {
        if (!string.Equals(suiteName, Ph02SqlSuiteName, StringComparison.Ordinal))
        {
            return SqlTestConnectionGateResult.Reject("the PH02 verification database is authorized only for the ph02-sql suite");
        }

        return EvaluateExactDatabase(dedicatedConnection, Ph02VerificationDatabase);
    }

    private static SqlTestConnectionGateResult EvaluateExactDatabase(string? dedicatedConnection, string expectedDatabase)
    {
        if (string.IsNullOrWhiteSpace(dedicatedConnection))
        {
            return SqlTestConnectionGateResult.Reject($"{TestConnectionSetting} is not configured");
        }

        var explicitSettings = InspectExplicitSecuritySettings(dedicatedConnection);
        if (!explicitSettings.IsValid)
        {
            return SqlTestConnectionGateResult.Reject(explicitSettings.Reason);
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(dedicatedConnection);
        }
        catch (ArgumentException)
        {
            return SqlTestConnectionGateResult.Reject($"{TestConnectionSetting} is not a valid SQL connection setting");
        }

        if (!string.Equals(builder.InitialCatalog, expectedDatabase, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("the configured database is not the approved isolated verification database");
        }

        if (!string.Equals(builder.DataSource, RequiredDataSource, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject($"DataSource must be {RequiredDataSource}");
        }

        if (!builder.IntegratedSecurity)
        {
            return SqlTestConnectionGateResult.Reject("IntegratedSecurity must be true");
        }

        if (!string.IsNullOrWhiteSpace(builder.UserID) || !string.IsNullOrWhiteSpace(builder.Password))
        {
            return SqlTestConnectionGateResult.Reject("SQL authentication credentials must not be supplied");
        }

        if (!explicitSettings.HasEncrypt)
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be explicitly set to true");
        }

        if (!explicitSettings.HasTrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be explicitly set to false");
        }

        // Microsoft.Data.SqlClient 5+/6+ exposes Encrypt as SqlConnectionEncryptOption;
        // ToString() normalizes True/Mandatory to "True", Optional/False to "False", Strict to "Strict".
        var encrypt = builder.Encrypt.ToString();
        if (!string.Equals(encrypt, "True", StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("Encrypt must be true");
        }

        if (builder.TrustServerCertificate)
        {
            return SqlTestConnectionGateResult.Reject("TrustServerCertificate must be false");
        }

        var keyValidation = ValidateAllowedKeys(dedicatedConnection);
        if (keyValidation is not null)
        {
            return keyValidation;
        }

        return SqlTestConnectionGateResult.Accept(dedicatedConnection);
    }

    private static ExplicitSecuritySettings InspectExplicitSecuritySettings(string connectionString)
    {
        List<string> keys;
        try
        {
            keys = ParseConnectionStringKeys(connectionString);
        }
        catch (ArgumentException)
        {
            return ExplicitSecuritySettings.Invalid($"{TestConnectionSetting} is not a valid SQL connection setting");
        }

        var encryptCount = 0;
        var trustServerCertificateCount = 0;
        foreach (var key in keys)
        {
            var canonical = CanonicalizeKey(key);
            if (canonical is null)
            {
                continue;
            }

            if (string.Equals(canonical, "Encrypt", StringComparison.OrdinalIgnoreCase))
            {
                encryptCount++;
            }
            else if (string.Equals(canonical, "TrustServerCertificate", StringComparison.OrdinalIgnoreCase))
            {
                trustServerCertificateCount++;
            }
        }

        if (encryptCount > 1)
        {
            return ExplicitSecuritySettings.Invalid("Encrypt must not be duplicated or conflicting");
        }

        if (trustServerCertificateCount > 1)
        {
            return ExplicitSecuritySettings.Invalid("TrustServerCertificate must not be duplicated or conflicting");
        }

        return new ExplicitSecuritySettings(true, string.Empty, encryptCount == 1, trustServerCertificateCount == 1);
    }

    // Strict key whitelist (R1): only the exact server/database/auth/TLS/application
    // keys may appear in the dedicated test connection string. Any other key — known
    // SqlClient keys such as AttachDBFilename or Timeout, credential keys, or unknown
    // keys — rejects, as do duplicated keys (including synonym pairs such as
    // Server/Data Source or Database/Initial Catalog supplied twice).
    private static SqlTestConnectionGateResult? ValidateAllowedKeys(string connectionString)
    {
        List<string> keys;
        try
        {
            keys = ParseConnectionStringKeys(connectionString);
        }
        catch (ArgumentException)
        {
            return SqlTestConnectionGateResult.Reject($"{TestConnectionSetting} is not a valid SQL connection setting");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            var group = CanonicalAllowedKeyGroup(key);
            if (group is null)
            {
                return SqlTestConnectionGateResult.Reject($"connection setting key '{key.Trim()}' is not allowed");
            }

            if (!seen.Add(group))
            {
                return SqlTestConnectionGateResult.Reject($"{group} must not be duplicated or conflicting");
            }
        }

        return null;
    }

    private static string? CanonicalAllowedKeyGroup(string rawKey)
    {
        var normalized = rawKey.Trim().ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        return normalized switch
        {
            "server" or "datasource" => "DataSource",
            "database" or "initialcatalog" => "InitialCatalog",
            "integratedsecurity" => "IntegratedSecurity",
            "encrypt" => "Encrypt",
            "trustservercertificate" => "TrustServerCertificate",
            "applicationname" => "ApplicationName",
            _ => null
        };
    }

    private static List<string> ParseConnectionStringKeys(string connectionString)
    {
        var keys = new List<string>();
        var segmentStart = 0;
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var braceDepth = 0;

        for (var i = 0; i <= connectionString.Length; i++)
        {
            var atEnd = i == connectionString.Length;
            var ch = atEnd ? ';' : connectionString[i];

            if (!atEnd)
            {
                if (ch == '\'' && !inDoubleQuote && braceDepth == 0)
                {
                    inSingleQuote = !inSingleQuote;
                }
                else if (ch == '"' && !inSingleQuote && braceDepth == 0)
                {
                    inDoubleQuote = !inDoubleQuote;
                }
                else if (ch == '{' && !inSingleQuote && !inDoubleQuote)
                {
                    braceDepth++;
                }
                else if (ch == '}' && !inSingleQuote && !inDoubleQuote && braceDepth > 0)
                {
                    // SqlClient ends a braced value at the FIRST '}': a doubled "}}" is not an
                    // escape (the trailing brace becomes part of the next key/value and makes
                    // the string malformed for the builder). Counting therefore decrements here
                    // exactly as the builder does; keys after a braced value stay real keys.
                    braceDepth--;
                }
            }

            if (ch != ';' || inSingleQuote || inDoubleQuote || braceDepth > 0)
            {
                continue;
            }

            AddKey(keys, connectionString.AsSpan(segmentStart, i - segmentStart));
            segmentStart = i + 1;
        }

        return keys;
    }

    private static void AddKey(List<string> keys, ReadOnlySpan<char> segment)
    {
        var trimmed = segment.Trim();
        if (trimmed.IsEmpty)
        {
            return;
        }

        var equalsIndex = trimmed.IndexOf('=');
        if (equalsIndex < 0)
        {
            // Let SqlConnectionStringBuilder report malformed segments consistently.
            _ = new DbConnectionStringBuilder { ConnectionString = trimmed.ToString() };
            return;
        }

        var key = trimmed[..equalsIndex].Trim().ToString();
        if (key.Length > 0)
        {
            keys.Add(key);
        }
    }

    private static string? CanonicalizeKey(string key)
    {
        var builder = new SqlConnectionStringBuilder();
        try
        {
            if (!builder.ContainsKey(key))
            {
                return null;
            }

            // Set a harmless value to discover which canonical security key this synonym maps to.
            builder[key] = "True";
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            // Non-boolean keys (e.g. Timeout) cannot accept "True"; they are simply
            // not TLS synonyms and are rejected later by the whitelist in Evaluate.
            return null;
        }

        if (builder.ShouldSerialize("Encrypt"))
        {
            return "Encrypt";
        }

        if (builder.ShouldSerialize("TrustServerCertificate"))
        {
            return "TrustServerCertificate";
        }

        return null;
    }

    private sealed record ExplicitSecuritySettings(
        bool IsValid,
        string Reason,
        bool HasEncrypt,
        bool HasTrustServerCertificate)
    {
        public static ExplicitSecuritySettings Invalid(string reason) =>
            new(false, reason, false, false);
    }
}

internal sealed record SqlTestConnectionGateResult(bool IsAccepted, string? ConnectionString, string Reason)
{
    public static SqlTestConnectionGateResult Accept(string connectionString) =>
        new(true, connectionString, string.Empty);

    public static SqlTestConnectionGateResult Reject(string reason) =>
        new(false, null, reason);
}
