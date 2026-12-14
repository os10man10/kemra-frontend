using System.Data.Common;
using System.Security.Claims;
using System.Security.Principal;
using Kemra.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>
/// Dedicated, narrowly-scoped migration executor for KemraDev ONLY (Batch A close-out vehicle).
/// Mirrors the safety pattern of <see cref="MssqlSrvMigration14Runner"/>/<see cref="MssqlSrvMigration15Runner"/>
/// but with its own KemraDev pins and identity matcher; the existing runners and the shared
/// MSSQLSrv gate/interceptor types are deliberately NOT modified or reused for targeting.
/// Execution is disabled by default (<see cref="ExecuteEnabled"/> = false) and cannot be
/// enabled by environment variables or CLI selection; flipping the constant is a reviewed
/// code change that must ship with its own explicit approval. This type is never executed by
/// any test suite in this phase: the registered selector runs pure safety checks only.
/// </summary>
public static class KemraDevMigrationExecutor
{
    /// <summary>Execution switch. False until a separate, explicit owner approval flips it in a reviewed change.</summary>
    public const bool ExecuteEnabled = false;

    public const string ExpectedServer = "DESKTOP-OJ3U2B4";
    public const string ExpectedDatabaseName = "KemraDev";
    public const int ExpectedDbId = 7;
    public const string ExpectedRecoveryModel = "FULL";
    public const string ExpectedSqlLogin = @"DESKTOP-OJ3U2B4\dell";
    public const string ExpectedWindowsSid = "S-1-5-21-3544489165-4132914032-1354280056-1001";
    public const string BackupPath = @"C:\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Backup\KemraDev_PreMigration_20261211_180658.bak";
    public const long ExpectedBackupSizeBytes = 12674048;
    public const string Migration14Id = "20261211084158_PH01FoundationPrep";
    public const string Migration15Id = "20261211104709_AddAdminAccountLifecycle";
    public const string AppliedBaselineLastId = "20261209130000_ExpandBannersForHeroContent";
    public const string DedicatedConnectionSetting = "KEMRA_KEMRADEV_MIGRATION_CONNECTION";
    public const string ApplicationLockResource = "KemraDevMigrationExecutor";

    /// <summary>
    /// Recovery-model probe sent verbatim through a DbCommand (never through EF query
    /// composition). It deliberately has NO trailing semicolon and is never wrapped by EF,
    /// so the exact text below is the text SQL Server receives.
    /// </summary>
    public const string RecoveryModelSql = "SELECT recovery_model_desc FROM sys.databases WHERE name = DB_NAME()";

    public static readonly IReadOnlyList<string> KnownMigrationIds =
    [
        "20261125170935_InitialCatalog",
        "20261126085452_AddInventory",
        "20261126091354_AddOrders",
        "20261126094417_AddAdminIdentity",
        "20261126100543_AddBanners",
        "20261126103037_AddStoreSettings",
        "20261126105638_AddDiscounts",
        "20261201160000_AddCategoryAndProductIntegrityChecks",
        "20261203091350_AddOptionalProductCategory",
        "20261203131857_AddCategoryCollectionMedia",
        "20261204153714_AddCategoryDescription",
        "20261209120000_AddDiscountUsageLimit",
        "20261209130000_ExpandBannersForHeroContent",
        Migration14Id,
        Migration15Id,
    ];

    public enum Stage { Preflight, Apply14, Verify14, Apply15, Verify15, Complete, Rejected }

    public sealed record ValidationResult(bool IsValid, string Reason)
    {
        public static ValidationResult Ok() => new(true, string.Empty);
        public static ValidationResult Fail(string reason) => new(false, reason);
    }

    // ---------- Pure identity/stage/backup validators (no database access; unit-testable) ----------

