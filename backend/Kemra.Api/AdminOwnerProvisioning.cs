using System.Data;
using System.Net.Mail;
using System.Text;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api;

/// <summary>How the process was asked to start.</summary>
public enum ProvisionCommandMode
{
    Normal,
    Provision,
    Invalid
}

/// <summary>
/// Parsed command line. Only the explicit <c>--provision-owner</c> switch may enable
/// provisioning; credentials are never accepted as arguments.
/// </summary>
public readonly record struct ProvisionCommand(
    ProvisionCommandMode Mode,
    string[] AppArguments,
    string? Error);

/// <summary>
/// Local-only command that creates the first Owner account. It is not mapped to HTTP and
/// it never runs during normal API startup.
/// </summary>
public static class AdminOwnerProvisioning
{
    public const string CommandArgument = "--provision-owner";

    /// <summary>The command is intentionally limited to the local development database.</summary>
    public const string RequiredEnvironmentName = "Development";

    public const string RequiredDatabaseName = "KemraDev";

    private const string CredentialsOnCommandLineError =
        "The --provision-owner command must be the only argument. Credentials are read interactively and are never accepted on the command line.";

    /// <summary>Serializes provisioning attempts in this process; database uniqueness/serializable transaction remains required.</summary>
    private static readonly SemaphoreSlim ProvisioningGate = new(1, 1);

    /// <summary>
    /// Recognizes only the bare switch. A missing switch leaves the API untouched; an
    /// attempted switch with extra arguments is rejected instead of silently starting the API.
    /// </summary>
    public static ProvisionCommand ParseCommand(string[] args)
    {
        var attempted = args.Any(argument =>
            argument.StartsWith(CommandArgument, StringComparison.Ordinal));

        if (!attempted)
        {
            return new ProvisionCommand(ProvisionCommandMode.Normal, args, null);
        }

        if (args.Length == 1 && string.Equals(args[0], CommandArgument, StringComparison.Ordinal))
        {
            return new ProvisionCommand(ProvisionCommandMode.Provision, [], null);
        }

        return new ProvisionCommand(ProvisionCommandMode.Invalid, [], CredentialsOnCommandLineError);
    }

    /// <summary>Runs the provisioning command and returns a process exit code.</summary>
    public static async Task<int> RunAsync(ProvisionCommand command, IProvisioningConsole? console = null)
    {
        console ??= new SystemProvisioningConsole();

        await ProvisioningGate.WaitAsync();
        try
        {
            return await RunCoreAsync(command, console);
        }
        catch (Exception)
        {
            // Never surface SQL, connection or transaction details from this local command.
            console.WriteLine("Owner provisioning failed. Verify the database state before retrying.");
            return 1;
        }
        finally
        {
            ProvisioningGate.Release();
        }
    }

    private static async Task<int> RunCoreAsync(ProvisionCommand command, IProvisioningConsole console)
    {
        await using var app = KemraApi.CreateApp(command.AppArguments);
        using var scope = app.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<KemraDbContext>();
        var connection = db.Database.GetDbConnection();
        var serverName = connection.DataSource.Trim();
        var databaseName = connection.Database.Trim();

        if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(databaseName))
        {
            console.WriteLine(
                "ConnectionStrings:Kemra is not configured for this process. Set it for this command only, then retry.");
            return 1;
        }

        var targetRejection = GetTargetRejection(
            app.Environment.EnvironmentName,
            databaseName,
            serverName,
            Environment.MachineName);
        if (targetRejection is not null)
        {
            console.WriteLine(targetRejection);
            return 1;
        }

        ProvisioningRequest? request;
        try
        {
            request = await ReadRequestAsync(console, serverName, databaseName);
        }
        catch (Exception)
        {
            console.WriteLine("Could not read interactive input. Nothing was changed.");
            return 1;
        }

        if (request is null)
        {
            return 2;
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();

        var outcome = await ProvisionAsync(db, users, roles, request);
        console.WriteLine(outcome.Message);
        return outcome.Succeeded ? 0 : 3;
    }

