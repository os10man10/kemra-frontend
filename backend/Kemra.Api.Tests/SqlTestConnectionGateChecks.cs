using System.Security.Principal;
using Kemra.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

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
            InitialCatalog = SqlTestConnectionGate.ApprovedVerificationDatabase,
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
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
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
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("not the approved isolated verification database", StringComparison.Ordinal));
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
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;Encrypt=False;TrustServerCertificate=False");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects duplicated or conflicting TrustServerCertificate setting", () =>
        {
            var result = SqlTestConnectionGate.Evaluate(
                "Data Source=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;TrustServerCertificate=True");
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
                "Addr=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            return Task.FromResult(!result.IsAccepted && result.Reason.Contains("is not allowed", StringComparison.Ordinal));
        });

        await checkAsync("SQL gate rejects duplicated database and server synonym keys", () =>
        {
            var duplicateDatabase = SqlTestConnectionGate.Evaluate(
                "Database=KemraDev;Data Source=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            var duplicateServer = SqlTestConnectionGate.Evaluate(
                "Server=OTHER-SERVER;Data Source=DESKTOP-OJ3U2B4;Initial Catalog=Kemra_Phase1_MSSQLSrv_20261211_SEC2605E;Integrated Security=True;Encrypt=True;TrustServerCertificate=False");
            return Task.FromResult(
                !duplicateDatabase.IsAccepted && duplicateDatabase.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal)
                && !duplicateServer.IsAccepted && duplicateServer.Reason.Contains("duplicated or conflicting", StringComparison.Ordinal));
        });

        // ---- Strictly isolated disposable-LocalDB test-only path ----
        const string allowedDs = "(localdb)\\KEMRA-P1-Verify";
        const string allowedDb = "Kemra_Phase1_Auth_20261210_A1B2C3D4";
        string Disposable(string ds = allowedDs, string db = allowedDb, string extra = "") =>
            $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False{extra}";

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
                $"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=False;Encrypt=True;TrustServerCertificate=False").IsAccepted));

        await checkAsync("Disposable LocalDB gate accepts another closed-purpose pattern name", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "Kemra_Phase1_Banners_20261210_Z9Y8X7W6")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects every denylisted retained/protected database", () =>
        {
            string[] retained =
            [
                "KemraDb",
                "Kemra_Phase1_Media_20261209",
                "Kemra_Phase1_Preupgrade_20261209_202012",
                "Kemra_Phase1_OwnerLock_20261210_R1",
                "Kemra_Phase1_OwnerLock_20261210_R2",
                "Kemra_Phase1_Banners_20261209_2024",
                "Kemra_Phase1_Banners_20261209_2028",
                "Kemra_Phase1_Banners_20261209_2037",
                "Kemra_Phase1_Banners_20261209_2038",
                "master",
            ];
            return Task.FromResult(retained.All(db => !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: db)).IsAccepted));
        });

        await checkAsync("Disposable LocalDB gate rejects non-pattern disposable names", () =>
        {
            string[] nonPattern =
            [
                "Kemra_Phase1_Auth_Test",
                "Kemra_Phase1_Auth_2026121_A1B2C3D4",
                "Kemra_Phase1_Other_20261210_A1B2C3D4",
                "Kemra_Phase1_Auth_20261210_A1B2C3D-",
                "Kemra_Phase1_Auth_20261210_A1B2C3D",
            ];
            return Task.FromResult(nonPattern.All(db => !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: db)).IsAccepted));
        });

        await checkAsync("Disposable LocalDB gate rejects unknown or duplicate keys", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: ";Timeout=30")).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: $";Server={allowedDs}")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects Encrypt=False, missing Encrypt, and TrustServerCertificate=True", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateDisposableLocalDb($"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=True;Encrypt=False;TrustServerCertificate=False").IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb($"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=True;TrustServerCertificate=False").IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb($"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=True;Encrypt=True;TrustServerCertificate=True").IsAccepted));

        await checkAsync("Disposable LocalDB gate accepts Encrypt=Mandatory as Encrypt=True", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateDisposableLocalDb(
                $"Data Source={allowedDs};Initial Catalog={allowedDb};Integrated Security=True;Encrypt=Mandatory;TrustServerCertificate=False").IsAccepted));

        await checkAsync("Disposable LocalDB gate does not count Encrypt/Trust inside a braced Application Name as explicit", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(
                "Data Source=" + allowedDs + ";Initial Catalog=" + allowedDb + ";Integrated Security=True;Application Name={a;Encrypt=True;TrustServerCertificate=False}").IsAccepted));

        await checkAsync("Disposable LocalDB gate does not count TrustServerCertificate inside a braced Application Name as explicit", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(
                "Data Source=" + allowedDs + ";Initial Catalog=" + allowedDb + ";Integrated Security=True;Encrypt=True;Application Name={a;TrustServerCertificate=False}").IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects unapproved synonyms", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: ";Trusted_Connection=True")).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: $";Address={allowedDs}")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects keys hidden in quoted/braced values and exact duplicates", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: ";Application Name='a{b;Timeout=30}'")).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(extra: ";Integrated Security=True")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects lowercase denylist name and non-ASCII digits", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "kemradev")).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(Disposable(db: "Kemra_Phase1_Auth_٢٠٢٦١٢١٠_A1B2C3D4")).IsAccepted));

        await checkAsync("Disposable LocalDB gate rejects missing explicit configuration (no fallback)", () =>
            Task.FromResult(!SqlTestConnectionGate.EvaluateDisposableLocalDb(null).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb("").IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb("   ").IsAccepted));

        await checkAsync("Original strict gate still rejects the disposable LocalDB target", () =>
            Task.FromResult(!SqlTestConnectionGate.Evaluate(Disposable()).IsAccepted));

        await checkAsync("Path-A gate accepts only the approved verification temp database and rejects retired/project/evidence names", () =>
        {
            string PathA(string db) =>
                $"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False";
            return Task.FromResult(
                SqlTestConnectionGate.Evaluate(PathA(SqlTestConnectionGate.ApprovedVerificationDatabase)).IsAccepted
                && !SqlTestConnectionGate.Evaluate(PathA(SqlTestConnectionGate.DocumentedTestDatabase)).IsAccepted
                && !SqlTestConnectionGate.Evaluate(PathA("KemraDev")).IsAccepted
                && !SqlTestConnectionGate.Evaluate(PathA("Kemra_Phase1_Disposable_20261210_PH01A001")).IsAccepted
                && !SqlTestConnectionGate.Evaluate(PathA("Kemra_Phase1_MSSQLSrv_20261210_PH01B001")).IsAccepted
                && !SqlTestConnectionGate.Evaluate(PathA("Kemra_Phase1_MSSQLSrv_20261211_SEC9999Z")).IsAccepted);
        });

        // ---- MSSQLSERVER default-instance disposable test-only path ----
        const string mssqlDb = "Kemra_Phase1_MSSQLSrv_20261210_PH01B001";
        string MssqlSrv(string ds = SqlTestConnectionGate.RequiredDataSource, string db = mssqlDb, string extra = "") =>
            $"Data Source={ds};Initial Catalog={db};Integrated Security=True;Encrypt=True;TrustServerCertificate=False{extra}";

        await checkAsync("MSSQLServer disposable gate accepts exact server + strict MSSQLSrv name", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv()).IsAccepted));

        await checkAsync("MSSQLServer disposable gate accepts case variation of server name", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv("desktop-oj3u2b4")).IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects wrong servers", () =>
        {
            string[] badServers =
            [
                "localhost",
                "127.0.0.1",
                "OTHER-PC",
                "DESKTOP-OJ3U2B4\\SQLEXPRESS",
                "DESKTOP-OJ3U2B4,1433",
                "tcp:DESKTOP-OJ3U2B4",
                "(localdb)\\KEMRA-P1-Verify",
            ];
            return Task.FromResult(badServers.All(ds => !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(ds)).IsAccepted));
        });

        await checkAsync("MSSQLServer disposable gate rejects reserved and protected database names", () =>
        {
            string[] reserved =
            [
                "KemraDev",
                "KemraDb",
                "KemraMigrationCheck_20261126",
                "Kemra_Phase1_Media_20261209",
                "Kemra_Phase1_OwnerLock_20261210_R1",
                "Kemra_Phase1_Banners_20261209_2024",
                "master",
                "kemradev",
            ];
            return Task.FromResult(reserved.All(db => !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(db: db)).IsAccepted));
        });

        await checkAsync("MSSQLServer disposable gate rejects LocalDB-pattern and non-pattern names", () =>
        {
            string[] badNames =
            [
                "Kemra_Phase1_Disposable_20261210_PH01A001",
                "Kemra_Phase1_Auth_20261210_A1B2C3D4",
                "Kemra_Phase1_MSSQLSrv_Test",
                "Kemra_Phase1_MSSQLSrv_2026121_PH01B001",
                "Kemra_Phase1_MSSQLSrv_20261210_PH01B00",
                "Kemra_Phase1_MSSQLSrv_20261210_PH01B0011",
                "Kemra_Phase1_MSSQLSrv_٢٠٢٦١٢١٠_PH01B001",
            ];
            return Task.FromResult(badNames.All(db => !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(db: db)).IsAccepted));
        });

        await checkAsync("MSSQLServer disposable gate rejects SQL authentication and IntegratedSecurity=false", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";User ID=sa;Password=x")).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(
                    $"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=False;Encrypt=True;TrustServerCertificate=False").IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects TLS violations", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable($"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;Encrypt=False;TrustServerCertificate=False").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable($"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;TrustServerCertificate=False").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable($"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;Encrypt=True;TrustServerCertificate=True").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable($"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;Encrypt=True").IsAccepted));

        await checkAsync("MSSQLServer disposable gate accepts Encrypt=Mandatory as Encrypt=True", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateMssqlServerDisposable(
                $"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;Encrypt=Mandatory;TrustServerCertificate=False").IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects unknown, duplicate, and synonym keys", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";Timeout=30")).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: $";Server={SqlTestConnectionGate.RequiredDataSource}")).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";Trusted_Connection=True")).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";Encrypt=False")).IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects AttachDBFilename and credential keys", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";AttachDBFilename=C:\\temp\\other.mdf")).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";User ID=")).IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects keys hidden in quoted/braced values", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable(
                    "Data Source=" + SqlTestConnectionGate.RequiredDataSource + ";Initial Catalog=" + mssqlDb + ";Integrated Security=True;Application Name={a;Encrypt=True;TrustServerCertificate=False}").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(MssqlSrv(extra: ";Application Name='a{b;Timeout=30}'")).IsAccepted));

        await checkAsync("MSSQLServer disposable gate rejects missing or malformed configuration (no fallback)", () =>
            Task.FromResult(
                !SqlTestConnectionGate.EvaluateMssqlServerDisposable(null).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable("").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable("   ").IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable("not-a-connection-string").IsAccepted));

        await checkAsync("MSSQLServer expected DB_ID validation accepts only positive integers", () =>
            Task.FromResult(SqlTestConnectionGate.EvaluateMssqlServerExpectedDbId("9").IsAccepted
                && SqlTestConnectionGate.EvaluateMssqlServerExpectedDbId(" 9 ").IsAccepted));

        await checkAsync("MSSQLServer expected DB_ID validation rejects missing or invalid values", () =>
        {
            string?[] invalid = [null, "", "   ", "abc", "0", "-1", "9.5", "9;DROP"];
            return Task.FromResult(invalid.All(v => !SqlTestConnectionGate.EvaluateMssqlServerExpectedDbId(v).IsAccepted));
        });

        await checkAsync("Other gates still reject the MSSQLServer disposable target", () =>
            Task.FromResult(
                !SqlTestConnectionGate.Evaluate(MssqlSrv()).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(MssqlSrv()).IsAccepted));

        // ---- Post-connection target verification (pure matching, no DB) ----
        const string migIdentity = "DESKTOP-OJ3U2B4\\KemraMigRunner";
        var expectation = new SqlTestConnectionGate.MssqlServerTargetExpectation(
            migIdentity, SqlTestConnectionGate.RequiredDataSource, mssqlDb, 9);

        await checkAsync("Post-connection matcher accepts the exact expected tuple", () =>
            Task.FromResult(SqlTestConnectionGate.MatchesMssqlServerTarget(
                expectation, migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, migIdentity, out _)));

        await checkAsync("Post-connection matcher accepts case variation of names", () =>
            Task.FromResult(SqlTestConnectionGate.MatchesMssqlServerTarget(
                expectation, migIdentity.ToLowerInvariant(), "desktop-oj3u2b4", mssqlDb.ToLowerInvariant(), 9,
                migIdentity.ToLowerInvariant(), migIdentity.ToLowerInvariant(), out _)));

        await checkAsync("Post-connection matcher rejects each mismatched field individually", () =>
        {
            bool M(string? wi, string? srv, string? dbn, int? id, string? ol, string? sn) =>
                SqlTestConnectionGate.MatchesMssqlServerTarget(expectation, wi, srv, dbn, id, ol, sn, out _);
            return Task.FromResult(
                !M("DESKTOP-OJ3U2B4\\dell", "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, migIdentity)
                && !M(migIdentity, "OTHER-PC", mssqlDb, 9, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", "KemraDev", 9, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 8, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 9, "DESKTOP-OJ3U2B4\\dell", migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, "DESKTOP-OJ3U2B4\\KemraTestRunner"));
        });

        await checkAsync("Post-connection matcher rejects null or empty fields", () =>
        {
            bool M(string? wi, string? srv, string? dbn, int? id, string? ol, string? sn) =>
                SqlTestConnectionGate.MatchesMssqlServerTarget(expectation, wi, srv, dbn, id, ol, sn, out _);
            return Task.FromResult(
                !M(null, "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, migIdentity)
                && !M(migIdentity, null, mssqlDb, 9, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", null, 9, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, null, migIdentity, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 9, null, migIdentity)
                && !M(migIdentity, "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, null)
                && !M("", "DESKTOP-OJ3U2B4", mssqlDb, 9, migIdentity, migIdentity));
        });

        await checkAsync("Post-connection matcher rejects unregistered UPN identity forms", () =>
            Task.FromResult(!SqlTestConnectionGate.MatchesMssqlServerTarget(
                expectation, "KemraMigRunner@DESKTOP-OJ3U2B4", "DESKTOP-OJ3U2B4", mssqlDb, 9,
                "KemraMigRunner@DESKTOP-OJ3U2B4", "KemraMigRunner@DESKTOP-OJ3U2B4", out _)));

        await checkAsync("Target expectation creation requires accepted string and valid pinned DB_ID", () =>
        {
            var ok = SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(
                migIdentity, MssqlSrv(), "9", out var exp, out _);
            var badDbId = SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(
                migIdentity, MssqlSrv(), "abc", out _, out _);
            var missingDbId = SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(
                migIdentity, MssqlSrv(), null, out _, out _);
            var rejectedString = SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(
                migIdentity, MssqlSrv(db: "KemraDev"), "9", out _, out _);
            var missingIdentity = SqlTestConnectionGate.TryCreateMssqlServerTargetExpectation(
                null, MssqlSrv(), "9", out _, out _);
            return Task.FromResult(ok && exp is not null && exp.ExpectedDbId == 9 && exp.ExpectedDatabaseName == mssqlDb
                && !badDbId && !missingDbId && !rejectedString && !missingIdentity);
        });

        await checkAsync("Pre-opened unverified connections are rejected; closed connections pass", () =>
        {
            var openStub = new StubDbConnection(System.Data.ConnectionState.Open);
            var closedStub = new StubDbConnection(System.Data.ConnectionState.Closed);
            var threw = false;
            try { SqlTestConnectionGate.EnsureConnectionNotPreOpened(openStub); }
            catch (InvalidOperationException) { threw = true; }
            SqlTestConnectionGate.EnsureConnectionNotPreOpened(closedStub);
            return Task.FromResult(threw);
        });

        await checkAsync("Verification interceptor rejects pre-opened connections at opening", () =>
        {
            var interceptor = new SqlTestConnectionGate.MssqlServerTargetVerificationInterceptor(expectation);
            var threw = false;
            try { interceptor.ConnectionOpening(new StubDbConnection(System.Data.ConnectionState.Open), null!, default); }
            catch (InvalidOperationException) { threw = true; }
            interceptor.ConnectionOpening(new StubDbConnection(System.Data.ConnectionState.Closed), null!, default);
            return Task.FromResult(threw);
        });

        // ---- Verified-options factory (string-only; no connection is opened) ----
        await checkAsync("Verified-options factory accepts exact string with current process identity and carries the interceptor", () =>
        {
            var current = WindowsIdentity.GetCurrent().Name;
            var exp = new SqlTestConnectionGate.MssqlServerTargetExpectation(current, SqlTestConnectionGate.RequiredDataSource, mssqlDb, 9);
            var ok = SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), exp, out var options, out _);
            if (!ok || options is null) { return Task.FromResult(false); }
            var rel = options.Extensions.OfType<CoreOptionsExtension>().SingleOrDefault();
            return Task.FromResult(rel is not null
                && rel.Interceptors.Count() == 1
                && rel.Interceptors.First() is SqlTestConnectionGate.MssqlServerTargetVerificationInterceptor);
        });

        await checkAsync("Verified-options factory builds a context whose connection string is the accepted string (no connection opened)", () =>
        {
            var current = WindowsIdentity.GetCurrent().Name;
            var exp = new SqlTestConnectionGate.MssqlServerTargetExpectation(current, SqlTestConnectionGate.RequiredDataSource, mssqlDb, 9);
            if (!SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), exp, out var options, out _)) { return Task.FromResult(false); }
            using var ctx = new KemraDbContext(options!);
            var expected = new SqlConnectionStringBuilder(MssqlSrv());
            var actual = new SqlConnectionStringBuilder(ctx.Database.GetConnectionString());
            return Task.FromResult(
                string.Equals(actual.DataSource, expected.DataSource, StringComparison.OrdinalIgnoreCase)
                && string.Equals(actual.InitialCatalog, expected.InitialCatalog, StringComparison.OrdinalIgnoreCase)
                && actual.IntegratedSecurity == expected.IntegratedSecurity
                && actual.Encrypt == expected.Encrypt
                && actual.TrustServerCertificate == expected.TrustServerCertificate);
        });

        await checkAsync("Verified-options factory rejects gate-invalid strings", () =>
        {
            var current = WindowsIdentity.GetCurrent().Name;
            var exp = new SqlTestConnectionGate.MssqlServerTargetExpectation(current, SqlTestConnectionGate.RequiredDataSource, mssqlDb, 9);
            return Task.FromResult(
                !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(null, exp, out var o1, out _) && o1 is null
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions("", exp, out _, out _)
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions("not-a-connection-string", exp, out _, out _)
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(db: "KemraDev"), exp, out _, out _)
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(ds: "OTHER-PC"), exp, out _, out _)
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(
                    $"Data Source={SqlTestConnectionGate.RequiredDataSource};Initial Catalog={mssqlDb};Integrated Security=True;Encrypt=False;TrustServerCertificate=False", exp, out _, out _));
        });

        await checkAsync("Verified-options factory rejects a different process identity", () =>
        {
            var exp = new SqlTestConnectionGate.MssqlServerTargetExpectation(
                "DESKTOP-OJ3U2B4\\DefinitelyNotTheCurrentUser", SqlTestConnectionGate.RequiredDataSource, mssqlDb, 9);
            var ok = SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), exp, out var options, out var reason);
            return Task.FromResult(!ok && options is null && reason.Contains("windows process identity mismatch", StringComparison.Ordinal));
        });

        await checkAsync("Verified-options factory rejects expectation/database mismatch and null expectation", () =>
        {
            var current = WindowsIdentity.GetCurrent().Name;
            var wrongDb = new SqlTestConnectionGate.MssqlServerTargetExpectation(
                current, SqlTestConnectionGate.RequiredDataSource, "Kemra_Phase1_MSSQLSrv_20261210_XXXXXXXX", 9);
            return Task.FromResult(
                !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), wrongDb, out _, out _)
                && !SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), null, out _, out _));
        });

        await checkAsync("Verified-options factory rejects non-positive expected DB_ID in expectation", () =>
        {
            var current = WindowsIdentity.GetCurrent().Name;
            var zeroDbId = new SqlTestConnectionGate.MssqlServerTargetExpectation(
                current, SqlTestConnectionGate.RequiredDataSource, mssqlDb, 0);
            var ok = SqlTestConnectionGate.TryCreateMssqlServerVerifiedOptions(MssqlSrv(), zeroDbId, out var options, out var reason);
            return Task.FromResult(!ok && options is null && reason.Contains("expected DB_ID must be a positive integer", StringComparison.Ordinal));
        });

        static SqlConnectionStringBuilder Batch1Builder() => new()
        {
            DataSource = SqlTestConnectionGate.RequiredDataSource,
            InitialCatalog = SqlTestConnectionGate.Batch1VerificationDatabase,
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false
        };

        await checkAsync("Batch1 gate accepts exact database/server/auth/TLS only for explicit party-sql suite", () =>
        {
            var valid = Batch1Builder().ConnectionString;
            return Task.FromResult(
                SqlTestConnectionGate.EvaluatePartySql(valid, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid, "party-model").IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid, null).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid, string.Empty).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid, "PARTY-SQL").IsAccepted);
        });

        await checkAsync("Batch1 gate is not reachable through Path A or disposable paths, and Path A DB is rejected by the new path", () =>
        {
            var batch1 = Batch1Builder().ConnectionString;
            var pathA = SafeBuilder().ConnectionString;
            return Task.FromResult(
                !SqlTestConnectionGate.Evaluate(batch1).IsAccepted
                && SqlTestConnectionGate.Evaluate(pathA).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(pathA, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(batch1).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(batch1).IsAccepted);
        });

        await checkAsync("Batch1 gate rejects suffix/prefix/wrong-server/remote/SQL-auth/TLS violations", () =>
        {
            var suffix = Batch1Builder(); suffix.InitialCatalog += "_Extra";
            var prefix = Batch1Builder(); prefix.InitialCatalog = "X" + prefix.InitialCatalog;
            var wrongServer = Batch1Builder(); wrongServer.DataSource = "OTHER-SERVER";
            var remote = Batch1Builder(); remote.DataSource = "sql.example.remote";
            var valid = Batch1Builder().ConnectionString;
            return Task.FromResult(
                !SqlTestConnectionGate.EvaluatePartySql(suffix.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(prefix.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(wrongServer.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(remote.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraBatch1Verification_20261212;User Id=sa;Password=secret;Encrypt=True;TrustServerCertificate=False",
                    SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraBatch1Verification_20261212;Integrated Security=True;Encrypt=False;TrustServerCertificate=False",
                    SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraBatch1Verification_20261212;Integrated Security=True;Encrypt=True;TrustServerCertificate=True",
                    SqlTestConnectionGate.PartySqlSuiteName).IsAccepted);
        });

        await checkAsync("Batch1 gate rejects missing TLS settings, duplicate/extra keys, and malformed strings", () =>
        {
            var noEncrypt = Batch1Builder(); noEncrypt.Remove("Encrypt");
            var noTrust = Batch1Builder(); noTrust.Remove("TrustServerCertificate");
            var valid = Batch1Builder().ConnectionString;
            return Task.FromResult(
                !SqlTestConnectionGate.EvaluatePartySql(noEncrypt.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(noTrust.ConnectionString, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid + ";Timeout=30", SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(valid + ";Database=KemraBatch1Verification_20261212", SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql("not a connection string", SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(string.Empty, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted);
        });

        static SqlConnectionStringBuilder Ph02Builder() => new()
        {
            DataSource = SqlTestConnectionGate.RequiredDataSource,
            InitialCatalog = SqlTestConnectionGate.Ph02VerificationDatabase,
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false
        };

        await checkAsync("PH02 gate accepts exact database/server/auth/TLS only for explicit ph02-sql suite", () =>
        {
            var valid = Ph02Builder().ConnectionString;
            return Task.FromResult(
                SqlTestConnectionGate.EvaluatePh02Sql(valid, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(valid, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(valid, null).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(valid, string.Empty).IsAccepted);
        });

        await checkAsync("PH02 gate is unreachable via Path A/Batch1/disposable paths and vice versa", () =>
        {
            var ph02 = Ph02Builder().ConnectionString;
            var batch1 = Batch1Builder().ConnectionString;
            var pathA = SafeBuilder().ConnectionString;
            return Task.FromResult(
                !SqlTestConnectionGate.Evaluate(ph02).IsAccepted
                && !SqlTestConnectionGate.EvaluatePartySql(ph02, SqlTestConnectionGate.PartySqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(batch1, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(pathA, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluateMssqlServerDisposable(ph02).IsAccepted
                && !SqlTestConnectionGate.EvaluateDisposableLocalDb(ph02).IsAccepted);
        });

        await checkAsync("PH02 gate rejects suffix/prefix/wrong-server/remote/SQL-auth/TLS violations", () =>
        {
            var suffix = Ph02Builder(); suffix.InitialCatalog += "_Extra";
            var prefix = Ph02Builder(); prefix.InitialCatalog = "X" + prefix.InitialCatalog;
            var wrongServer = Ph02Builder(); wrongServer.DataSource = "OTHER-SERVER";
            var remote = Ph02Builder(); remote.DataSource = "sql.example.remote";
            return Task.FromResult(
                !SqlTestConnectionGate.EvaluatePh02Sql(suffix.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(prefix.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(wrongServer.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(remote.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraPH02Verification_20261212;User Id=sa;Password=secret;Encrypt=True;TrustServerCertificate=False",
                    SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraPH02Verification_20261212;Integrated Security=True;Encrypt=False;TrustServerCertificate=False",
                    SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(
                    "Server=DESKTOP-OJ3U2B4;Database=KemraPH02Verification_20261212;Integrated Security=True;Encrypt=True;TrustServerCertificate=True",
                    SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted);
        });

        await checkAsync("PH02 gate rejects missing TLS settings, duplicate/extra keys, and malformed strings", () =>
        {
            var noEncrypt = Ph02Builder(); noEncrypt.Remove("Encrypt");
            var noTrust = Ph02Builder(); noTrust.Remove("TrustServerCertificate");
            var valid = Ph02Builder().ConnectionString;
            return Task.FromResult(
                !SqlTestConnectionGate.EvaluatePh02Sql(noEncrypt.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(noTrust.ConnectionString, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(valid + ";Timeout=30", SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(valid + ";Database=KemraPH02Verification_20261212", SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql("not a connection string", SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted
                && !SqlTestConnectionGate.EvaluatePh02Sql(string.Empty, SqlTestConnectionGate.Ph02SqlSuiteName).IsAccepted);
        });
    }

    private sealed class StubDbConnection(System.Data.ConnectionState state) : System.Data.Common.DbConnection
    {
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => string.Empty;
        public override string DataSource => string.Empty;
        public override string ServerVersion => string.Empty;
        public override System.Data.ConnectionState State => state;
        public override void Open() { }
        public override void Close() { }
        public override void ChangeDatabase(string databaseName) { }
        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override System.Data.Common.DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