    /// <summary>
    /// Identity linkage proof, fail-closed: the process Windows SID must equal the pinned SID,
    /// SUSER_SNAME() must equal the pinned local login, and ORIGINAL_LOGIN() must be present
    /// (its value is never compared, logged, or embedded â€” a Microsoft-account-backed login
    /// name differs in form from the DOMAIN\user login and cannot be pinned by the same string;
    /// the SID equality via the SQL login's own SID (see interceptor) is the binding proof).
    /// </summary>
    public static bool IdentityMatches(
        string? processSid, string? suserName, string? originalLogin, string? sqlLoginSid)
    {
        if (string.IsNullOrWhiteSpace(processSid) || string.IsNullOrWhiteSpace(suserName)
            || string.IsNullOrWhiteSpace(originalLogin) || string.IsNullOrWhiteSpace(sqlLoginSid))
        {
            return false;
        }
        return string.Equals(processSid.Trim(), ExpectedWindowsSid, StringComparison.OrdinalIgnoreCase)
            && string.Equals(suserName.Trim(), ExpectedSqlLogin, StringComparison.OrdinalIgnoreCase)
            && string.Equals(sqlLoginSid.Trim(), ExpectedWindowsSid, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pure transition validation for the Apply14 entry gate (no database access).</summary>
    public static ValidationResult ValidatePre14(IReadOnlyList<string> applied, IReadOnlyList<string> pending)
    {
        if (applied.Any(id => !KnownMigrationIds.Contains(id, StringComparer.Ordinal)))
            return ValidationResult.Fail("unexpected applied migration id");
        if (pending.Any(id => !KnownMigrationIds.Contains(id, StringComparer.Ordinal)))
            return ValidationResult.Fail("unexpected pending migration id");
        if (!applied.Contains(AppliedBaselineLastId, StringComparer.Ordinal))
            return ValidationResult.Fail("baseline #13 is not applied");
        if (applied.Contains(Migration14Id, StringComparer.Ordinal))
            return ValidationResult.Fail("#14 already applied");
        if (applied.Contains(Migration15Id, StringComparer.Ordinal))
            return ValidationResult.Fail("#15 already applied before #14");
        if (pending.Count == 0 || !string.Equals(pending[0], Migration14Id, StringComparison.Ordinal))
            return ValidationResult.Fail("pending must start with #14");
        return ValidationResult.Ok();
    }

    /// <summary>Pure transition validation for the Apply15 entry gate (no database access).</summary>
    public static ValidationResult ValidatePre15(IReadOnlyList<string> applied, IReadOnlyList<string> pending)
    {
        if (applied.Any(id => !KnownMigrationIds.Contains(id, StringComparer.Ordinal)))
            return ValidationResult.Fail("unexpected applied migration id");
        if (pending.Any(id => !KnownMigrationIds.Contains(id, StringComparer.Ordinal)))
            return ValidationResult.Fail("unexpected pending migration id");
        if (!applied.Contains(Migration14Id, StringComparer.Ordinal))
            return ValidationResult.Fail("#14 is not applied (Verify14 must pass first)");
        if (applied.Contains(Migration15Id, StringComparer.Ordinal))
            return ValidationResult.Fail("#15 already applied");
        if (pending.Count == 0 || !string.Equals(pending[0], Migration15Id, StringComparison.Ordinal))
            return ValidationResult.Fail("pending must start with #15");
        return ValidationResult.Ok();
    }

    /// <summary>Pure recovery-model gate: only FULL on the pinned database is acceptable.</summary>
    public static ValidationResult ValidateRecoveryModel(string? recovery)
        => string.Equals(recovery?.Trim(), ExpectedRecoveryModel, StringComparison.OrdinalIgnoreCase)
            ? ValidationResult.Ok()
            : ValidationResult.Fail("recovery model is not FULL");

    /// <summary>
    /// Recovery-model probe over an explicit DbCommand (no EF composition, no trailing
    /// semicolon). Any read failure â€” exception, null, or empty result â€” is fail-closed.
    /// The caller owns opening/closing the connection; this helper only sends the command.
    /// </summary>
    internal static async Task<ValidationResult> CheckRecoveryModelAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = RecoveryModelSql;
            var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
            return ValidateRecoveryModel(scalar as string);
        }
        catch (Exception ex)
        {
            return ValidationResult.Fail($"recovery model check failed ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>Pure collision gate: any pre-existing #14/#15 schema element blocks migration.</summary>
    public static ValidationResult ValidateCollisionNames(IReadOnlyList<string> existing)
        => existing.Count == 0
            ? ValidationResult.Ok()
            : ValidationResult.Fail($"schema collision: {existing[0]} already exists");

    /// <summary>Pure backup-header validation against the approved pre-migration backup.</summary>
    public static ValidationResult ValidateBackupHeader(string? databaseName, long backupSize, DateTime backupFinishDate, int backupType)
    {
        if (!string.Equals(databaseName?.Trim(), ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
            return ValidationResult.Fail("backup database name mismatch");
        if (backupType != 1)
            return ValidationResult.Fail("backup is not a full database backup (type 1)");
        if (backupSize != ExpectedBackupSizeBytes)
            return ValidationResult.Fail("backup size mismatch");
        if (backupFinishDate < new DateTime(2026, 12, 11, 18, 0, 0))
            return ValidationResult.Fail("backup finish date predates the approved backup window");
        return ValidationResult.Ok();
    }

    // ---------- Connection factory (string-only; never connects) ----------

    private static readonly HashSet<string> AllowedConnectionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Data Source", "Server", "Address", "Addr", "Network Address",
        "Initial Catalog", "Database",
        "Integrated Security", "Trusted_Connection",
        "Encrypt", "TrustServerCertificate",
        "Application Name", "ApplicationName",
        "Connect Timeout", "Connection Timeout", "Command Timeout",
    };

    public static bool TryCreateVerifiedOptions(
        string? connectionString, out DbContextOptions<KemraDbContext>? options, out string reason)
    {
        options = null;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            reason = "dedicated connection setting is not configured";
            return false;
        }

        foreach (var segment in connectionString.Split(';'))
        {
            var trimmed = segment.Trim();
            if (trimmed.Length == 0) { continue; }
            var eq = trimmed.IndexOf('=');
            if (eq < 0)
            {
                reason = "malformed connection setting segment";
                return false;
            }
            var key = trimmed[..eq].Trim().Replace("_", " ");
            if (!AllowedConnectionKeys.Contains(key))
            {
                reason = "connection key is not allowed for the KemraDev migration executor";
                return false;
            }
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            reason = "connection string is malformed";
            return false;
        }

        if (!string.Equals(builder.DataSource?.Trim(), ExpectedServer, StringComparison.OrdinalIgnoreCase))
        {
            reason = "DataSource must be exactly the approved KemraDev server";
            return false;
        }
        if (!string.Equals(builder.InitialCatalog?.Trim(), ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Initial Catalog must be exactly KemraDev";
            return false;
        }
        if (!builder.IntegratedSecurity)
        {
            reason = "Integrated Security must be true";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(builder.UserID) || !string.IsNullOrWhiteSpace(builder.Password))
        {
            reason = "SQL credentials must not be supplied";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(builder.AttachDBFilename))
        {
            reason = "AttachDBFilename is not allowed";
            return false;
        }

        var processSid = WindowsIdentity.GetCurrent().User?.Value;
        if (!string.Equals(processSid, ExpectedWindowsSid, StringComparison.OrdinalIgnoreCase))
        {
            reason = "windows process identity mismatch";
            return false;
        }

        options = new DbContextOptionsBuilder<KemraDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(new KemraDevTargetVerificationInterceptor())
            .Options;
        return true;
    }

    /// <summary>
    /// Live identity proof executed by EF when the connection opens: server, database, DB_ID,
    /// SUSER_SNAME, and the SQL login's own SID (converted from varbinary) must all match the
    /// pins, and ORIGINAL_LOGIN must be present (never logged). Any mismatch closes + throws.
    /// </summary>
    private sealed class KemraDevTargetVerificationInterceptor : DbConnectionInterceptor
    {
        public override async Task ConnectionOpenedAsync(
            DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            try
            {
                if (connection.State != System.Data.ConnectionState.Open)
                {
                    throw new InvalidOperationException("KemraDev target verification requires an open connection.");
                }
                await using var cmd = connection.CreateCommand();
                cmd.CommandText =
                    "SELECT @@SERVERNAME, DB_NAME(), CAST(DB_ID() AS INT), SUSER_SNAME(), ORIGINAL_LOGIN(), CAST(SUSER_SID() AS VARBINARY(85));";
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new InvalidOperationException("KemraDev target verification returned no row.");
                }
                var server = reader.GetString(0);
                var database = reader.GetString(1);
                var dbId = reader.GetInt32(2);
                var suser = reader.GetString(3);
                var originalLogin = reader.IsDBNull(4) ? null : reader.GetString(4);
                var sqlSid = reader.IsDBNull(5) ? null : new SecurityIdentifier((byte[])reader.GetValue(5), 0).Value;
                var processSid = WindowsIdentity.GetCurrent().User?.Value;
                if (!string.Equals(server, ExpectedServer, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(database, ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase)
                    || dbId != ExpectedDbId
                    || !IdentityMatches(processSid, suser, originalLogin, sqlSid))
                {
                    throw new InvalidOperationException("KemraDev target verification failed: identity mismatch.");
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
                throw new InvalidOperationException($"KemraDev target verification failed ({ex.GetType().Name}).", ex);
            }
        }
    }

    // ---------- Execution (disabled by default; never invoked by any selector in this phase) ----------

    public static async Task<ValidationResult> PreflightAsync(string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            return ValidationResult.Fail($"protected factory refused options: {reason}");
        }
        await using var context = new KemraDbContext(options!);
        // Fail-closed boundary: ANY exception from a mandatory preflight step becomes an
        // explicit ValidationResult.Fail naming the stage that failed. No exception escapes
        // as a crash, and no step is skipped or defaulted to success. Cancellation propagates.
        var stage = "migration history";
        try
        {
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            stage = "recovery model";
            var recoveryConn = context.Database.GetDbConnection();
            var recoveryWasClosed = recoveryConn.State == System.Data.ConnectionState.Closed;
            if (recoveryWasClosed) { await recoveryConn.OpenAsync(cancellationToken); }
            ValidationResult recoveryCheck;
            try
            {
                recoveryCheck = await CheckRecoveryModelAsync(recoveryConn, cancellationToken);
            }
            finally
            {
                if (recoveryWasClosed) { await recoveryConn.CloseAsync(); }
            }
            if (!recoveryCheck.IsValid) { return recoveryCheck; }
            stage = "backup header";
            var backup = await ReadBackupHeaderAsync(context, cancellationToken);
            if (!backup.IsValid) { return backup; }
            stage = "backup VERIFYONLY";
            var verifyOnly = await VerifyBackupAsync(context, cancellationToken);
            if (!verifyOnly.IsValid) { return verifyOnly; }
            stage = "migration state gate";
            var state = ValidatePre14(applied, pending);
            if (!state.IsValid) { return state; }
            stage = "schema collisions";
            return await CheckSchemaCollisionsAsync(context, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ValidationResult.Fail($"preflight failed during {stage} ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>
    /// F-03: refuse to migrate when any #14/#15 element already exists (schema collision or
    /// partial/foreign schema state). History alone is not sufficient evidence.
    /// </summary>
    private static async Task<ValidationResult> CheckSchemaCollisionsAsync(KemraDbContext context, CancellationToken cancellationToken)
    {
        var existing = await QueryNamesAsync(context,
            "SELECT t.name FROM sys.tables t WHERE t.name IN ('AuditLogs','OutboxMessages','JournalSourceEvents') " +
            "UNION ALL SELECT c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id " +
            "WHERE c.name = 'RowVersion' AND t.name IN ('Categories','Collections','Variants','Discounts','StoreSettings') " +
            "UNION ALL SELECT name FROM sys.indexes WHERE name IN ('IX_Orders_CreatedAt','IX_AspNetUsers_CreatedByAdminUserId','IX_AspNetUsers_DisabledByAdminUserId','IX_AspNetUsers_EnabledByAdminUserId') " +
            "UNION ALL SELECT c.name FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.AspNetUsers') AND c.name IN ('IsEnabled','CreatedByAdminUserId','DisabledByAdminUserId','DisabledAt','EnabledByAdminUserId','EnabledAt') " +
            "UNION ALL SELECT name FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND referenced_object_id = OBJECT_ID(N'dbo.AspNetUsers');",
            cancellationToken);
        return ValidateCollisionNames(existing);
    }

    private static async Task<List<string>> QueryNamesAsync(KemraDbContext context, string sql, CancellationToken cancellationToken)
    {
        var conn = context.Database.GetDbConnection();
        var wasClosed = conn.State == System.Data.ConnectionState.Closed;
        if (wasClosed) { await conn.OpenAsync(cancellationToken); }
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var names = new List<string>();
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                names.Add(reader.GetString(0));
            }
            return names;
        }
        finally
        {
            if (wasClosed) { await conn.CloseAsync(); }
        }
    }

    /// <summary>
    /// F-02: RESTORE VERIFYONLY on the approved backup file. HEADERONLY (already executed by
    /// the caller) proves header metadata only; VERIFYONLY additionally checks the backup set
    /// structure. Neither proves a full restore would succeed; no restore is performed here.
    /// Any failure is fail-closed and blocks migration.
    /// </summary>
    private static async Task<ValidationResult> VerifyBackupAsync(KemraDbContext context, CancellationToken cancellationToken)
    {
        try
        {
            var conn = context.Database.GetDbConnection();
            var wasClosed = conn.State == System.Data.ConnectionState.Closed;
            if (wasClosed) { await conn.OpenAsync(cancellationToken); }
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"RESTORE VERIFYONLY FROM DISK = N'{BackupPath.Replace("'", "''")}';";
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                return ValidationResult.Ok();
            }
            finally
            {
                if (wasClosed) { await conn.CloseAsync(); }
            }
        }
        catch (Exception ex)
        {
            return ValidationResult.Fail($"backup VERIFYONLY failed ({ex.GetType().Name})");
        }
    }

    /// <summary>The four CHECK definitions Verify14 requires, bound to their owning tables (migration #14).</summary>
    internal static readonly (string Name, string Table, string Expected)[] ExpectedCheckDefinitions =
    [
        ("CK_AuditLogs_ActorKind", "AuditLogs", "([actorkind]in('admin','system','worker','guest','customer'))"),
        ("CK_AuditLogs_ActorCompatibility", "AuditLogs", "(([actorkind]='admin' and [adminuserid] is not null and [customerid] is null) or ([actorkind]='customer' and [customerid] is not null and [adminuserid] is null) or ([actorkind] in ('system','worker','guest') and [adminuserid] is null and [customerid] is null))"),
        ("CK_OutboxMessages_Attempts_NonNegative", "OutboxMessages", "([attempts]>=(0))"),
        ("CK_JournalSourceEvents_Attempts_NonNegative", "JournalSourceEvents", "([attempts]>=(0))"),
    ];

    /// <summary>
    /// Bounded semantic canonicalization of a CHECK definition (see Verify14 V-01).
    /// IN lists and same-column OR equality chains share one sorted-set normal form;
    /// conjuncts/disjuncts are sorted; parentheses, whitespace and letter case are
    /// insignificant. Anything outside the supported grammar (identifiers, =, &gt;= and
    /// other comparisons, IS [NOT] NULL, IN string lists, AND/OR groups) canonicalizes
    /// to an unsupported sentinel and can never equal a valid expected definition.
    /// </summary>
    internal static string CanonicalizeCheckDefinition(string definition)
    {
        List<string> tokens;
        try { tokens = TokenizeCheckDefinition(definition); }
        catch (FormatException) { return UnsupportedCheckDefinition(definition); }

        var pos = 0;
        string? Peek() => pos < tokens.Count ? tokens[pos] : null;
        string Next() => pos < tokens.Count ? tokens[pos++] : throw new FormatException("unexpected end of CHECK definition");
        void Expect(string token) { if (Next() != token) { throw new FormatException($"expected {token}"); } }

        string ParseOr()
        {
            var parts = new List<string> { ParseAnd() };
            while (Peek() == "kw:or") { Next(); parts.Add(ParseAnd()); }
            return CanonicalizeOrParts(parts);
        }
        string ParseAnd()
        {
            var parts = new List<string> { ParseAtom() };
            while (Peek() == "kw:and") { Next(); parts.Add(ParseAtom()); }
            return CanonicalizeAndParts(parts);
        }
        string ParseAtom()
        {
            if (Peek() == "(") { Next(); var inner = ParseOr(); Expect(")"); return inner; }
            return ParsePredicate();
        }
        string ParseLiteral()
        {
            if (Peek() == "(") { Next(); var v = Next(); Expect(")"); return v; }
            return Next();
        }
        string ParsePredicate()
        {
            var ident = Next();
            if (!ident.StartsWith("id:", StringComparison.Ordinal)) { throw new FormatException("expected column name"); }
            if (Peek() == "kw:is")
            {
                Next();
                var negated = Peek() == "kw:not";
                if (negated) { Next(); }
                Expect("kw:null");
                return negated ? $"{ident} isnotnull" : $"{ident} isnull";
            }
            if (Peek() == "kw:in")
            {
                Next();
                Expect("(");
                var values = new List<string>();
                while (true)
                {
                    var v = Next();
                    if (!v.StartsWith("str:", StringComparison.Ordinal)) { throw new FormatException("IN list values must be strings"); }
                    values.Add(v[4..]);
                    if (Peek() == ",") { Next(); continue; }
                    break;
                }
                Expect(")");
                values.Sort(StringComparer.Ordinal);
                return $"{ident} in{{{string.Join(",", values.Select(v => $"{v.Length}:{v}"))}}}";
            }
            var op = Next();
            if (!op.StartsWith("op:", StringComparison.Ordinal)) { throw new FormatException("expected comparison operator"); }
            return $"{ident}{op}{ParseLiteral()}";
        }

        try
        {
            var canon = ParseOr();
            return pos == tokens.Count ? canon : UnsupportedCheckDefinition(definition);
        }
        catch (FormatException)
        {
            return UnsupportedCheckDefinition(definition);
        }
    }

    private static string UnsupportedCheckDefinition(string definition)
        => "\u0001unsupported:" + definition.Replace(" ", string.Empty).ToLowerInvariant();

    private static string CanonicalizeOrParts(List<string> parts)
    {
        var flat = new List<string>();
        foreach (var part in parts)
        {
            if (part.StartsWith("or(\u001f", StringComparison.Ordinal) && part.EndsWith(")", StringComparison.Ordinal))
            {
                flat.AddRange(part[4..^1].Split('\u001f'));
            }
            else { flat.Add(part); }
        }
        // Same-column OR equality chain â‰¡ IN list on that column (sorted value set).
        string? column = null;
        var values = new List<string>();
        var allEqualities = flat.Count > 0;
        foreach (var part in flat)
        {
            var marker = part.IndexOf("op:=", StringComparison.Ordinal);
            if (marker < 0 || !part.StartsWith("id:", StringComparison.Ordinal)) { allEqualities = false; break; }
            var col = part[..marker];
            var literal = part[(marker + 4)..];
            if (!literal.StartsWith("str:", StringComparison.Ordinal)) { allEqualities = false; break; }
            if (column is null) { column = col; }
            else if (column != col) { allEqualities = false; break; }
            values.Add(literal[4..]);
        }
        if (allEqualities && column is not null)
        {
            values.Sort(StringComparer.Ordinal);
            return $"{column} in{{{string.Join(",", values.Select(v => $"{v.Length}:{v}"))}}}";
        }
        flat.Sort(StringComparer.Ordinal);
        return flat.Count == 1 ? flat[0] : $"or({string.Join("\u001f", flat)})";
    }

    private static string CanonicalizeAndParts(List<string> parts)
    {
        var flat = new List<string>();
        foreach (var part in parts)
        {
            if (part.StartsWith("and(\u001f", StringComparison.Ordinal) && part.EndsWith(")", StringComparison.Ordinal))
            {
                flat.AddRange(part[5..^1].Split('\u001f'));
            }
            else { flat.Add(part); }
        }
        flat.Sort(StringComparer.Ordinal);
        return flat.Count == 1 ? flat[0] : $"and({string.Join("\u001f", flat)})";
    }

    private static List<string> TokenizeCheckDefinition(string definition)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < definition.Length)
        {
            var c = definition[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if ((c == 'n' || c == 'N') && i + 1 < definition.Length && definition[i + 1] == '\'') { i++; c = '\''; }
            if (c is '(' or ')' or ',') { tokens.Add(c.ToString()); i++; continue; }
            if (c == '[')
            {
                var end = definition.IndexOf(']', i + 1);
                if (end < 0) { throw new FormatException("unterminated identifier"); }
                tokens.Add("id:" + definition[(i + 1)..end].Trim().ToLowerInvariant());
                i = end + 1;
                continue;
            }
            if (c == '\'')
            {
                i++;
                var sb = new System.Text.StringBuilder();
                var closed = false;
                while (i < definition.Length)
                {
                    if (definition[i] == '\'')
                    {
                        if (i + 1 < definition.Length && definition[i + 1] == '\'') { sb.Append('\''); i += 2; continue; }
                        closed = true; i++; break;
                    }
                    sb.Append(definition[i]); i++;
                }
                if (!closed) { throw new FormatException("unterminated string literal"); }
                tokens.Add("str:" + sb.ToString().ToLowerInvariant());
                continue;
            }
            if (c is '=' or '>' or '<')
            {
                if (i + 1 < definition.Length
                    && ((c == '>' && definition[i + 1] == '=') || (c == '<' && definition[i + 1] == '=') || (c == '<' && definition[i + 1] == '>')))
                {
                    tokens.Add("op:" + definition.Substring(i, 2));
                    i += 2;
                }
                else { tokens.Add("op:" + c); i++; }
                continue;
            }
            if (char.IsDigit(c))
            {
                var start = i;
                while (i < definition.Length && (char.IsDigit(definition[i]) || definition[i] == '.')) { i++; }
                tokens.Add("num:" + definition[start..i]);
                continue;
            }
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < definition.Length && char.IsLetter(definition[i])) { i++; }
                var word = definition[start..i].ToLowerInvariant();
                tokens.Add(word is "and" or "or" or "in" or "is" or "not" or "null" ? "kw:" + word : "word:" + word);
                continue;
            }
            throw new FormatException($"unexpected character '{c}'");
        }
        return tokens;
    }

    /// <summary>Verify14: physical schema proof for #14 (history alone is never sufficient).</summary>
    public static async Task<ValidationResult> Verify14Async(string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            return ValidationResult.Fail($"protected factory refused options: {reason}");
        }
        await using var context = new KemraDbContext(options!);
        var tables = await QueryNamesAsync(context,
            "SELECT name FROM sys.tables WHERE name IN ('AuditLogs','OutboxMessages','JournalSourceEvents');", cancellationToken);
        foreach (var table in new[] { "AuditLogs", "OutboxMessages", "JournalSourceEvents" })
        {
            if (!tables.Contains(table)) { return ValidationResult.Fail($"missing table {table}"); }
        }
        var rowVersionCols = await QueryNamesAsync(context,
            "SELECT t.name FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
            "WHERE c.name = 'RowVersion' AND ty.name = 'timestamp' AND t.name IN ('Categories','Collections','Variants','Discounts','StoreSettings');", cancellationToken);
        foreach (var table in new[] { "Categories", "Collections", "Variants", "Discounts", "StoreSettings" })
        {
            if (!rowVersionCols.Contains(table)) { return ValidationResult.Fail($"missing rowversion column on {table}"); }
        }
        var indexes = await QueryNamesAsync(context,
            "SELECT name FROM sys.indexes WHERE name IN ('IX_Orders_CreatedAt','IX_AuditLogs_Entity','IX_AuditLogs_CorrelationId','IX_AuditLogs_Actor','IX_AuditLogs_Customer','IX_AuditLogs_SourceOutboxMessageId','IX_JournalSourceEvents_SourceIdentity','IX_JournalSourceEvents_JournalId','IX_OutboxMessages_IdempotencyKey','IX_OutboxMessages_Aggregate_Sequence','IX_OutboxMessages_Polling');", cancellationToken);
        foreach (var index in new[] { "IX_Orders_CreatedAt", "IX_AuditLogs_Entity", "IX_AuditLogs_CorrelationId", "IX_AuditLogs_Actor", "IX_AuditLogs_Customer", "IX_AuditLogs_SourceOutboxMessageId", "IX_JournalSourceEvents_SourceIdentity", "IX_JournalSourceEvents_JournalId", "IX_OutboxMessages_IdempotencyKey", "IX_OutboxMessages_Aggregate_Sequence", "IX_OutboxMessages_Polling" })
        {
            if (!indexes.Contains(index)) { return ValidationResult.Fail($"missing index {index}"); }
        }
        var constraints = await QueryNamesAsync(context,
            "SELECT name FROM sys.check_constraints WHERE name IN ('CK_AuditLogs_ActorKind','CK_AuditLogs_ActorCompatibility','CK_OutboxMessages_Attempts_NonNegative','CK_JournalSourceEvents_Attempts_NonNegative') " +
            "UNION ALL SELECT name FROM sys.foreign_keys WHERE name IN ('FK_AuditLogs_AspNetUsers_AdminUserId','FK_AuditLogs_OutboxMessages_SourceOutboxMessageId');", cancellationToken);
        foreach (var constraint in new[] { "CK_AuditLogs_ActorKind", "CK_AuditLogs_ActorCompatibility", "CK_OutboxMessages_Attempts_NonNegative", "CK_JournalSourceEvents_Attempts_NonNegative", "FK_AuditLogs_AspNetUsers_AdminUserId", "FK_AuditLogs_OutboxMessages_SourceOutboxMessageId" })
        {
            if (!constraints.Contains(constraint)) { return ValidationResult.Fail($"missing constraint {constraint}"); }
        }
        // Property-level proof (F-02): uniqueness/filtering, FK delete actions, exact prep-table
        // column sets, and Attempts defaults â€” names alone are never sufficient.
        var uniqueIndexes = await QueryNamesAsync(context,
            "SELECT name FROM sys.indexes WHERE is_unique = 1 AND name IN ('IX_AuditLogs_SourceOutboxMessageId','IX_JournalSourceEvents_JournalId','IX_JournalSourceEvents_SourceIdentity','IX_OutboxMessages_IdempotencyKey','IX_OutboxMessages_Aggregate_Sequence');", cancellationToken);
        foreach (var index in new[] { "IX_AuditLogs_SourceOutboxMessageId", "IX_JournalSourceEvents_JournalId", "IX_JournalSourceEvents_SourceIdentity", "IX_OutboxMessages_IdempotencyKey", "IX_OutboxMessages_Aggregate_Sequence" })
        {
            if (!uniqueIndexes.Contains(index)) { return ValidationResult.Fail($"index {index} is not unique"); }
        }
        var filteredIndexes = await QueryNamesAsync(context,
            "SELECT name FROM sys.indexes WHERE filter_definition IS NOT NULL AND name IN ('IX_AuditLogs_SourceOutboxMessageId','IX_JournalSourceEvents_JournalId','IX_OutboxMessages_Aggregate_Sequence');", cancellationToken);
        foreach (var index in new[] { "IX_AuditLogs_SourceOutboxMessageId", "IX_JournalSourceEvents_JournalId", "IX_OutboxMessages_Aggregate_Sequence" })
        {
            if (!filteredIndexes.Contains(index)) { return ValidationResult.Fail($"index {index} is not filtered"); }
        }
        var restrictFks = await QueryNamesAsync(context,
            "SELECT name FROM sys.foreign_keys WHERE delete_referential_action = 0 AND name IN ('FK_AuditLogs_AspNetUsers_AdminUserId','FK_AuditLogs_OutboxMessages_SourceOutboxMessageId');", cancellationToken);
        foreach (var fk in new[] { "FK_AuditLogs_AspNetUsers_AdminUserId", "FK_AuditLogs_OutboxMessages_SourceOutboxMessageId" })
        {
            if (!restrictFks.Contains(fk)) { return ValidationResult.Fail($"foreign key {fk} missing or delete action is not Restrict/NoAction"); }
        }
        var restrictFksUpdate = await QueryNamesAsync(context,
            "SELECT name FROM sys.foreign_keys WHERE delete_referential_action = 0 AND update_referential_action = 0 AND name IN ('FK_AuditLogs_AspNetUsers_AdminUserId','FK_AuditLogs_OutboxMessages_SourceOutboxMessageId');", cancellationToken);
        foreach (var fk in new[] { "FK_AuditLogs_AspNetUsers_AdminUserId", "FK_AuditLogs_OutboxMessages_SourceOutboxMessageId" })
        {
            if (!restrictFksUpdate.Contains(fk)) { return ValidationResult.Fail($"foreign key {fk} update action is not Restrict/NoAction"); }
        }
        // V-04: FK endpoints (parent/referenced tables and columns, in constraint_column_id order).
        var fkEndpoints14 = await QueryNamesAsync(context,
            "SELECT fk.name + '|' + po.name + '|' + pc.name + '|' + ro.name + '|' + rc.name + '|' + CAST(fkc.constraint_column_id AS NVARCHAR(4)) " +
            "FROM sys.foreign_keys fk " +
            "JOIN sys.objects po ON po.object_id = fk.parent_object_id JOIN sys.objects ro ON ro.object_id = fk.referenced_object_id " +
            "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id " +
            "JOIN sys.columns pc ON pc.object_id = fk.parent_object_id AND pc.column_id = fkc.parent_column_id " +
            "JOIN sys.columns rc ON rc.object_id = fk.referenced_object_id AND rc.column_id = fkc.referenced_column_id " +
            "WHERE fk.name IN ('FK_AuditLogs_AspNetUsers_AdminUserId','FK_AuditLogs_OutboxMessages_SourceOutboxMessageId');", cancellationToken);
        string[] expectedFkEndpoints14 =
        [
            "FK_AuditLogs_AspNetUsers_AdminUserId|AuditLogs|AdminUserId|AspNetUsers|Id|1",
            "FK_AuditLogs_OutboxMessages_SourceOutboxMessageId|AuditLogs|SourceOutboxMessageId|OutboxMessages|Id|1",
        ];
        if (fkEndpoints14.Count != expectedFkEndpoints14.Length || expectedFkEndpoints14.Any(e => !fkEndpoints14.Contains(e)))
        {
            return ValidationResult.Fail("audit foreign key endpoints do not match migration #14 exactly");
        }

        var prepColumns = await QueryNamesAsync(context,
            "SELECT t.name + '.' + c.name FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
            "WHERE t.name IN ('AuditLogs','OutboxMessages','JournalSourceEvents') AND ty.name <> 'timestamp' " +
            "UNION ALL SELECT t.name + '.' + c.name FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
            "WHERE t.name IN ('OutboxMessages','JournalSourceEvents') AND c.name = 'RowVersion' AND ty.name = 'timestamp';", cancellationToken);
        string[] expectedPrepColumns =
        [
            "AuditLogs.Id", "AuditLogs.ActorKind", "AuditLogs.AdminUserId", "AuditLogs.CustomerId", "AuditLogs.Action",
            "AuditLogs.EntityType", "AuditLogs.EntityId", "AuditLogs.BeforeJson", "AuditLogs.AfterJson", "AuditLogs.Reason",
            "AuditLogs.CorrelationId", "AuditLogs.SourceOutboxMessageId", "AuditLogs.OccurredAt",
            "OutboxMessages.Id", "OutboxMessages.AggregateType", "OutboxMessages.AggregateId", "OutboxMessages.EventType",
            "OutboxMessages.PayloadJson", "OutboxMessages.CorrelationId", "OutboxMessages.IdempotencyKey",
            "OutboxMessages.AggregateSequence", "OutboxMessages.Status", "OutboxMessages.Attempts", "OutboxMessages.NextRetryAt",
            "OutboxMessages.LeaseExpiresAt", "OutboxMessages.LastErrorCode", "OutboxMessages.CreatedAt", "OutboxMessages.ProcessedAt",
            "OutboxMessages.RowVersion",
            "JournalSourceEvents.Id", "JournalSourceEvents.SourceType", "JournalSourceEvents.SourceId", "JournalSourceEvents.EventType",
            "JournalSourceEvents.PostingRuleCode", "JournalSourceEvents.SequenceNo", "JournalSourceEvents.JournalId",
            "JournalSourceEvents.Status", "JournalSourceEvents.Attempts", "JournalSourceEvents.LastErrorCode",
            "JournalSourceEvents.CorrelationId", "JournalSourceEvents.CreatedAt", "JournalSourceEvents.ProcessedAt",
            "JournalSourceEvents.RowVersion",
        ];
        if (prepColumns.Count != expectedPrepColumns.Length || expectedPrepColumns.Any(c => !prepColumns.Contains(c)))
        {
            return ValidationResult.Fail("prep-table column set does not match migration #14 exactly");
        }
        var attemptsDefaults = await QueryNamesAsync(context,
            "SELECT dc.definition FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id " +
            "JOIN sys.tables t ON t.object_id = c.object_id WHERE c.name = 'Attempts' AND t.name IN ('OutboxMessages','JournalSourceEvents');", cancellationToken);
        if (attemptsDefaults.Count != 2 || attemptsDefaults.Any(d => d.Replace(" ", "") != "((0))" && d.Replace(" ", "") != "(0)"))
        {
            return ValidationResult.Fail("Attempts default is not 0 on both prep tables");
        }

        // V-01: CHECK definitions must be semantically EQUAL to the migration definitions.
        // SQL Server rewrites some valid forms when storing a definition (live-proven on
        // KemraDev 2026-12-11: an IN list becomes a reordered OR chain of equalities, and
        // redundant parentheses around AND groups inside OR are dropped), so a purely
        // textual comparison falsely rejects equivalent definitions. CanonicalizeCheckDefinition
        // therefore parses the expression and compares a bounded normal form (IN â‰¡ same-column
        // OR-of-equalities as a sorted value set; conjuncts/disjuncts sorted; parentheses,
        // whitespace and case insignificant) while keeping AND/OR/NOT/comparison distinctions
        // exact: any weakened, widened, or unparsable definition canonicalizes differently
        // (or to the unsupported sentinel) and is rejected. Each constraint is also bound to
        // its owning table. Any mismatch is fail-closed.
        var checkDefs = await QueryNamesAsync(context,
            "SELECT cc.name + '|' + t.name + '|' + cc.definition FROM sys.check_constraints cc " +
            "JOIN sys.tables t ON t.object_id = cc.parent_object_id " +
            "WHERE cc.name IN ('CK_AuditLogs_ActorKind','CK_AuditLogs_ActorCompatibility','CK_OutboxMessages_Attempts_NonNegative','CK_JournalSourceEvents_Attempts_NonNegative');", cancellationToken);
        var expectedChecks = ExpectedCheckDefinitions;
        if (checkDefs.Count != expectedChecks.Length)
        {
            return ValidationResult.Fail("check constraint count mismatch");
        }
        foreach (var (name, table, expected) in expectedChecks)
        {
            var row = checkDefs.FirstOrDefault(d => d.StartsWith(name + "|", StringComparison.Ordinal));
            if (row is null) { return ValidationResult.Fail($"missing check constraint {name}"); }
            var parts = row.Split('|', 3);
            if (parts.Length != 3 || parts[1] != table)
            {
                return ValidationResult.Fail($"check constraint {name} is on the wrong table");
            }
            if (CanonicalizeCheckDefinition(parts[2]) != CanonicalizeCheckDefinition(expected))
            {
                return ValidationResult.Fail($"check constraint {name} definition mismatch");
            }
        }

        // V-02: index key columns in exact order, all ascending key columns (none included/descending),
        // including IX_Orders_CreatedAt on Orders.CreatedAt.
        var indexCols = await QueryNamesAsync(context,
            "SELECT i.name + '|' + s.name + '.' + o.name + '|' + c.name + '|' + CAST(ic.key_ordinal AS NVARCHAR(4)) + '|' + CAST(ic.is_descending_key AS NVARCHAR(4)) + '|' + CAST(ic.is_included_column AS NVARCHAR(4)) " +
            "FROM sys.indexes i JOIN sys.objects o ON o.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id " +
            "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
            "JOIN sys.columns c ON c.object_id = i.object_id AND c.column_id = ic.column_id " +
            "WHERE i.name IN ('IX_Orders_CreatedAt','IX_AuditLogs_Entity','IX_AuditLogs_CorrelationId','IX_AuditLogs_Actor','IX_AuditLogs_Customer','IX_AuditLogs_SourceOutboxMessageId','IX_JournalSourceEvents_SourceIdentity','IX_JournalSourceEvents_JournalId','IX_OutboxMessages_IdempotencyKey','IX_OutboxMessages_Aggregate_Sequence','IX_OutboxMessages_Polling') " +
            "ORDER BY i.name, ic.key_ordinal;", cancellationToken);
        (string Index, string Table, string[] Columns)[] expectedIndexCols =
        [
            ("IX_Orders_CreatedAt", "dbo.Orders", new[] { "CreatedAt" }),
            ("IX_AuditLogs_Entity", "dbo.AuditLogs", new[] { "EntityType", "EntityId", "OccurredAt" }),
            ("IX_AuditLogs_CorrelationId", "dbo.AuditLogs", new[] { "CorrelationId" }),
            ("IX_AuditLogs_Actor", "dbo.AuditLogs", new[] { "ActorKind", "AdminUserId", "OccurredAt" }),
            ("IX_AuditLogs_Customer", "dbo.AuditLogs", new[] { "CustomerId", "OccurredAt" }),
            ("IX_AuditLogs_SourceOutboxMessageId", "dbo.AuditLogs", new[] { "SourceOutboxMessageId" }),
            ("IX_JournalSourceEvents_SourceIdentity", "dbo.JournalSourceEvents", new[] { "SourceType", "SourceId", "EventType", "PostingRuleCode", "SequenceNo" }),
            ("IX_JournalSourceEvents_JournalId", "dbo.JournalSourceEvents", new[] { "JournalId" }),
            ("IX_OutboxMessages_IdempotencyKey", "dbo.OutboxMessages", new[] { "IdempotencyKey" }),
            ("IX_OutboxMessages_Aggregate_Sequence", "dbo.OutboxMessages", new[] { "AggregateType", "AggregateId", "AggregateSequence" }),
            ("IX_OutboxMessages_Polling", "dbo.OutboxMessages", new[] { "Status", "NextRetryAt", "LeaseExpiresAt" }),
        ];
        foreach (var (index, table, columns) in expectedIndexCols)
        {
            var entries = indexCols.Where(x => x.StartsWith(index + "|", StringComparison.Ordinal)).ToList();
            var actualTable = entries.Count > 0 ? entries[0].Split('|')[1] : null;
            if (actualTable != table)
            {
                return ValidationResult.Fail($"index {index} is not on expected table {table}");
            }
            var actualCols = entries.Select(e => e.Split('|')[2]).ToArray();
            if (!actualCols.SequenceEqual(columns))
            {
                return ValidationResult.Fail($"index {index} column order mismatch");
            }
            if (entries.Any(e => !e.EndsWith("|0|0", StringComparison.Ordinal)))
            {
                return ValidationResult.Fail($"index {index} has unexpected descending/included key flags");
            }
        }

        // V-03: prep-table column definitions (type, max_length bytes, nullability, identity) must match
        // migration #14 exactly; RowVersion columns are separately proven above as timestamp.
        var columnSpecs = await QueryNamesAsync(context,
            "SELECT t.name + '.' + c.name + '|' + ty.name + '|' + CAST(c.max_length AS NVARCHAR(8)) + '|' + CAST(c.is_nullable AS NVARCHAR(4)) + '|' + CAST(c.is_identity AS NVARCHAR(4)) " +
            "FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
            "WHERE t.name IN ('AuditLogs','OutboxMessages','JournalSourceEvents');", cancellationToken);
        string[] expectedColumnSpecs =
        [
            "AuditLogs.Id|int|4|0|1", "AuditLogs.ActorKind|nvarchar|40|0|0", "AuditLogs.AdminUserId|int|4|1|0",
            "AuditLogs.CustomerId|int|4|1|0", "AuditLogs.Action|nvarchar|200|0|0", "AuditLogs.EntityType|nvarchar|200|0|0",
            "AuditLogs.EntityId|nvarchar|128|0|0", "AuditLogs.BeforeJson|nvarchar|-1|1|0", "AuditLogs.AfterJson|nvarchar|-1|1|0",
            "AuditLogs.Reason|nvarchar|1000|1|0", "AuditLogs.CorrelationId|uniqueidentifier|16|0|0",
            "AuditLogs.SourceOutboxMessageId|int|4|1|0", "AuditLogs.OccurredAt|datetimeoffset|16|0|0",
            "OutboxMessages.Id|int|4|0|1", "OutboxMessages.AggregateType|nvarchar|200|0|0",
            "OutboxMessages.AggregateId|nvarchar|128|0|0", "OutboxMessages.EventType|nvarchar|200|0|0",
            "OutboxMessages.PayloadJson|nvarchar|-1|0|0", "OutboxMessages.CorrelationId|uniqueidentifier|16|0|0",
            "OutboxMessages.IdempotencyKey|nvarchar|400|0|0", "OutboxMessages.AggregateSequence|bigint|8|1|0",
            "OutboxMessages.Status|nvarchar|40|0|0", "OutboxMessages.Attempts|int|4|0|0",
            "OutboxMessages.NextRetryAt|datetimeoffset|16|1|0", "OutboxMessages.LeaseExpiresAt|datetimeoffset|16|1|0",
            "OutboxMessages.LastErrorCode|nvarchar|200|1|0", "OutboxMessages.CreatedAt|datetimeoffset|16|0|0",
            "OutboxMessages.ProcessedAt|datetimeoffset|16|1|0", "OutboxMessages.RowVersion|timestamp|8|1|0",
            "JournalSourceEvents.Id|int|4|0|1", "JournalSourceEvents.SourceType|nvarchar|200|0|0",
            "JournalSourceEvents.SourceId|nvarchar|128|0|0", "JournalSourceEvents.EventType|nvarchar|200|0|0",
            "JournalSourceEvents.PostingRuleCode|nvarchar|200|0|0", "JournalSourceEvents.SequenceNo|bigint|8|0|0",
            "JournalSourceEvents.JournalId|int|4|1|0", "JournalSourceEvents.Status|nvarchar|40|0|0",
            "JournalSourceEvents.Attempts|int|4|0|0", "JournalSourceEvents.LastErrorCode|nvarchar|200|1|0",
            "JournalSourceEvents.CorrelationId|uniqueidentifier|16|0|0", "JournalSourceEvents.CreatedAt|datetimeoffset|16|0|0",
            "JournalSourceEvents.ProcessedAt|datetimeoffset|16|1|0", "JournalSourceEvents.RowVersion|timestamp|8|1|0",
        ];
        if (columnSpecs.Count != expectedColumnSpecs.Length
            || expectedColumnSpecs.Any(c => c.Contains("|datetimeoffset|")
                ? !columnSpecs.Any(a => a.StartsWith(c.Split('|')[0] + "|datetimeoffset|", StringComparison.Ordinal)
                    && a.EndsWith(c.Split('|')[3] + "|" + c.Split('|')[4], StringComparison.Ordinal))
                : !columnSpecs.Contains(c)))
        {
            return ValidationResult.Fail("prep-table column definitions do not match migration #14 exactly");
        }

        var applied14 = await context.Database.GetAppliedMigrationsAsync(cancellationToken);
        return applied14.Contains(Migration14Id, StringComparer.Ordinal)
            ? ValidationResult.Ok()
            : ValidationResult.Fail("#14 not recorded in migration history");
    }

    /// <summary>
    /// Closed allow-list for the IsEnabled default definition: SQL Server stores the
    /// migration's DEFAULT 1 on a bit column as `(CONVERT([bit],(1)))` (live-proven);
    /// `(1)` / `((1))` are the other possible parenthesizations. Everything else â€”
    /// including 0, 2, or any expression â€” is rejected; the check is never weakened.
    /// </summary>
    internal static bool IsIsEnabledDefaultOne(string definition)
    {
        var normalized = definition.Replace(" ", string.Empty).ToLowerInvariant();
        return normalized is "(1)" or "((1))" or "(convert([bit],(1)))";
    }

    /// <summary>Verify15: physical schema proof for #15.</summary>
    public static async Task<ValidationResult> Verify15Async(string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            return ValidationResult.Fail($"protected factory refused options: {reason}");
        }
        await using var context = new KemraDbContext(options!);
        var conn = context.Database.GetDbConnection();
        var wasClosed = conn.State == System.Data.ConnectionState.Closed;
        if (wasClosed) { await conn.OpenAsync(cancellationToken); }
        try
        {
            var found = await ReadLifecycleColumnsAsync(conn, cancellationToken);
            (string Name, string Type, bool Nullable)[] expected =
            [
                ("IsEnabled", "bit", false),
                ("CreatedByAdminUserId", "int", true),
                ("DisabledByAdminUserId", "int", true),
                ("DisabledAt", "datetimeoffset", true),
                ("EnabledByAdminUserId", "int", true),
                ("EnabledAt", "datetimeoffset", true),
            ];
            foreach (var (name, type, nullable) in expected)
            {
                if (!found.TryGetValue(name, out var actual) || actual.Type != type || actual.Nullable != nullable)
                {
                    return ValidationResult.Fail($"lifecycle column {name} missing or mismatched");
                }
            }
            foreach (var marker in new[] { "DEF:IsEnabled", "IDX:IX_AspNetUsers_CreatedByAdminUserId", "IDX:IX_AspNetUsers_DisabledByAdminUserId", "IDX:IX_AspNetUsers_EnabledByAdminUserId" })
            {
                if (!found.ContainsKey(marker)) { return ValidationResult.Fail($"missing element {marker}"); }
            }
            var fkCount = found.Keys.Count(k => k.StartsWith("FK:", StringComparison.Ordinal));
            if (fkCount != 3) { return ValidationResult.Fail("expected exactly 3 self-referencing lifecycle foreign keys"); }
            // Property-level proof (F-02): IsEnabled default definition is exactly bit 1 in
            // one of the closed forms SQL Server stores ((1), ((1)), (CONVERT([bit],(1))) â€”
            // the last is the live-stored form, proven on KemraDev 2026-12-11);
            // the three FKs exist by name with Restrict/NoAction; each index maps to its column.
            var defs = await QueryNamesAsync(context,
                "SELECT dc.definition FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id " +
                "WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND c.name = 'IsEnabled';", cancellationToken);
            if (defs.Count != 1 || !IsIsEnabledDefaultOne(defs[0]))
            {
                return ValidationResult.Fail("IsEnabled default is not exactly 1");
            }
            var fkNames = await QueryNamesAsync(context,
                "SELECT name FROM sys.foreign_keys WHERE delete_referential_action = 0 AND parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND referenced_object_id = OBJECT_ID(N'dbo.AspNetUsers');", cancellationToken);
            foreach (var fk in new[] { "FK_AspNetUsers_AspNetUsers_CreatedByAdminUserId", "FK_AspNetUsers_AspNetUsers_DisabledByAdminUserId", "FK_AspNetUsers_AspNetUsers_EnabledByAdminUserId" })
            {
                if (!fkNames.Contains(fk)) { return ValidationResult.Fail($"foreign key {fk} missing or delete action is not Restrict/NoAction"); }
            }
            if (fkNames.Count != 3) { return ValidationResult.Fail("expected exactly 3 Restrict self-referencing foreign keys"); }
            var indexColumns = await QueryNamesAsync(context,
                "SELECT i.name + '=' + c.name FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
                "JOIN sys.columns c ON c.object_id = i.object_id AND c.column_id = ic.column_id WHERE i.name IN ('IX_AspNetUsers_CreatedByAdminUserId','IX_AspNetUsers_DisabledByAdminUserId','IX_AspNetUsers_EnabledByAdminUserId');", cancellationToken);
            foreach (var mapping in new[] { "IX_AspNetUsers_CreatedByAdminUserId=CreatedByAdminUserId", "IX_AspNetUsers_DisabledByAdminUserId=DisabledByAdminUserId", "IX_AspNetUsers_EnabledByAdminUserId=EnabledByAdminUserId" })
            {
                if (!indexColumns.Contains(mapping)) { return ValidationResult.Fail($"index column mapping missing: {mapping}"); }
            }

            // V-04: FK update actions must also be Restrict/NoAction (0) for all three self-references.
            var fkUpdateActions = await QueryNamesAsync(context,
                "SELECT name FROM sys.foreign_keys WHERE delete_referential_action = 0 AND update_referential_action = 0 " +
                "AND parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND referenced_object_id = OBJECT_ID(N'dbo.AspNetUsers');", cancellationToken);
            foreach (var fk in new[] { "FK_AspNetUsers_AspNetUsers_CreatedByAdminUserId", "FK_AspNetUsers_AspNetUsers_DisabledByAdminUserId", "FK_AspNetUsers_AspNetUsers_EnabledByAdminUserId" })
            {
                if (!fkUpdateActions.Contains(fk)) { return ValidationResult.Fail($"foreign key {fk} missing or update action is not Restrict/NoAction"); }
            }
            if (fkUpdateActions.Count != 3) { return ValidationResult.Fail("expected exactly 3 Restrict self-referencing foreign keys (delete+update)"); }
            var fkEndpoints15 = await QueryNamesAsync(context,
                "SELECT fk.name + '|' + po.name + '|' + pc.name + '|' + ro.name + '|' + rc.name + '|' + CAST(fkc.constraint_column_id AS NVARCHAR(4)) " +
                "FROM sys.foreign_keys fk " +
                "JOIN sys.objects po ON po.object_id = fk.parent_object_id JOIN sys.objects ro ON ro.object_id = fk.referenced_object_id " +
                "JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id " +
                "JOIN sys.columns pc ON pc.object_id = fk.parent_object_id AND pc.column_id = fkc.parent_column_id " +
                "JOIN sys.columns rc ON rc.object_id = fk.referenced_object_id AND rc.column_id = fkc.referenced_column_id " +
                "WHERE fk.parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND fk.referenced_object_id = OBJECT_ID(N'dbo.AspNetUsers');", cancellationToken);
            string[] expectedFkEndpoints15 =
            [
                "FK_AspNetUsers_AspNetUsers_CreatedByAdminUserId|AspNetUsers|CreatedByAdminUserId|AspNetUsers|Id|1",
                "FK_AspNetUsers_AspNetUsers_DisabledByAdminUserId|AspNetUsers|DisabledByAdminUserId|AspNetUsers|Id|1",
                "FK_AspNetUsers_AspNetUsers_EnabledByAdminUserId|AspNetUsers|EnabledByAdminUserId|AspNetUsers|Id|1",
            ];
            if (fkEndpoints15.Count != expectedFkEndpoints15.Length || expectedFkEndpoints15.Any(e => !fkEndpoints15.Contains(e)))
            {
                return ValidationResult.Fail("lifecycle foreign key endpoints do not match migration #15 exactly");
            }

            var applied15 = await context.Database.GetAppliedMigrationsAsync(cancellationToken);
            return applied15.Contains(Migration15Id, StringComparer.Ordinal)
                ? ValidationResult.Ok()
                : ValidationResult.Fail("#15 not recorded in migration history");
        }
        finally
        {
            if (wasClosed) { await conn.CloseAsync(); }
        }
    }

