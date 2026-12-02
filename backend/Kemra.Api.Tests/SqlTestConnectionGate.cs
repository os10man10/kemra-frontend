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
        catch (ArgumentException)
        {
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