    /// <summary>
    /// Collects the target confirmation and credentials. Pure console interaction so it can
    /// be checked without a database; it writes only fixed prompts, never the password.
    /// </summary>
    public static Task<ProvisioningRequest?> ReadRequestAsync(
        IProvisioningConsole console,
        string serverName,
        string databaseName)
    {
        console.WriteLine($"Target server:   {serverName}");
        console.WriteLine($"Target database: {databaseName}");

        var confirmation = console.ReadLine(
            $"Type the database name ({databaseName}) to confirm, or press Enter to cancel: ");
        if (confirmation is null || !IsDatabaseConfirmationMatch(confirmation, databaseName))
        {
            console.WriteLine("Database confirmation did not match. Nothing was changed.");
            return Task.FromResult<ProvisioningRequest?>(null);
        }

        var email = console.ReadLine("Owner email: ");
        var emailError = ValidateEmail(email);
        if (emailError is not null)
        {
            console.WriteLine(emailError);
            return Task.FromResult<ProvisioningRequest?>(null);
        }

        var password = console.ReadSecret("Owner password (input is hidden): ");
        var passwordConfirmation = console.ReadSecret("Confirm owner password (input is hidden): ");
        var passwordError = ValidatePasswordInput(password, passwordConfirmation);
        if (passwordError is not null)
        {
            console.WriteLine(passwordError);
            return Task.FromResult<ProvisioningRequest?>(null);
        }

        return Task.FromResult<ProvisioningRequest?>(
            new ProvisioningRequest(email!.Trim(), password!));
    }

    public static string? ValidateEmail(string? email)
    {
        var trimmed = email?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "Owner email is required. Nothing was changed.";
        }