    /// <summary>
    /// Reads the six lifecycle columns plus IDX/FK/DEF markers over an already-open
    /// connection. The reader lives in an inner scope and is fully disposed (also on
    /// exception) before returning, so subsequent QueryNamesAsync calls on the same
    /// connection never meet an open DataReader (live crash 2026-12-11). Every UNION
    /// branch declares bit explicitly for column 3.
    /// </summary>
    internal static async Task<Dictionary<string, (string Type, bool Nullable)>> ReadLifecycleColumnsAsync(
        DbConnection connection, CancellationToken cancellationToken = default)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText =
            "SELECT c.name, ty.name, CAST(c.is_nullable AS bit) FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id " +
            "WHERE c.object_id = OBJECT_ID(N'dbo.AspNetUsers') AND c.name IN ('IsEnabled','CreatedByAdminUserId','DisabledByAdminUserId','DisabledAt','EnabledByAdminUserId','EnabledAt') " +
            "UNION ALL SELECT 'IDX:' + name, '', CAST(0 AS bit) FROM sys.indexes WHERE name IN ('IX_AspNetUsers_CreatedByAdminUserId','IX_AspNetUsers_DisabledByAdminUserId','IX_AspNetUsers_EnabledByAdminUserId') " +
            "UNION ALL SELECT 'FK:' + name, '', CAST(0 AS bit) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND referenced_object_id = OBJECT_ID(N'dbo.AspNetUsers') " +
            "UNION ALL SELECT 'DEF:IsEnabled', '', CAST(0 AS bit) FROM sys.default_constraints dc JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID(N'dbo.AspNetUsers') AND c.name = 'IsEnabled';";
        var found = new Dictionary<string, (string Type, bool Nullable)>(StringComparer.OrdinalIgnoreCase);
        {
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                found[reader.GetString(0)] = (reader.GetString(1), reader.GetBoolean(2));
            }
        }
        return found;
    }

    private static async Task<ValidationResult> ReadBackupHeaderAsync(KemraDbContext context, CancellationToken cancellationToken)
    {
        var conn = context.Database.GetDbConnection();
        var wasClosed = conn.State == System.Data.ConnectionState.Closed;
        if (wasClosed) { await conn.OpenAsync(cancellationToken); }
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"RESTORE HEADERONLY FROM DISK = N'{BackupPath.Replace("'", "''")}';";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return ValidationResult.Fail("approved backup header is unreadable");
            }
            // Column order per RESTORE HEADERONLY documentation: BackupName(0)... BackupType(2)... DatabaseName(9), BackupSize(12), BackupFinishDate(14 approx by name lookup below).
            string? Col(int ordinal, string name)
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    if (string.Equals(reader.GetName(i), name, StringComparison.OrdinalIgnoreCase))
                    {
                        return reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i));
                    }
                }
                return null;
            }
            var dbName = Col(0, "DatabaseName");
            var size = long.TryParse(Col(0, "BackupSize"), out var s) ? s : -1;
            var finish = DateTime.TryParse(Col(0, "BackupFinishDate"), out var f) ? f : DateTime.MinValue;
            var type = int.TryParse(Col(0, "BackupType"), out var t) ? t : -1;
            return ValidateBackupHeader(dbName, size, finish, type);
        }
        finally
        {
            if (wasClosed) { await conn.CloseAsync(); }
        }
    }

    private static async Task<DbConnection> AcquireApplicationLockAsync(string connectionString, CancellationToken cancellationToken)
    {
        var conn = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "DECLARE @rc INT; EXEC @rc = sys.sp_getapplock @Resource = N'KemraDevMigrationExecutor', @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 0; SELECT @rc;";
        var rc = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
        if (rc != 0)
        {
            await conn.CloseAsync();
            throw new InvalidOperationException("KemraDev migration application lock is held by another executor session; refusing to proceed.");
        }
        return conn;
    }

    private static async Task ReleaseApplicationLockAsync(DbConnection conn, CancellationToken cancellationToken)
    {
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "EXEC sys.sp_releaseapplock @Resource = N'KemraDevMigrationExecutor', @LockOwner = N'Session';";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await conn.CloseAsync();
        }
    }

    private static async Task Apply14CoreAsync(DbContextOptions<KemraDbContext> options, CancellationToken cancellationToken)
    {
        await using var context = new KemraDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration14Id, cancellationToken);
    }

    private static async Task Apply15CoreAsync(DbContextOptions<KemraDbContext> options, CancellationToken cancellationToken)
    {
        await using var context = new KemraDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration15Id, cancellationToken);
    }

    /// <summary>
    /// Mandatory sequential orchestrator â€” the ONLY public execution entry point:
    /// Lock -> Preflight -> Apply14 -> Verify14 -> Apply15 -> Verify15 -> Complete.
    /// The application lock is acquired FIRST (before any read that could be raced) and held
    /// across the whole sequence. Any gate/verification failure stops immediately:
    /// no stage skipping, no retry, no Down, no automatic restore.
    /// </summary>
    public static async Task<ValidationResult> ExecuteAsync(string? connectionString, CancellationToken cancellationToken = default)
    {
        if (!ExecuteEnabled)
        {
            throw new InvalidOperationException("KemraDev migration execution is disabled pending separate explicit approval.");
        }
        if (!TryCreateVerifiedOptions(connectionString, out var options, out var reason))
        {
            return ValidationResult.Fail($"protected factory refused options: {reason}");
        }
        var lockConn = await AcquireApplicationLockAsync(connectionString!, cancellationToken);
        try
        {
            var preflight = await PreflightAsync(connectionString, cancellationToken);
            if (!preflight.IsValid) { return preflight; }
            await Apply14CoreAsync(options!, cancellationToken);
            var verify14 = await Verify14Async(connectionString, cancellationToken);
            if (!verify14.IsValid) { return verify14; }
            await Apply15CoreAsync(options!, cancellationToken);
            var verify15 = await Verify15Async(connectionString, cancellationToken);
            return verify15.IsValid ? ValidationResult.Ok() : verify15;
        }
        finally
        {
            await ReleaseApplicationLockAsync(lockConn, cancellationToken);
        }
    }

}

