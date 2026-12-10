using System.Data.Common;
using Microsoft.Data.SqlClient;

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
    internal const string RequiredDataSource = "DESKTOP-OJ3U2B4";

    // ---- Strictly isolated disposable-LocalDB test-only path (separate from the gate above). ----
    /// <summary>Explicit test-only env var; no fallback to application ConnectionStrings:Kemra.</summary>
    internal const string DisposableTestConnectionSetting = "KEMRA_DISPOSABLE_LOCALDB_TEST_CONNECTION";
    /// <summary>Exact required LocalDB instance name (normalized). No other LocalDB instance is accepted.</summary>
    internal const string DisposableLocalDbInstance = "(localdb)\\KEMRA-P1-Verify";
    /// <summary>Disposable databases must start with this prefix; nothing else is accepted.</summary>
    internal const string DisposableDatabasePrefix = "Kemra_Phase1_";

    /// <summary>
    /// Test-only acceptance for a genuinely isolated SQL Server LocalDB instance created for this
    /// phase. Fail-closed: accepts ONLY <see cref="DisposableLocalDbInstance"/> +
    /// <see cref="DisposableDatabasePrefix"/>, integrated auth, no username/password, no remote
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
        catch (ArgumentException)
        {
            return SqlTestConnectionGateResult.Reject($"{DisposableTestConnectionSetting} is not a valid SQL connection setting");
        }

        // DataSource: exact normalized match for the one disposable LocalDB instance.
        var dataSource = NormalizeLocalDbDataSource(builder.DataSource);
        if (!string.Equals(dataSource, DisposableLocalDbInstance, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject($"DataSource must be exactly {DisposableLocalDbInstance}");
        }

        // Database: required disposable prefix; reject forbidden/existing/empty.
        var database = builder.InitialCatalog?.Trim() ?? string.Empty;
        if (database.Length == 0
            || !database.StartsWith(DisposableDatabasePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject($"database must start with {DisposableDatabasePrefix}");
        }
        if (string.Equals(database, DocumentedTestDatabase, StringComparison.OrdinalIgnoreCase)
            || string.Equals(database, "KemraDev", StringComparison.OrdinalIgnoreCase)
            || string.Equals(database, "master", StringComparison.OrdinalIgnoreCase)
            || string.Equals(database, "tempdb", StringComparison.OrdinalIgnoreCase)
            || string.Equals(database, "model", StringComparison.OrdinalIgnoreCase)
            || string.Equals(database, "msdb", StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("forbidden or system database name");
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

        return SqlTestConnectionGateResult.Accept(dedicatedConnection);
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

        if (!string.Equals(builder.InitialCatalog, DocumentedTestDatabase, StringComparison.OrdinalIgnoreCase))
        {
            return SqlTestConnectionGateResult.Reject("the configured database is not the documented separate test database");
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
