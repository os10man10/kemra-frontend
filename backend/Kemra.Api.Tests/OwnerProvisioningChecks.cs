using Kemra.Api;

namespace Kemra.Api.Tests;

/// <summary>
/// Dependency-free checks for the local Owner provisioning command. They cover command-line
/// parsing, the Development/KemraDev/local-target guard, interactive input validation and
/// password redaction; the Identity store work is intentionally not exercised here because it
/// needs a disposable database.
/// </summary>
public static class OwnerProvisioningChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("Normal API startup keeps its arguments and is not a provisioning run", () =>
        {
            string[] normalArgs = ["--urls", "http://127.0.0.1:5080"];
            var parsed = AdminOwnerProvisioning.ParseCommand(normalArgs);

            return Task.FromResult(
                parsed.Mode == ProvisionCommandMode.Normal
                && ReferenceEquals(parsed.AppArguments, normalArgs)
                && parsed.Error is null);
        });

        await checkAsync("--provision-owner is recognized only as the single explicit argument", () =>
        {
            var provision = AdminOwnerProvisioning.ParseCommand([AdminOwnerProvisioning.CommandArgument]);
            var withExtra = AdminOwnerProvisioning.ParseCommand(
                [AdminOwnerProvisioning.CommandArgument, "--password=secret"]);
            var withValue = AdminOwnerProvisioning.ParseCommand(
                [AdminOwnerProvisioning.CommandArgument + "=true"]);

            return Task.FromResult(
                provision.Mode == ProvisionCommandMode.Provision
                && provision.AppArguments.Length == 0
                && withExtra.Mode == ProvisionCommandMode.Invalid
                && withExtra.Error is not null
                && !withExtra.Error.Contains("secret", StringComparison.Ordinal)
                && withValue.Mode == ProvisionCommandMode.Invalid);
        });

        await checkAsync("Provisioning is refused unless the environment is Development, the database is KemraDev and the source is local", () =>
        {
            const string machine = "BUILD-HOST-42";

            var production = AdminOwnerProvisioning.GetTargetRejection("Production", "KemraDev", ".", machine);
            var otherDatabase = AdminOwnerProvisioning.GetTargetRejection("Development", "KemraDb", ".", machine);
            var remoteServer = AdminOwnerProvisioning.GetTargetRejection(
                "Development", "KemraDev", "sql.example.com", machine);
            var localTarget = AdminOwnerProvisioning.GetTargetRejection("Development", "KemraDev", ".", machine);
            var lowercaseEnvironment = AdminOwnerProvisioning.GetTargetRejection(
                "development", "KemraDev", "localhost", machine);

            return Task.FromResult(
                production is not null
                && otherDatabase is not null
                && remoteServer is not null
                && !remoteServer.Contains("sql.example.com", StringComparison.Ordinal)
                && localTarget is null
                && lowercaseEnvironment is null
                && AdminOwnerProvisioning.GetTargetRejection(null, "KemraDev", ".", machine) is not null
                && AdminOwnerProvisioning.GetTargetRejection("Development", null, ".", machine) is not null
                && AdminOwnerProvisioning.GetTargetRejection("Development", "KemraDev", null, machine) is not null);
        });

        await checkAsync("Only local aliases and the runtime machine name are accepted connection sources", () =>
        {
            const string machine = "BUILD-HOST-42";

            string[] accepted =
            [
                ".",
                "(local)",
                "LOCALHOST",
                "127.0.0.1",
                "::1",
                "[::1]",
                "BUILD-HOST-42",
                "build-host-42",
                @".\SQLEXPRESS",
                @"(local)\SQLEXPRESS",
                @"BUILD-HOST-42\SQLEXPRESS",
                "tcp:127.0.0.1,1433",
                "localhost,1433",
                "[::1]:1433"
            ];

            string[] rejected =
            [
                "sql.example.com",
                "192.168.1.10",
                "REMOTE-HOST",
                @"REMOTE-HOST\SQLEXPRESS",
                @"(localdb)\MSSQLLocalDB",
                "",
                "   "
            ];

            return Task.FromResult(
                accepted.All(source => AdminOwnerProvisioning.IsLocalDataSource(source, machine))
                && rejected.All(source => !AdminOwnerProvisioning.IsLocalDataSource(source, machine))
                && !AdminOwnerProvisioning.IsLocalDataSource(null, machine)
                && !AdminOwnerProvisioning.IsLocalDataSource(".", null));
        });

        await checkAsync("Database confirmation requires the exact configured name", () =>
        {
            return Task.FromResult(
                AdminOwnerProvisioning.IsDatabaseConfirmationMatch("KemraDev", "KemraDev")
                && AdminOwnerProvisioning.IsDatabaseConfirmationMatch("  KemraDev  ", "KemraDev")
                && !AdminOwnerProvisioning.IsDatabaseConfirmationMatch("kemradev", "KemraDev")
                && !AdminOwnerProvisioning.IsDatabaseConfirmationMatch("KemraDev2", "KemraDev")
                && !AdminOwnerProvisioning.IsDatabaseConfirmationMatch("", "KemraDev")
                && !AdminOwnerProvisioning.IsDatabaseConfirmationMatch(null, "KemraDev"));
        });

        await checkAsync("Cancelling the database confirmation stops before any credential prompt", async () =>
        {
            var cancelled = new FakeProvisioningConsole([null], []);
            var cancelledRequest = await AdminOwnerProvisioning.ReadRequestAsync(
                cancelled, "test-server", "KemraDev");

            var empty = new FakeProvisioningConsole([""], []);
            var emptyRequest = await AdminOwnerProvisioning.ReadRequestAsync(
                empty, "test-server", "KemraDev");

            return cancelledRequest is null
                && emptyRequest is null
                && cancelled.ReadLineCount == 1
                && cancelled.ReadSecretCount == 0
                && empty.ReadLineCount == 1
                && empty.ReadSecretCount == 0;
        });

        await checkAsync("Invalid email stops before the password is read", async () =>
        {
            var console = new FakeProvisioningConsole(["KemraDev", "not-an-email"], []);
            var request = await AdminOwnerProvisioning.ReadRequestAsync(console, "test-server", "KemraDev");

            return request is null
                && console.ReadSecretCount == 0
                && console.Output.Any(line => line.Contains("valid email", StringComparison.Ordinal));
        });

        await checkAsync("Empty or mismatched password is rejected without writing anything", async () =>
        {
            var empty = new FakeProvisioningConsole(["KemraDev", "owner@example.com"], ["", ""]);
            var emptyRequest = await AdminOwnerProvisioning.ReadRequestAsync(empty, "test-server", "KemraDev");

            var mismatch = new FakeProvisioningConsole(
                ["KemraDev", "owner@example.com"], ["Secret1234!A", "Secret1245!A"]);
            var mismatchRequest = await AdminOwnerProvisioning.ReadRequestAsync(
                mismatch, "test-server", "KemraDev");

            return emptyRequest is null
                && mismatchRequest is null
                && empty.Output.Any(line => line.Contains("required", StringComparison.Ordinal))
                && mismatch.Output.Any(line => line.Contains("did not match", StringComparison.Ordinal))
                && !string.Join("\n", empty.Output).Contains("Secret123!", StringComparison.Ordinal)
                && !string.Join("\n", mismatch.Output).Contains("Secret1234!A", StringComparison.Ordinal)
                && !string.Join("\n", mismatch.Output).Contains("Secret1245!A", StringComparison.Ordinal);
        });

        await checkAsync("A shorter-than-12 owner password is rejected before any store write", async () =>
        {
            var console = new FakeProvisioningConsole(
                ["KemraDev", "owner@example.com"], ["Short1!", "Short1!"]);
            var request = await AdminOwnerProvisioning.ReadRequestAsync(console, "test-server", "KemraDev");

            return request is null
                && console.ReadSecretCount == 2
                && console.Output.Any(line => line.Contains("at least 12 characters", StringComparison.Ordinal))
                && !string.Join("\n", console.Output).Contains("Short1!", StringComparison.Ordinal);
        });

        await checkAsync("Valid input is collected through hidden reads and never echoed", async () =>
        {
            const string password = "S3cret!pass2026";
            var console = new FakeProvisioningConsole(
                ["KemraDev", "  owner@example.com  "], [password, password]);

            var request = await AdminOwnerProvisioning.ReadRequestAsync(console, "test-server", "KemraDev");
            var captured = string.Join("\n", console.Output);

            return request is not null
                && request.Email == "owner@example.com"
                && request.Password == password
                && console.ReadSecretCount == 2
                && !captured.Contains(password, StringComparison.Ordinal)
                && !request.ToString().Contains(password, StringComparison.Ordinal)
                && request.ToString().Contains("[redacted]", StringComparison.Ordinal);
        });

        await checkAsync("--provision-owner-production is recognized only as the single explicit argument and Development parsing is unchanged", () =>
        {
            var production = AdminOwnerProvisioning.ParseCommand([AdminOwnerProvisioning.ProductionCommandArgument]);
            var productionExtra = AdminOwnerProvisioning.ParseCommand(
                [AdminOwnerProvisioning.ProductionCommandArgument, "--password=secret"]);
            var productionWithValue = AdminOwnerProvisioning.ParseCommand(
                [AdminOwnerProvisioning.ProductionCommandArgument + "=true"]);
            var development = AdminOwnerProvisioning.ParseCommand([AdminOwnerProvisioning.CommandArgument]);

            return Task.FromResult(
                production.Mode == ProvisionCommandMode.ProvisionProduction
                && production.AppArguments.Length == 0
                && production.Error is null
                && productionExtra.Mode == ProvisionCommandMode.Invalid
                && productionExtra.Error is not null
                && !productionExtra.Error.Contains("secret", StringComparison.Ordinal)
                && productionWithValue.Mode == ProvisionCommandMode.Invalid
                && development.Mode == ProvisionCommandMode.Provision);
        });

        await checkAsync("Production provisioning is refused unless the environment is explicitly Production and both expected settings match", () =>
        {
            static string? Gate(string? env, string? expectedDb, string? expectedSource, string? db, string? source, bool redirected) =>
                AdminOwnerProvisioning.GetProductionTargetRejection(env, expectedDb, expectedSource, db, source, redirected);

            var valid = Gate("Production", "KemraProd", "sql.example.com", "KemraProd", "sql.example.com", false);
            var lowercaseEnv = Gate("production", "KemraProd", "sql.example.com", "KemraProd", "sql.example.com", false);
            var tcpAndCaseSource = Gate("Production", "KemraProd", "SQL.Example.COM,1433", "KemraProd", "tcp:sql.example.com,1433", false);
            var dbMismatch = Gate("Production", "KemraProd", "sql.example.com", "OtherDb", "sql.example.com", false);
            var sourceMismatch = Gate("Production", "KemraProd", "sql.example.com", "KemraProd", "evil.example.com", false);

            return Task.FromResult(
                valid is null
                && lowercaseEnv is null
                && tcpAndCaseSource is null
                && Gate("Development", "KemraProd", "sql.example.com", "KemraProd", "sql.example.com", false) is not null
                && Gate(null, "KemraProd", "sql.example.com", "KemraProd", "sql.example.com", false) is not null
                && Gate("Production", null, "sql.example.com", "KemraProd", "sql.example.com", false) is not null
                && Gate("Production", "   ", "sql.example.com", "KemraProd", "sql.example.com", false) is not null
                && Gate("Production", "KemraProd", null, "KemraProd", "sql.example.com", false) is not null
                && Gate("Production", "KemraProd", "sql.example.com", null, "sql.example.com", false) is not null
                && Gate("Production", "KemraProd", "sql.example.com", "KemraProd", "", false) is not null
                && dbMismatch is not null
                && !dbMismatch.Contains("OtherDb", StringComparison.Ordinal)
                && !dbMismatch.Contains("KemraProd", StringComparison.Ordinal)
                && sourceMismatch is not null
                && !sourceMismatch.Contains("evil.example.com", StringComparison.Ordinal)
                && !sourceMismatch.Contains("sql.example.com", StringComparison.Ordinal)
                && Gate("Production", "KemraProd", "sql.example.com", "KemraProd", "sql.example.com", true) is not null);
        });

        await checkAsync("Production data-source matching trims and strips tcp: but keeps instance and port significant", () =>
        {
            return Task.FromResult(
                AdminOwnerProvisioning.IsExpectedDataSourceMatch("  sql.example.com  ", "sql.example.com")
                && AdminOwnerProvisioning.IsExpectedDataSourceMatch("tcp:sql.example.com", "SQL.EXAMPLE.COM")
                && !AdminOwnerProvisioning.IsExpectedDataSourceMatch("sql.example.com,1433", "sql.example.com")
                && !AdminOwnerProvisioning.IsExpectedDataSourceMatch(@"sql.example.com\PROD", "sql.example.com")
                && !AdminOwnerProvisioning.IsExpectedDataSourceMatch(null, "sql.example.com")
                && !AdminOwnerProvisioning.IsExpectedDataSourceMatch("sql.example.com", null));
        });

        await checkAsync("Development provisioning target stays Development/KemraDev-only (production path stays separate)", () =>
        {
            const string machine = "BUILD-HOST-42";

            return Task.FromResult(
                AdminOwnerProvisioning.GetTargetRejection(
                    AdminOwnerProvisioning.RequiredProductionEnvironmentName, "KemraProd", "sql.example.com", machine) is not null
                && AdminOwnerProvisioning.GetTargetRejection("Development", "KemraDev", ".", machine) is null
                && AdminOwnerProvisioning.GetProductionTargetRejection(
                    AdminOwnerProvisioning.RequiredEnvironmentName, "KemraDev", ".", "KemraDev", ".", false) is not null);
        });

        await checkAsync("Production provisioning declares a database-wide first-owner lock (runtime behavior needs SQL Server)", () =>
        {
            // No-database slice only: the exclusive, transaction-owned sp_getapplock
            // resource and timeout actually used inside the provisioning transaction.
            // Cross-process exclusion itself is proven only against a real SQL Server
            // (disposable-database suites), never claimed by this check.
            return Task.FromResult(
                AdminOwnerProvisioning.FirstOwnerLockResource == "Kemra.FirstOwnerProvisioning"
                && AdminOwnerProvisioning.FirstOwnerLockTimeoutMilliseconds == 30000);
        });

        await checkAsync("Production applock command timeout stays clearly above the lock timeout", () =>
        {
            // No-database proof of the configured relationship only: the client command
            // timeout used by the applock call (45s) must exceed the server-side lock
            // timeout (30s) so a contended wait surfaces rc=-1 instead of a client
            // command-timeout exception. Runtime behavior needs SQL Server.
            return Task.FromResult(
                AdminOwnerProvisioning.FirstOwnerLockCommandTimeoutSeconds == 45
                && AdminOwnerProvisioning.FirstOwnerLockCommandTimeoutSeconds * 1000
                    > AdminOwnerProvisioning.FirstOwnerLockTimeoutMilliseconds + 5000);
        });
    }

    private sealed class FakeProvisioningConsole : IProvisioningConsole
    {
        private readonly Queue<string?> _lines;
        private readonly Queue<string?> _secrets;

        public FakeProvisioningConsole(IEnumerable<string?> lines, IEnumerable<string?> secrets)
        {
            _lines = new Queue<string?>(lines);
            _secrets = new Queue<string?>(secrets);
        }

        public List<string> Output { get; } = [];

        public int ReadLineCount { get; private set; }

        public int ReadSecretCount { get; private set; }

        public void WriteLine(string message) => Output.Add(message);

        public string? ReadLine(string prompt)
        {
            ReadLineCount++;
            Output.Add(prompt);
            return _lines.Count > 0 ? _lines.Dequeue() : null;
        }

        public string? ReadSecret(string prompt)
        {
            ReadSecretCount++;
            Output.Add(prompt);
            return _secrets.Count > 0 ? _secrets.Dequeue() : null;
        }
    }
}