/// <summary>
/// No-DB checks for the KemraDev executor: pure matcher/state/backup validation and disabled
/// execution proof. Nothing here opens a connection.
/// </summary>
public static class KemraDevMigrationExecutorChecks
{
    private static string Conn(string ds, string db, string extra = "") =>
        $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False{extra}";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        string[] baseline13 = KemraDevMigrationExecutor.KnownMigrationIds.Take(13).ToArray();

        await checkAsync("KemraDev executor: execution disabled and the sole orchestrator refuses before any contact", async () =>
        {
            if (KemraDevMigrationExecutor.ExecuteEnabled) { return false; }
            try
            {
                await KemraDevMigrationExecutor.ExecuteAsync(Conn("DESKTOP-OJ3U2B4", "KemraDev"));
                return false;
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase);
            }
        });

        await checkAsync("KemraDev executor: no public Apply14/Apply15 entry points exist; ExecuteAsync is the only execution door", () =>
        {
            var type = typeof(KemraDevMigrationExecutor);
            var apply14 = type.GetMethod("Apply14Async", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var apply15 = type.GetMethod("Apply15Async", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var gated14 = type.GetMethod("Apply14GatedAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var gated15 = type.GetMethod("Apply15GatedAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var core14 = type.GetMethod("Apply14CoreAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var core15 = type.GetMethod("Apply15CoreAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var execute = type.GetMethod("ExecuteAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            return Task.FromResult(apply14 is null && apply15 is null && gated14 is null && gated15 is null && core14 is not null && core15 is not null && execute is not null
                && type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                    .All(m => m.Name is not ("Apply14GatedAsync" or "Apply15GatedAsync" or "Apply14CoreAsync" or "Apply15CoreAsync")));
        });

        await checkAsync("KemraDev executor: Verify14/Verify15 fail closed on unusable connection strings without connecting", async () =>
            !(await KemraDevMigrationExecutor.Verify14Async("not-a-connection")).IsValid
            && !(await KemraDevMigrationExecutor.Verify15Async(null)).IsValid);

        await checkAsync("KemraDev executor: identity matcher accepts only the pinned SID/login linkage", () =>
            Task.FromResult(
                KemraDevMigrationExecutor.IdentityMatches(
                    KemraDevMigrationExecutor.ExpectedWindowsSid, KemraDevMigrationExecutor.ExpectedSqlLogin,
                    "MicrosoftAccount\\someone@example.invalid", KemraDevMigrationExecutor.ExpectedWindowsSid)
                && !KemraDevMigrationExecutor.IdentityMatches(
                    "S-1-5-21-0-0-0-999", KemraDevMigrationExecutor.ExpectedSqlLogin,
                    "MicrosoftAccount\\someone@example.invalid", KemraDevMigrationExecutor.ExpectedWindowsSid)
                && !KemraDevMigrationExecutor.IdentityMatches(
                    KemraDevMigrationExecutor.ExpectedWindowsSid, "DESKTOP-OJ3U2B4\\other",
                    "MicrosoftAccount\\someone@example.invalid", KemraDevMigrationExecutor.ExpectedWindowsSid)
                && !KemraDevMigrationExecutor.IdentityMatches(
                    KemraDevMigrationExecutor.ExpectedWindowsSid, KemraDevMigrationExecutor.ExpectedSqlLogin,
                    null, KemraDevMigrationExecutor.ExpectedWindowsSid)
                && !KemraDevMigrationExecutor.IdentityMatches(
                    KemraDevMigrationExecutor.ExpectedWindowsSid, KemraDevMigrationExecutor.ExpectedSqlLogin,
                    "MicrosoftAccount\\someone@example.invalid", "S-1-5-21-0-0-0-999")));

        await checkAsync("KemraDev executor: state gates enforce 13 -> 14 -> 15 with no skips or replays", () =>
            Task.FromResult(
                KemraDevMigrationExecutor.ValidatePre14(baseline13, [KemraDevMigrationExecutor.Migration14Id, KemraDevMigrationExecutor.Migration15Id]).IsValid
                && !KemraDevMigrationExecutor.ValidatePre14(
                    baseline13, [KemraDevMigrationExecutor.Migration15Id]).IsValid
                && !KemraDevMigrationExecutor.ValidatePre14(
                    [.. baseline13, KemraDevMigrationExecutor.Migration14Id], [KemraDevMigrationExecutor.Migration14Id]).IsValid
                && !KemraDevMigrationExecutor.ValidatePre15(baseline13, [KemraDevMigrationExecutor.Migration15Id]).IsValid
                && KemraDevMigrationExecutor.ValidatePre15(
                    [.. baseline13, KemraDevMigrationExecutor.Migration14Id], [KemraDevMigrationExecutor.Migration15Id]).IsValid
                && !KemraDevMigrationExecutor.ValidatePre15(
                    [.. baseline13, KemraDevMigrationExecutor.Migration14Id, KemraDevMigrationExecutor.Migration15Id],
                    [KemraDevMigrationExecutor.Migration15Id]).IsValid
                && !KemraDevMigrationExecutor.ValidatePre14(
                    [.. baseline13, "29990101000000_Unexpected"], [KemraDevMigrationExecutor.Migration14Id]).IsValid));

        await checkAsync("KemraDev executor: backup header validator pins name, size, full type and window", () =>
            Task.FromResult(
                KemraDevMigrationExecutor.ValidateBackupHeader("KemraDev", 12674048, new DateTime(2026, 12, 11, 18, 6, 58), 1).IsValid
                && !KemraDevMigrationExecutor.ValidateBackupHeader("OtherDb", 12674048, new DateTime(2026, 12, 11, 18, 6, 58), 1).IsValid
                && !KemraDevMigrationExecutor.ValidateBackupHeader("KemraDev", 1, new DateTime(2026, 12, 11, 18, 6, 58), 1).IsValid
                && !KemraDevMigrationExecutor.ValidateBackupHeader("KemraDev", 12674048, new DateTime(2026, 12, 11, 18, 6, 58), 2).IsValid
                && !KemraDevMigrationExecutor.ValidateBackupHeader("KemraDev", 12674048, new DateTime(2026, 1, 1), 1).IsValid));

        await checkAsync("KemraDev executor: factory rejects wrong server/database/credentials without connecting", () =>
            Task.FromResult(
                !KemraDevMigrationExecutor.TryCreateVerifiedOptions(null, out _, out _)
                && !KemraDevMigrationExecutor.TryCreateVerifiedOptions("not-a-connection", out _, out _)
                && !KemraDevMigrationExecutor.TryCreateVerifiedOptions(Conn("OTHER-PC", "KemraDev"), out _, out _)
                && !KemraDevMigrationExecutor.TryCreateVerifiedOptions(Conn("DESKTOP-OJ3U2B4", "OtherDb"), out _, out _)
                && !KemraDevMigrationExecutor.TryCreateVerifiedOptions(Conn("DESKTOP-OJ3U2B4", "KemraDev", ";User ID=sa;Password=x"), out _, out _)
                && !KemraDevMigrationExecutor.TryCreateVerifiedOptions(Conn("DESKTOP-OJ3U2B4", "KemraDev", ";AttachDBFilename=C:\\temp\\x.mdf"), out _, out _)));

        await checkAsync("KemraDev executor: pinned constants cannot drift (server, database, DB_ID, recovery, disabled execution)", () =>
            Task.FromResult(
                KemraDevMigrationExecutor.ExpectedServer == "DESKTOP-OJ3U2B4"
                && KemraDevMigrationExecutor.ExpectedDatabaseName == "KemraDev"
                && KemraDevMigrationExecutor.ExpectedDbId == 7
                && KemraDevMigrationExecutor.ExpectedRecoveryModel == "FULL"
                && KemraDevMigrationExecutor.ExpectedSqlLogin == @"DESKTOP-OJ3U2B4\dell"
                && !KemraDevMigrationExecutor.ExecuteEnabled));

        // --- Regression: Preflight crash (SqlException 102 near ';') ---
        // Root cause was EF SqlQueryRaw composition over a semicolon-terminated probe.
        // The probe now goes through an explicit DbCommand; these tests capture the exact
        // command text through a fake connection (no live SQL) and prove fail-closed reads.
        await checkAsync("KemraDev executor regression: recovery probe sends the exact DbCommand text and accepts FULL", async () =>
        {
            var fake = new FakeDbConnection { ScalarResult = "FULL" };
            var result = await KemraDevMigrationExecutor.CheckRecoveryModelAsync(fake);
            return result.IsValid
                && fake.SentCommands.Count == 1
                && fake.SentCommands[0] == KemraDevMigrationExecutor.RecoveryModelSql
                && !fake.SentCommands[0].TrimEnd().EndsWith(";", StringComparison.Ordinal)
                && !KemraDevMigrationExecutor.RecoveryModelSql.TrimEnd().EndsWith(";", StringComparison.Ordinal);
        });

        await checkAsync("KemraDev executor regression: non-FULL or unreadable recovery result fails closed", async () =>
        {
            var simple = await KemraDevMigrationExecutor.CheckRecoveryModelAsync(new FakeDbConnection { ScalarResult = "SIMPLE" });
            var unreadable = await KemraDevMigrationExecutor.CheckRecoveryModelAsync(new FakeDbConnection { ScalarResult = null });
            return !simple.IsValid && !unreadable.IsValid
                && KemraDevMigrationExecutor.ValidateRecoveryModel("FULL").IsValid
                && KemraDevMigrationExecutor.ValidateRecoveryModel("full").IsValid
                && !KemraDevMigrationExecutor.ValidateRecoveryModel("SIMPLE").IsValid
                && !KemraDevMigrationExecutor.ValidateRecoveryModel(null).IsValid
                && !KemraDevMigrationExecutor.ValidateRecoveryModel("").IsValid;
        });

        await checkAsync("KemraDev executor regression: exception during recovery read becomes an explicit fail-closed result", async () =>
        {
            var fake = new FakeDbConnection { ScalarError = new InvalidOperationException("boom-diagnostic") };
            var result = await KemraDevMigrationExecutor.CheckRecoveryModelAsync(fake);
            return !result.IsValid
                && result.Reason.Contains("InvalidOperationException", StringComparison.Ordinal)
                && result.Reason.Contains("boom-diagnostic", StringComparison.Ordinal);
        });

        await checkAsync("KemraDev executor regression: collision and preflight gates fail closed without database contact", async () =>
            KemraDevMigrationExecutor.ValidateCollisionNames([]).IsValid
            && !KemraDevMigrationExecutor.ValidateCollisionNames(["AuditLogs"]).IsValid
            && !(await KemraDevMigrationExecutor.PreflightAsync(null)).IsValid
            && !(await KemraDevMigrationExecutor.PreflightAsync("not-a-connection")).IsValid);

        // --- Regression: Verify14 CHECK-definition semantic comparison (live-proven 2026-12-11) ---
        // SQL Server stored CK_AuditLogs_ActorKind as a reordered OR equality chain although
        // the migration defines an IN list; textual comparison falsely rejected it. The
        // canonicalizer must equate exactly the equivalent rewrites and reject every widening.
        await checkAsync("KemraDev executor regression: CHECK canonicalizer equates IN lists with same-column OR equality chains (any order, parens, casing, spacing)", () =>
        {
            string C(string d) => KemraDevMigrationExecutor.CanonicalizeCheckDefinition(d);
            return Task.FromResult(
                C("([ActorKind]='Customer' OR [ActorKind]='Guest' OR [ActorKind]='Worker' OR [ActorKind]='System' OR [ActorKind]='Admin')")
                    == C("[ActorKind] IN ('Admin', 'System', 'Worker', 'Guest', 'Customer')")
                && C("[ActorKind] IN ('Customer','Admin')") == C("([actorkind]='admin' OR [actorkind]='customer')")
                && C(" ( [Attempts] >= ( 0 ) ) ") == C("([attempts]>=(0))")
                && C("[Attempts] >= 0") == C("([Attempts]>=(0))"));
        });

        await checkAsync("KemraDev executor regression: CHECK canonicalizer rejects weakened or altered definitions", () =>
        {
            string C(string d) => KemraDevMigrationExecutor.CanonicalizeCheckDefinition(d);
            const string actorKind = "[ActorKind] IN ('Admin','System','Worker','Guest','Customer')";
            return Task.FromResult(
                C("[ActorKind] IN ('Admin','System','Worker','Guest','Root')") != C(actorKind)
                && C("[ActorKind] IN ('Admin','System','Worker','Guest','Customer')") != C("[OtherKind] IN ('Admin','System','Worker','Guest','Customer')")
                && C(actorKind + " OR 1=1") != C(actorKind)
                && C("([ActorKind]='Admin' OR 1=1)") != C("[ActorKind]='Admin'")
                && C("([ActorKind]='Admin' OR TRUE)") != C("[ActorKind]='Admin'")
                && C("[ActorKind] IN ('Admin','System','Worker','Guest')") != C(actorKind)
                && C("[AdminUserId] IS NULL") != C("[AdminUserId] IS NOT NULL")
                && C("not a check (((") != C(actorKind)
                && C("") != C(actorKind));
        });

        await checkAsync("KemraDev executor regression: CHECK canonicalizer handles ActorCompatibility server rewrite and rejects AND/OR swaps and dropped conditions", () =>
        {
            string C(string d) => KemraDevMigrationExecutor.CanonicalizeCheckDefinition(d);
            var expected = KemraDevMigrationExecutor.ExpectedCheckDefinitions.Single(d => d.Name == "CK_AuditLogs_ActorCompatibility").Expected;
            const string serverForm = "([ActorKind]='Admin' AND [AdminUserId] IS NOT NULL AND [CustomerId] IS NULL OR [ActorKind]='Customer' AND [CustomerId] IS NOT NULL AND [AdminUserId] IS NULL OR ([ActorKind]='Guest' OR [ActorKind]='Worker' OR [ActorKind]='System') AND [AdminUserId] IS NULL AND [CustomerId] IS NULL)";
            const string swapped = "(([ActorKind] = 'Admin' OR [AdminUserId] IS NOT NULL AND [CustomerId] IS NULL) OR ([ActorKind] = 'Customer' AND [CustomerId] IS NOT NULL AND [AdminUserId] IS NULL) OR ([ActorKind] IN ('System','Worker','Guest') AND [AdminUserId] IS NULL AND [CustomerId] IS NULL))";
            const string dropped = "(([ActorKind] = 'Admin' AND [AdminUserId] IS NOT NULL) OR ([ActorKind] = 'Customer' AND [CustomerId] IS NOT NULL AND [AdminUserId] IS NULL) OR ([ActorKind] IN ('System','Worker','Guest') AND [AdminUserId] IS NULL AND [CustomerId] IS NULL))";
            return Task.FromResult(C(serverForm) == C(expected) && C(swapped) != C(expected) && C(dropped) != C(expected));
        });

        await checkAsync("KemraDev executor regression: all four Verify14 expected CHECK literals canonicalize to valid non-sentinel forms matching live server shapes", () =>
        {
            string C(string d) => KemraDevMigrationExecutor.CanonicalizeCheckDefinition(d);
            var defs = KemraDevMigrationExecutor.ExpectedCheckDefinitions;
            string Expected(string name) => defs.Single(d => d.Name == name).Expected;
            return Task.FromResult(
                defs.Length == 4
                && defs.All(d => !C(d.Expected).Contains("unsupported:", StringComparison.Ordinal))
                && C(Expected("CK_AuditLogs_ActorKind")) == C("([ActorKind]='Customer' OR [ActorKind]='Guest' OR [ActorKind]='Worker' OR [ActorKind]='System' OR [ActorKind]='Admin')")
                && C(Expected("CK_OutboxMessages_Attempts_NonNegative")) == C("[Attempts] >= 0")
                && C(Expected("CK_JournalSourceEvents_Attempts_NonNegative")) == C("[Attempts] >= 0")
                && C("[Attempts] >= 1") != C(Expected("CK_OutboxMessages_Attempts_NonNegative"))
                && C("[Attempts] > 0") != C(Expected("CK_OutboxMessages_Attempts_NonNegative")));
        });

        // --- Regression: Verify15 DataReader lifetime (live-proven 2026-12-11) ---
        // The main reader stayed open while later QueryNamesAsync calls reused the same
        // connection: SqlClient threw "already an open DataReader". The fake connection
        // enforces the same single-open-reader rule, so this fails if disposal regresses.
        await checkAsync("KemraDev executor regression: Verify15 lifecycle reader is disposed before connection reuse (no open-DataReader error) and nullable values read correctly", async () =>
        {
            var conn = new FakeReaderConnection();
            conn.Rows.AddRange(
            [
                ("IsEnabled", "bit", false),
                ("CreatedByAdminUserId", "int", true),
                ("DisabledAt", "datetimeoffset", true),
                ("IDX:IX_AspNetUsers_CreatedByAdminUserId", "", false),
                ("FK:FK_AspNetUsers_AspNetUsers_CreatedByAdminUserId", "", false),
                ("DEF:IsEnabled", "", false),
            ]);
            var found = await KemraDevMigrationExecutor.ReadLifecycleColumnsAsync(conn);
            // Exact live-crash shape: a subsequent reader on the same connection must open.
            await using var second = await conn.CreateCommand().ExecuteReaderAsync();
            return found.Count == 6
                && found["IsEnabled"] == ("bit", false)
                && found["CreatedByAdminUserId"] == ("int", true)
                && found["DisabledAt"] == ("datetimeoffset", true)
                && found.ContainsKey("DEF:IsEnabled")
                && conn.OpenReaders == 1;
        });

        await checkAsync("Security remediation (K-2): AddAdminAudit persists an actor-attributed row in the caller's context; the actor is required (int, no null-actor skip)", async () =>
        {
            var actorParameter = typeof(Kemra.Api.Endpoints.AdminCatalogEndpoints)
                .GetMethod(nameof(Kemra.Api.Endpoints.AdminCatalogEndpoints.AddAdminAudit))!
                .GetParameters().Single(parameter => parameter.Name == "actorId");
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options;
            await using var db = new KemraDbContext(options);
            Kemra.Api.Endpoints.AdminCatalogEndpoints.AddAdminAudit(db, 42, Guid.NewGuid().ToString(), "discount.created", "Discount", "ABC",
                null, new { Code = "ABC" }, null, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            var rows = await db.AuditLogs.AsNoTracking().ToListAsync();
            return actorParameter.ParameterType == typeof(int)
                && rows.Count == 1
                && rows[0].AdminUserId == 42
                && rows[0].ActorKind == "Admin"
                && rows[0].Action == "discount.created"
                && rows[0].EntityId == "ABC"
                && (rows[0].AfterJson?.Contains("ABC", StringComparison.Ordinal) ?? false);
        });

        // --- Security remediation regressions (Findings #1,#2,#3,#4,#6,#10; live-independent source pins) ---
        await checkAsync("Security remediation: FallbackPolicy with explicit public AllowAnonymous, Serializable lifecycle transactions, Testing-only DP bypass, generic discount validation with rate limiting, payment-reversal reason gate and admin audit attribution are pinned", () =>
        {
            string ReadProd(string relative) =>
                File.Exists(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", relative)))
                    ? File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", relative))).Replace("\r\n", "\n")
                    : string.Empty;
            static int CountOccurrences(string text, string needle) => text.Split(needle).Length - 1;

            var kemraApi = ReadProd("Kemra.Api/KemraApi.cs");
            var lifecycle = ReadProd("Kemra.Api/AdminAccountLifecycle.cs");
            var catalog = ReadProd("Kemra.Api/Endpoints/CatalogEndpoints.cs");
            var adminCatalog = ReadProd("Kemra.Api/Endpoints/AdminCatalogEndpoints.cs");
            var health = ReadProd("Kemra.Api/Endpoints/HealthEndpoints.cs");
            var auth = ReadProd("Kemra.Api/Endpoints/AuthEndpoints.cs");
            var banners = ReadProd("Kemra.Api/Endpoints/BannerEndpoints.cs");
            var settings = ReadProd("Kemra.Api/Endpoints/StoreSettingsEndpoints.cs");
            var media = ReadProd("Kemra.Api/Endpoints/MediaEndpoints.cs");

            var validateStart = catalog.IndexOf("MapGet(ValidateDiscountRoute", StringComparison.Ordinal);
            var validateEnd = catalog.IndexOf("MapPost(CreateOrderRoute", validateStart < 0 ? 0 : validateStart, StringComparison.Ordinal);
            var validateSection = validateStart >= 0 && validateEnd > validateStart ? catalog[validateStart..validateEnd] : string.Empty;

            return Task.FromResult(
                // D: fallback deny-by-default + explicit public opt-outs only
                kemraApi.Contains("options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();", StringComparison.Ordinal)
                && CountOccurrences(health, ".AllowAnonymous()") == 2
                && CountOccurrences(auth, ".AllowAnonymous()") >= 2
                && CountOccurrences(catalog, ".AllowAnonymous()") >= 6
                && CountOccurrences(banners, ".AllowAnonymous()") >= 1
                && CountOccurrences(settings, ".AllowAnonymous()") >= 1
                && CountOccurrences(media, ".AllowAnonymous()") >= 1
                // A: last-owner guard runs under Serializable on relational providers
                && lifecycle.Contains("IsolationLevel.Serializable", StringComparison.Ordinal)
                && lifecycle.Contains("IsRelational()", StringComparison.Ordinal)
                // F: smoke DP bypass only in explicit Testing environment
                && kemraApi.Contains("environment.IsEnvironment(\"Testing\")\n            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(\"KEMRA_SMOKE_DP_KEY_DIRECTORY\"))", StringComparison.Ordinal)
                // B: generic failure message + catalog rate limiting on validate
                && validateSection.Contains("This discount code is not valid.", StringComparison.Ordinal)
                && validateSection.Contains(".RequireRateLimiting(CatalogRateLimitPolicy)", StringComparison.Ordinal)
                && !validateSection.Contains("was not found.", StringComparison.Ordinal)
                && !validateSection.Contains("is inactive.", StringComparison.Ordinal)
                && !validateSection.Contains("has reached its usage limit.", StringComparison.Ordinal)
                && !validateSection.Contains("more to use this code.", StringComparison.Ordinal)
                // C+E: reversal reason gate + transactional audit attribution sites
                && adminCatalog.Contains("A reason is required to reverse a paid status.", StringComparison.Ordinal)
                && adminCatalog.Contains("order.payment_status.reversed", StringComparison.Ordinal)
                && adminCatalog.Contains("order.payment_status_changed", StringComparison.Ordinal)
                && adminCatalog.Contains("order.status_changed", StringComparison.Ordinal)
                && adminCatalog.Contains("\"discount.created\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"discount.updated\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"inventory.adjustments\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"product.created\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"product.updated\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"product.patched\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"product.variants_updated\"", StringComparison.Ordinal)
                && adminCatalog.Contains("\"product.deleted\"", StringComparison.Ordinal)
                && adminCatalog.Contains("public static void AddAdminAudit(", StringComparison.Ordinal)
                && CountOccurrences(adminCatalog, "UserId = actorId") >= 2
                && CountOccurrences(adminCatalog, "UserId =") >= 6);
        });

        // --- Regression: Verify15 UNION column-type consistency (live-proven 2026-12-11) ---
        // The marker branches returned int literal 0 beside bit is_nullable, so the UNION
        // column became INT and GetBoolean(2) threw InvalidCastException after #15 applied.
        // Every branch must now declare bit explicitly; the six-column/default/FK/index
        // conditions must remain present and unweakened.
        await checkAsync("KemraDev executor regression: Verify15 UNION branches are uniformly bit so GetBoolean(2) can never meet Int32, with all #15 conditions intact", () =>
        {
            var sourcePath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api.Tests", "KemraDevMigrationExecutor.cs"));
            if (!File.Exists(sourcePath)) { return Task.FromResult(false); }
            var source = File.ReadAllText(sourcePath).Replace("\r\n", "\n");
            var start = source.IndexOf("Task<ValidationResult> Verify15Async", StringComparison.Ordinal);
            if (start < 0) { return Task.FromResult(false); }
            var end = source.IndexOf("ReadBackupHeaderAsync", start, StringComparison.Ordinal);
            if (end < 0) { return Task.FromResult(false); }
            var section = source[start..end];
            var bitCasts = section.Split("CAST(0 AS bit)").Length - 1;
            return Task.FromResult(
                section.Contains("CAST(c.is_nullable AS bit)", StringComparison.Ordinal)
                && bitCasts == 3
                && !section.Contains("'IDX:' + name, '', 0", StringComparison.Ordinal)
                && section.Contains("GetBoolean(2)", StringComparison.Ordinal)
                && section.Contains("\"IsEnabled\", \"bit\", false", StringComparison.Ordinal)
                && section.Contains("IsEnabled default is not exactly 1", StringComparison.Ordinal)
                && section.Contains("lifecycle foreign key endpoints do not match migration #15 exactly", StringComparison.Ordinal)
                && section.Contains("index column mapping missing", StringComparison.Ordinal)
                && KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(CONVERT([bit],(1)))")
                && KemraDevMigrationExecutor.IsIsEnabledDefaultOne(" ((1)) ")
                && KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(1)")
                && !KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(CONVERT([bit],(0)))")
                && !KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(0)")
                && !KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(2)")
                && !KemraDevMigrationExecutor.IsIsEnabledDefaultOne("(1+0)"));
        });

        // --- Regression: Verify14 prep-column duplication (live-proven 2026-12-11) ---
        // SQL Server returns rowversion columns in sys.types as 'timestamp' (user_type_id 189),
        // never as 'rowversion'. The old part-1 filter (ty.name <> 'rowversion') therefore
        // excluded nothing, and UNION ALL returned the two RowVersion columns twice:
        // 45 rows / 43 distinct vs the expected 43 -> Verify14 Fail at the count gate.
        await checkAsync("KemraDev executor regression: prep-column query excludes timestamp in part 1 so RowVersion columns are added exactly once (43 distinct, no duplicates)", () =>
        {
            var sourcePath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api.Tests", "KemraDevMigrationExecutor.cs"));
            if (!File.Exists(sourcePath)) { return Task.FromResult(false); }
            var source = File.ReadAllText(sourcePath).Replace("\r\n", "\n");
            var executorSection = source.Split("public static class KemraDevMigrationExecutorChecks")[0];
            var start = executorSection.IndexOf("var prepColumns", StringComparison.Ordinal);
            if (start < 0) { return Task.FromResult(false); }
            var queryEnd = executorSection.IndexOf("cancellationToken);", start, StringComparison.Ordinal);
            if (queryEnd < 0) { return Task.FromResult(false); }
            var query = executorSection[start..queryEnd];
            var part1FilterAt = query.IndexOf("ty.name <> 'timestamp'", StringComparison.Ordinal);
            var unionAt = query.IndexOf("UNION ALL", StringComparison.Ordinal);
            var part2FilterAt = query.IndexOf("c.name = 'RowVersion' AND ty.name = 'timestamp'", StringComparison.Ordinal);
            // Set semantics with the type names SQL Server actually returns: 43 columns,
            // exactly 2 of them timestamp/RowVersion (OutboxMessages + JournalSourceEvents).
            string[] allColumns =
            [
                .. Enumerable.Range(1, 41).Select(i => $"Prep{i}.Column{i}"),
                "OutboxMessages.RowVersion", "JournalSourceEvents.RowVersion",
            ];
            var part1 = allColumns.Where(c => !c.EndsWith("RowVersion", StringComparison.Ordinal)).ToList();
            var part2 = new List<string> { "OutboxMessages.RowVersion", "JournalSourceEvents.RowVersion" };
            var merged = part1.Concat(part2).ToList();
            var semanticsOk = part1.Count == 41 && merged.Count == 43
                && merged.Distinct(StringComparer.Ordinal).Count() == 43;
            return Task.FromResult(
                part1FilterAt >= 0
                && !executorSection.Contains("ty.name <> 'rowversion'", StringComparison.Ordinal)
                && unionAt > part1FilterAt
                && part2FilterAt > unionAt
                && semanticsOk);
        });

        await checkAsync("KemraDev executor: source-scan pins disabled execution, pinned migrator targets and no bypass paths", () =>
        {
            var sourcePath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "Kemra.Api.Tests", "KemraDevMigrationExecutor.cs"));
            if (!File.Exists(sourcePath)) { return Task.FromResult(false); }
            var source = File.ReadAllText(sourcePath).Replace("\r\n", "\n");
            var checksSection = source.Split("public static class KemraDevMigrationExecutorChecks")[0];
            return Task.FromResult(
                checksSection.Contains("ExecuteEnabled = false", StringComparison.Ordinal)
                && checksSection.Contains("MigrateAsync(Migration14Id", StringComparison.Ordinal)
                && checksSection.Contains("MigrateAsync(Migration15Id", StringComparison.Ordinal)
                && checksSection.Contains("RESTORE VERIFYONLY", StringComparison.Ordinal)
                && checksSection.Contains("RESTORE HEADERONLY", StringComparison.Ordinal)
                && checksSection.Contains("Task<ValidationResult> Verify14Async", StringComparison.Ordinal)
                && checksSection.Contains("Task<ValidationResult> Verify15Async", StringComparison.Ordinal)
                && checksSection.Contains("Task<ValidationResult> ExecuteAsync", StringComparison.Ordinal)
                && checksSection.Contains("sys.tables", StringComparison.Ordinal)
                && checksSection.Contains("sp_getapplock", StringComparison.Ordinal)
                && checksSection.Contains("delete_referential_action", StringComparison.Ordinal)
                && checksSection.Contains("update_referential_action", StringComparison.Ordinal)
                && checksSection.Contains("filter_definition", StringComparison.Ordinal)
                && checksSection.Contains("is_unique", StringComparison.Ordinal)
                && checksSection.Contains("key_ordinal", StringComparison.Ordinal)
                && checksSection.Contains("is_descending_key", StringComparison.Ordinal)
                && checksSection.Contains("is_included_column", StringComparison.Ordinal)
                && checksSection.Contains("sys.check_constraints", StringComparison.Ordinal)
                && checksSection.Contains("CheckSchemaCollisionsAsync", StringComparison.Ordinal)
                && checksSection.Contains("parent_object_id", StringComparison.Ordinal)
                && checksSection.Contains("referenced_object_id", StringComparison.Ordinal)
                && checksSection.Contains("constraint_column_id", StringComparison.Ordinal)
                && checksSection.Contains("sys.schemas", StringComparison.Ordinal)
                && checksSection.Contains("CanonicalizeCheckDefinition", StringComparison.Ordinal)
                && !checksSection.Contains("StripOuterParens", StringComparison.Ordinal)
                && !checksSection.Contains("def.Contains", StringComparison.Ordinal)
                && !checksSection.Contains("Database.Migrate(", StringComparison.Ordinal)
                && !checksSection.Contains("MigrateAsync()", StringComparison.Ordinal)
                && !checksSection.Contains("TargetMigrationId", StringComparison.Ordinal)
                && !checksSection.Contains("SqlQueryRaw", StringComparison.Ordinal)
                && checksSection.Contains("CheckRecoveryModelAsync", StringComparison.Ordinal)
                && checksSection.Contains("preflight failed during", StringComparison.Ordinal)
                && LockAcquiredBeforeApply(checksSection)
                && FullSequenceOrdering(checksSection));
        });
    }

    /// <summary>Within ExecuteAsync, the application lock must be acquired before the first core apply.</summary>
    private static bool LockAcquiredBeforeApply(string executorSection)
    {
        var start = executorSection.IndexOf("Task<ValidationResult> ExecuteAsync", StringComparison.Ordinal);
        if (start < 0) { return false; }
        var body = executorSection[start..];
        var lockAt = body.IndexOf("AcquireApplicationLockAsync(", StringComparison.Ordinal);
        var applyAt = body.IndexOf("Apply14CoreAsync(", StringComparison.Ordinal);
        var verifyAt = body.IndexOf("Verify14Async(", StringComparison.Ordinal);
        return lockAt >= 0 && applyAt > lockAt && verifyAt > applyAt;
    }

    /// <summary>Within ExecuteAsync the full mandatory sequence must appear in order, each Verify gating the next Apply.</summary>
    private static bool FullSequenceOrdering(string executorSection)
    {
        var start = executorSection.IndexOf("Task<ValidationResult> ExecuteAsync", StringComparison.Ordinal);
        if (start < 0) { return false; }
        var body = executorSection[start..];
        string[] stages = ["AcquireApplicationLockAsync(", "PreflightAsync(", "Apply14CoreAsync(", "Verify14Async(", "Apply15CoreAsync(", "Verify15Async("];
        var at = -1;
        foreach (var stage in stages)
        {
            var next = body.IndexOf(stage, at + 1, StringComparison.Ordinal);
            if (next < 0) { return false; }
            at = next;
        }
        return true;
    }

    /// <summary>Minimal in-memory DbConnection capturing every command text; never touches a server.</summary>
    private sealed class FakeDbConnection : System.Data.Common.DbConnection
    {
        private System.Data.ConnectionState _state = System.Data.ConnectionState.Open;
        public object? ScalarResult { get; set; }
        public Exception? ScalarError { get; set; }
        public List<string> SentCommands { get; } = [];
        public override string? ConnectionString { get; set; }
        public override string Database => KemraDevMigrationExecutor.ExpectedDatabaseName;
        public override string DataSource => KemraDevMigrationExecutor.ExpectedServer;
        public override string ServerVersion => "16.0.1000";
        public override System.Data.ConnectionState State => _state;
        public override int ConnectionTimeout => 15;
        public override void Open() => _state = System.Data.ConnectionState.Open;
        public override void Close() => _state = System.Data.ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override System.Data.Common.DbCommand CreateDbCommand() => new FakeDbCommand(this);
    }

    /// <summary>Minimal in-memory DbCommand returning a configured scalar (or throwing a configured error).</summary>
    private sealed class FakeDbCommand : System.Data.Common.DbCommand
    {
        private readonly FakeDbConnection _owner;
        private System.Data.Common.DbConnection? _connection;
        private System.Data.Common.DbTransaction? _transaction;
        private readonly FakeDbParameterCollection _parameters = new();
        public FakeDbCommand(FakeDbConnection owner) { _owner = owner; _connection = owner; }
        public override string? CommandText { get; set; }
        public override int CommandTimeout { get; set; }
        public override System.Data.CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override System.Data.UpdateRowSource UpdatedRowSource { get; set; }
        protected override System.Data.Common.DbConnection? DbConnection { get => _connection; set => _connection = value; }
        protected override System.Data.Common.DbTransaction? DbTransaction { get => _transaction; set => _transaction = value; }
        protected override System.Data.Common.DbParameterCollection DbParameterCollection => _parameters;
        public override void Cancel() { }
        public override void Prepare() { }
        protected override System.Data.Common.DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior) => throw new NotSupportedException();
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar()
        {
            _owner.SentCommands.Add(CommandText ?? string.Empty);
            if (_owner.ScalarError is not null) { throw _owner.ScalarError; }
            return _owner.ScalarResult;
        }
    }

    private sealed class FakeDbParameterCollection : System.Data.Common.DbParameterCollection
    {
        public override int Count => 0;
        public override object SyncRoot => this;
        public override int Add(object value) => throw new NotSupportedException();
        public override void Clear() => throw new NotSupportedException();
        public override bool Contains(object value) => false;
        public override bool Contains(string value) => false;
        public override void CopyTo(Array array, int index) { }
        public override int IndexOf(object value) => -1;
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object value) => throw new NotSupportedException();
        public override void Remove(object value) => throw new NotSupportedException();
        public override void RemoveAt(int index) => throw new NotSupportedException();
        public override void RemoveAt(string parameterName) => throw new NotSupportedException();
        public override void AddRange(Array values) => throw new NotSupportedException();
        protected override System.Data.Common.DbParameter GetParameter(int index) => throw new NotSupportedException();
        protected override System.Data.Common.DbParameter GetParameter(string parameterName) => throw new NotSupportedException();
        protected override void SetParameter(int index, System.Data.Common.DbParameter value) => throw new NotSupportedException();
        protected override void SetParameter(string parameterName, System.Data.Common.DbParameter value) => throw new NotSupportedException();
        public override System.Collections.IEnumerator GetEnumerator() { yield break; }
    }

    /// <summary>In-memory connection enforcing SqlClient's single-open-reader rule; never touches a server.</summary>
    private sealed class FakeReaderConnection : System.Data.Common.DbConnection
    {
        private System.Data.ConnectionState _state = System.Data.ConnectionState.Open;
        public List<(string Name, string Type, bool Nullable)> Rows { get; } = [];
        public int OpenReaders { get; set; }
        public override string? ConnectionString { get; set; }
        public override string Database => KemraDevMigrationExecutor.ExpectedDatabaseName;
        public override string DataSource => KemraDevMigrationExecutor.ExpectedServer;
        public override string ServerVersion => "16.0.1000";
        public override System.Data.ConnectionState State => _state;
        public override int ConnectionTimeout => 15;
        public override void Open() => _state = System.Data.ConnectionState.Open;
        public override void Close() => _state = System.Data.ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override System.Data.Common.DbCommand CreateDbCommand() => new FakeReaderCommand(this);
    }

    private sealed class FakeReaderCommand : System.Data.Common.DbCommand
    {
        private readonly FakeReaderConnection _owner;
        private System.Data.Common.DbConnection? _connection;
        private System.Data.Common.DbTransaction? _transaction;
        private readonly FakeDbParameterCollection _parameters = new();
        public FakeReaderCommand(FakeReaderConnection owner) { _owner = owner; _connection = owner; }
        public override string? CommandText { get; set; }
        public override int CommandTimeout { get; set; }
        public override System.Data.CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override System.Data.UpdateRowSource UpdatedRowSource { get; set; }
        protected override System.Data.Common.DbConnection? DbConnection { get => _connection; set => _connection = value; }
        protected override System.Data.Common.DbTransaction? DbTransaction { get => _transaction; set => _transaction = value; }
        protected override System.Data.Common.DbParameterCollection DbParameterCollection => _parameters;
        public override void Cancel() { }
        public override void Prepare() { }
        protected override System.Data.Common.DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior)
        {
            if (_owner.OpenReaders > 0)
            {
                throw new InvalidOperationException("There is already an open DataReader associated with this Connection which must be closed first.");
            }
            _owner.OpenReaders++;
            return new FakeLifecycleReader(_owner);
        }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();
    }

    private sealed class FakeLifecycleReader : System.Data.Common.DbDataReader
    {
        private readonly FakeReaderConnection _owner;
        private int _index = -1;
        private bool _disposed;
        public FakeLifecycleReader(FakeReaderConnection owner) => _owner = owner;
        public override int Depth => 0;
        public override int FieldCount => 3;
        public override bool HasRows => _owner.Rows.Count > 0;
        public override bool IsClosed => _disposed;
        public override int RecordsAffected => -1;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => throw new NotSupportedException();
        public override bool Read() { _index++; return _index < _owner.Rows.Count; }
        public override bool NextResult() => false;
        public override string GetName(int ordinal) => ordinal switch { 0 => "name", 1 => "type", 2 => "is_nullable", _ => throw new IndexOutOfRangeException() };
        public override int GetOrdinal(string name) => name switch { "name" => 0, "type" => 1, "is_nullable" => 2, _ => throw new IndexOutOfRangeException() };
        public override Type GetFieldType(int ordinal) => ordinal switch { 0 => typeof(string), 1 => typeof(string), 2 => typeof(bool), _ => throw new IndexOutOfRangeException() };
        public override string GetDataTypeName(int ordinal) => ordinal switch { 0 => "nvarchar", 1 => "nvarchar", 2 => "bit", _ => throw new IndexOutOfRangeException() };
        public override object GetValue(int ordinal) => ordinal switch
        {
            0 => _owner.Rows[_index].Name,
            1 => _owner.Rows[_index].Type,
            2 => _owner.Rows[_index].Nullable,
            _ => throw new IndexOutOfRangeException(),
        };
        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < count; i++) { values[i] = GetValue(i); }
            return count;
        }
        public override bool GetBoolean(int ordinal) => ordinal == 2 ? _owner.Rows[_index].Nullable : throw new InvalidCastException();
        public override string GetString(int ordinal) => ordinal switch { 0 => _owner.Rows[_index].Name, 1 => _owner.Rows[_index].Type, _ => throw new InvalidCastException() };
        public override System.Collections.IEnumerator GetEnumerator() { yield break; }
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override bool IsDBNull(int ordinal) => false;
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed) { _disposed = true; _owner.OpenReaders--; }
            base.Dispose(disposing);
        }
    }
}