        return MailAddress.TryCreate(trimmed, out var parsed)
            && string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase)
                ? null
                : "Enter a valid email address. Nothing was changed.";
    }

    /// <summary>Checks the two entered values; Identity still enforces its password policy.</summary>
    public static string? ValidatePasswordInput(string? password, string? confirmation)
    {
        if (string.IsNullOrEmpty(password))
        {
            return "Owner password is required. Nothing was changed.";
        }

        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            return "Passwords did not match. Nothing was changed.";
        }

        // Mirror the Identity policy here so a too-short password is rejected interactively
        // instead of being surfaced as a generic Identity validation failure later.
        return password.Length >= KemraApi.AdminPasswordMinimumLength
            ? null
            : $"Owner password must be at least {KemraApi.AdminPasswordMinimumLength} characters. Nothing was changed.";
    }

    /// <summary>Case-sensitive match of the typed database name, ignoring accidental outer spaces.</summary>
    public static bool IsDatabaseConfirmationMatch(string? entered, string databaseName) =>
        entered is not null
        && string.Equals(entered.Trim(), databaseName, StringComparison.Ordinal);

    /// <summary>
    /// Enforces the command's narrow target before any credential is requested: Development,
    /// the KemraDev database and a local connection source. Returns null when all three pass.
    /// </summary>
    public static string? GetTargetRejection(
        string? environmentName,
        string? databaseName,
        string? dataSource,
        string? machineName)
    {
        if (!string.Equals(environmentName, RequiredEnvironmentName, StringComparison.OrdinalIgnoreCase))
        {
            return $"Refusing to provision: the environment must be {RequiredEnvironmentName}.";
        }

        if (!string.Equals(databaseName?.Trim(), RequiredDatabaseName, StringComparison.Ordinal))
        {
            return $"Refusing to provision: the target database must be {RequiredDatabaseName}.";
        }

        return IsLocalDataSource(dataSource, machineName)
            ? null
            : "Refusing to provision: the connection source must be the local machine.";
    }

    /// <summary>
    /// Accepts the usual local SQL Server aliases plus the current machine name (including an
    /// instance suffix such as <c>HOST\SQLEXPRESS</c>). The machine name is supplied by the
    /// caller from the runtime environment, never hardcoded here.
    /// </summary>
    public static bool IsLocalDataSource(string? dataSource, string? machineName)
    {
        if (string.IsNullOrWhiteSpace(dataSource) || string.IsNullOrWhiteSpace(machineName))
        {
            return false;
        }

        var host = dataSource.Trim();

        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            host = host[4..].Trim();
        }

        var instanceSeparator = host.IndexOf('\\');
        if (instanceSeparator >= 0)
        {
            host = host[..instanceSeparator];
        }

        var portSeparator = host.IndexOf(',');
        if (portSeparator >= 0)
        {
            host = host[..portSeparator];
        }

        if (host.StartsWith('['))
        {
            var bracketEnd = host.IndexOf(']');
            if (bracketEnd > 0)
            {
                host = host[..(bracketEnd + 1)];
            }
        }

        host = host.Trim();

        return host.Length > 0
            && (host == "."
                || host.Equals("(local)", StringComparison.OrdinalIgnoreCase)
                || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host is "127.0.0.1" or "::1" or "[::1]"
                || string.Equals(host, machineName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<ProvisioningOutcome> ProvisionAsync(
        KemraDbContext db,
        UserManager<ApplicationUser> users,
        RoleManager<ApplicationRole> roles,
        ProvisioningRequest request)
    {
        // AddEntityFrameworkStores registers UserStore and RoleStore as scoped services over
        // this same KemraDbContext instance, and both save through it. One explicit
        // transaction therefore covers the duplicate checks, role creation, user creation and
        // the role link, so a failure cannot leave behind a user without the Owner role.
        // Any exception leaves this method through the await using, which rolls back.
        // Serializable plus the in-process gate reduces first-Owner races; DB constraints remain the final boundary.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

        var existingOwners = await users.GetUsersInRoleAsync(AdminRoles.Owner);
        if (existingOwners.Count > 0)
        {
            return new ProvisioningOutcome(
                false,
                $"An account with the '{AdminRoles.Owner}' role already exists. Nothing was changed.");
        }

        if (await users.FindByEmailAsync(request.Email) is not null)
        {
            return new ProvisioningOutcome(false, "That email address is already in use. Nothing was changed.");
        }

        var role = await roles.FindByNameAsync(AdminRoles.Owner);

        if (role is null)
        {
            role = new ApplicationRole { Name = AdminRoles.Owner };
            var roleResult = await roles.CreateAsync(role);
            if (!roleResult.Succeeded)
            {
                return Failure(roleResult);
            }
        }

        var user = new ApplicationUser
        {
            UserName = request.Email,
            Email = request.Email,
            // The site owner runs this command locally against their own database, so
            // there is no email round trip to confirm ownership of the address.
            EmailConfirmed = true
        };

        var createResult = await users.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            return Failure(createResult);
        }

        var roleLinkResult = await users.AddToRoleAsync(user, AdminRoles.Owner);
        if (!roleLinkResult.Succeeded)
        {
            return Failure(roleLinkResult);
        }

        await transaction.CommitAsync();
        return new ProvisioningOutcome(
            true,
            $"Owner account '{request.Email}' created with the '{AdminRoles.Owner}' role.");
    }

    private static ProvisioningOutcome Failure(IdentityResult result)
    {
        var details = string.Join(
            "; ",
            result.Errors.Select(error => $"{error.Code}: {error.Description}"));
        return new ProvisioningOutcome(false, $"Owner provisioning was rejected: {details}");
    }

    private readonly record struct ProvisioningOutcome(bool Succeeded, string Message);
}

/// <summary>Interactive input surface, replaceable in checks that must not touch a console.</summary>
public interface IProvisioningConsole
{
    void WriteLine(string message);

    string? ReadLine(string prompt);

    string? ReadSecret(string prompt);
}

/// <summary>Console implementation that never echoes a password.</summary>
public sealed class SystemProvisioningConsole : IProvisioningConsole
{
    public void WriteLine(string message) => Console.WriteLine(message);

    public string? ReadLine(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine();
    }

    public string? ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var buffer = new StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                continue;
            }

            if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }
    }
}

/// <summary>Validated interactive input. Never log this record: it redacts the password.</summary>
public sealed record ProvisioningRequest(string Email, string Password)
{
    public override string ToString() => $"ProvisioningRequest {{ Email = {Email}, Password = [redacted] }}";
}
