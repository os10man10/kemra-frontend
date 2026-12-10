using Microsoft.Data.SqlClient;

namespace Kemra.Api.Tests;

/// <summary>
/// Isolated non-SQL checks for the shared SQL integration-test connection gate.
/// No database connection is opened.
/// </summary>
internal static class SqlTestConnectionGateChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        static SqlConnectionStringBuilder SafeBuilder() => new()
        {
            DataSource = SqlTestConnectionGate.RequiredDataSource,
            InitialCatalog = SqlTestConnectionGate.DocumentedTestDatabase,
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false
        };

        await checkAsync("SQL gate accepts the exact safe policy", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(SafeBuilder().ConnectionString);
            return Task.FromResult(result.IsAccepted && !string.IsNullOrWhiteSpace(result.ConnectionString));
        });

        await checkAsync("Explicit Encrypt=True;TrustServerCertificate=False is accepted", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            return Task.FromResult(result.IsAccepted);
        });

        await checkAsync("Missing Encrypt is rejected", () =>
        {
            var builder = SafeBuilder();
            builder.Remove("Encrypt");
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("Encrypt must be explicitly set to true", StringComparison.Ordinal));
        });

        await checkAsync("Missing TrustServerCertificate is rejected", () =>
        {
            var builder = SafeBuilder();
            builder.Remove("TrustServerCertificate");
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("TrustServerCertificate must be explicitly set to false", StringComparison.Ordinal));
        });

        await checkAsync("Both missing TLS settings are rejected", () =>
        {
            var builder = SafeBuilder();
            builder.Remove("Encrypt");
            builder.Remove("TrustServerCertificate");
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted);
        });

        await checkAsync("SQL gate rejects missing connection string", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(null);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("is not configured", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects malformed connection string", () =>
        {
            var result = SqlTestConnectionGate.Evaluate("not-a-connection-string");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("not a valid SQL connection setting", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects wrong server", () =>
        {
            var builder = SafeBuilder();
            builder.DataSource = "OTHER-SERVER";
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("DataSource must be", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects wrong database", () =>
        {
            var builder = SafeBuilder();
            builder.InitialCatalog = "KemraDev";
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("not the documented separate test database", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects SQL authentication instead of Windows Integrated Authentication", () =>
        {
            var builder = SafeBuilder();
            builder.IntegratedSecurity = false;
            builder.UserID = "sa";
            builder.Password = "secret";
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted
                && (result.Reason.Contains("IntegratedSecurity must be true", StringComparison.Ordinal)
                    || result.Reason.Contains("SQL authentication credentials must not be supplied", StringComparison.Ordinal)));
        });

        await checkAsync("SQL gate rejects supplied SQL username/password", () =>
        {
            var builder = SafeBuilder();
            builder.UserID = "sa";
            builder.Password = "secret";
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("SQL authentication credentials must not be supplied", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects Encrypt=False", () =>
        {
            var builder = SafeBuilder();
            builder.Encrypt = SqlConnectionEncryptOption.Optional;
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("Encrypt must be true", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects TrustServerCertificate=True", () =>
        {
            var builder = SafeBuilder();
            builder.TrustServerCertificate = true;
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("TrustServerCertificate must be false", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects invalid transport-security setting Encrypt=Optional", () =>
        {
            // Optional maps to disabled encryption in Microsoft.Data.SqlClient.
            var builder = SafeBuilder();
            builder.Encrypt = SqlConnectionEncryptOption.Optional;
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("Encrypt must be true", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects duplicated or conflicting Encrypt setting", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;Encrypt=False;TrustServerCertificate=False");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects duplicated or conflicting TrustServerCertificate setting", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;TrustServerCertificate=True");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate accepts Application Name alongside the allowed keys", () =>
        {
            var builder = SafeBuilder();
            builder.ApplicationName = "KEMRA_SQL_TEST";
            var result = SqlTestConnectionGate.Evaluate(builder.ConnectionString);
            return Task.FromResult(result.IsAccepted);
        });

        await checkAsync("SQL gate rejects AttachDBFilename even when every other setting is valid", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                SafeBuilder().ConnectionString + ";AttachDBFilename=C:\\temp\\other.mdf");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("is not allowed", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects other known SqlClient keys outside the whitelist", () =>
        {
            var timeout = SqlTestConnectionGate.Evaluate(SafeBuilder().ConnectionString + ";Timeout=30");
            var workstation = SqlTestConnectionGate.Evaluate(SafeBuilder().ConnectionString + ";Workstation ID=OTHER-PC");
            var emptyUser = SqlTestConnectionGate.Evaluate(SafeBuilder().ConnectionString + ";User ID=");
            return Task.FromResult(
                !timeout.IsAccepted && timeout.Reason.Contains("is not allowed", StringComparison.Ordinal)
                && !workstation.IsAccepted && workstation.Reason.Contains("is not allowed", StringComparison.Ordinal)
                && !emptyUser.IsAccepted && emptyUser.Reason.Contains("is not allowed", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects unlisted server aliases", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                "Addr=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("is not allowed", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects duplicated database and server synonym keys", () =>
        {
            var duplicateDatabase = SqlTestConnectionGate.Evaluate(
                "Database=KemraDev;Data Source=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            var duplicateServer = SqlTestConnectionGate.Evaluate(
                "Server=OTHER-SERVER;Data Source=DESKTOP-OJ3U2B4;Initial Catalog=KemraMigrationCheck_20261126;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            return Task.FromResult(
                !duplicateDatabase.IsAccepted && duplicateDatabase.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal)
                && !duplicateServer.IsAccepted && duplicateServer.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal));
        });

        // ---- Strictly isolated disposable-LocalDB test-only path ----
        const string allowedDs = "(localdb)\\KEMRA-P1-Verify";
        const string allowedDb = "Kemra_Phase1_Auth_Test";
        string Disposable(string ds = allowedDs, string db = allowedDb, string extra = "") =>
            $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=False{extra}";

        await checkAsync("Disposable LocalDB gate accepts exact instance + approved prefix", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable()).IsAccepted));

        await checkAsync("Disposable LocalDB gate accepts case variation of instance name", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable("(LocalDB)\\kemra-p1-verify")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects wrong LocalDB instance", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable("(localdb)\\MSSQLLocalDB")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects wrong database prefix", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "Kemra_Production")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects forbidden historical database", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "KemraMigrationCheck_20261126")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects KemraDev", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "KemraDev")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects remote server", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable("DESKTOP-OJ3U2B4")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects remote IP server", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable("192.168.1.10,1433")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects SQL username/password", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: ";User ID=sa;Password=x")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects IntegratedSecurity=false", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(
                $"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=False;Encrypt=False").IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects missing explicit configuration (no fallback)", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(null).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb("").IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb("   ").IsAccepted));

        await checkAsync("Original strict gate still rejects the disposable LocalDB target", () =>
            Task.FromResult(!SqlTestConnectionGate.Evaluate(Disposable()).IsAccepted));
    }
}
