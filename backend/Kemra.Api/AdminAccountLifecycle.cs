using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kemra.Api;

/// <summary>Result of a lifecycle operation; <see cref="Error"/> is a generic, leak-free message.</summary>
public sealed record AdminAccountOpResult(bool Success, string? Error, ApplicationUser? User = null)
{
    public static AdminAccountOpResult Ok(ApplicationUser? user = null) => new(true, null, user);
    public static AdminAccountOpResult Fail(string error) => new(false, error);
}

/// <summary>
/// Admin account lifecycle (PH02 Batch 4): create accounts, assign roles, grant/revoke
/// permission claims on roles, and enable/disable accounts. Every operation requires an
/// Owner actor. Disabling is immediate: <c>IsEnabled = false</c> plus security-stamp rotation
/// makes the login gate, the per-request session validator and outstanding cookies reject the
/// account on the very next use. The last enabled Owner can never be disabled or demoted, and
/// an Owner can never disable their own account. Self-referencing FKs for the actor audit
/// fields were added by migration #15 (see <see cref="ApplicationUser"/>).
/// </summary>
public sealed class AdminAccountLifecycleService(
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles,
    KemraDbContext? db = null)
{
    private const string OwnerRequired = "Only an Owner can manage admin accounts.";

    public async Task<AdminAccountOpResult> CreateAsync(
        ApplicationUser actor, string? email, string? password, string? roleName,
        IReadOnlyList<string>? permissions)
    {
        var tx = await BeginAuditTransactionAsync();
        try
        {
            var result = await CreateCoreAsync(actor, email, password, roleName, permissions);
            if (result.Success && result.User is not null)
            {
                await WriteAuditAsync(actor, "AdminUserCreated", "AdminUser", result.User.Id.ToString(),
                    null, await DescribeUserAsync(result.User));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> CreateCoreAsync(
        ApplicationUser actor, string? email, string? password, string? roleName,
        IReadOnlyList<string>? permissions)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        if (string.IsNullOrWhiteSpace(email)) { return AdminAccountOpResult.Fail("A valid email is required."); }
        if (string.IsNullOrWhiteSpace(roleName)) { return AdminAccountOpResult.Fail("A role is required."); }
        var granted = NormalizePermissions(permissions);
        if (granted is null) { return AdminAccountOpResult.Fail("Unknown permission."); }

        var roleResult = await EnsureRoleAsync(roleName.Trim());
        if (!roleResult.Success) { return roleResult; }

        var user = new ApplicationUser
        {
            UserName = email.Trim(),
            Email = email.Trim(),
            EmailConfirmed = true,
            IsEnabled = true,
            CreatedByAdminUserId = actor.Id,
        };
        var createResult = await users.CreateAsync(user, password ?? string.Empty);
        if (!createResult.Succeeded)
        {
            return AdminAccountOpResult.Fail(string.Join(" ", createResult.Errors.Select(error => error.Description)));
        }

        var membership = await users.AddToRoleAsync(user, roleName.Trim());
        if (!membership.Succeeded)
        {
            return AdminAccountOpResult.Fail(string.Join(" ", membership.Errors.Select(error => error.Description)));
        }

        var grant = await GrantPermissionsCoreAsync(actor, roleName.Trim(), granted);
        return grant.Success ? AdminAccountOpResult.Ok(user) : grant;
    }

    public async Task<AdminAccountOpResult> DisableAsync(ApplicationUser actor, int targetUserId)
    {
        var before = await SnapshotUserAsync(targetUserId);
        var tx = await BeginAuditTransactionAsync();
        try
        {
            if (!await AcquireOwnerLifecycleLockAsync())
            {
                if (tx is not null) { await tx.RollbackAsync(); }
                return AdminAccountOpResult.Fail("Another owner lifecycle operation is in progress. Retry.");
            }
            var result = await DisableCoreAsync(actor, targetUserId);
            if (result.Success && result.User is not null)
            {
                await WriteAuditAsync(actor, "AdminUserDisabled", "AdminUser", result.User.Id.ToString(),
                    before, await DescribeUserAsync(result.User));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> DisableCoreAsync(ApplicationUser actor, int targetUserId)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        var target = await users.FindByIdAsync(targetUserId.ToString());
        if (target is null) { return AdminAccountOpResult.Fail("User not found."); }
        if (target.Id == actor.Id) { return AdminAccountOpResult.Fail("An Owner cannot disable their own account."); }
        if (target.IsEnabled && await users.IsInRoleAsync(target, AdminRoles.Owner)
            && await EnabledOwnerCountAsync() <= 1)
        {
            return AdminAccountOpResult.Fail("The last enabled Owner cannot be disabled.");
        }

        target.IsEnabled = false;
        target.DisabledByAdminUserId = actor.Id;
        target.DisabledAt = DateTimeOffset.UtcNow;
        var updated = await users.UpdateAsync(target);
        if (!updated.Succeeded) { return AdminAccountOpResult.Fail("The account could not be disabled."); }

        // Rotating the stamp kills outstanding cookies even before the IsEnabled recheck.
        var stampResult = await users.UpdateSecurityStampAsync(target);
        if (!stampResult.Succeeded) { return AdminAccountOpResult.Fail("The account could not be disabled."); }
        return AdminAccountOpResult.Ok(target);
    }

    public async Task<AdminAccountOpResult> EnableAsync(ApplicationUser actor, int targetUserId)
    {
        var before = await SnapshotUserAsync(targetUserId);
        var tx = await BeginAuditTransactionAsync();
        try
        {
            var result = await EnableCoreAsync(actor, targetUserId);
            if (result.Success && result.User is not null)
            {
                await WriteAuditAsync(actor, "AdminUserEnabled", "AdminUser", result.User.Id.ToString(),
                    before, await DescribeUserAsync(result.User));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> EnableCoreAsync(ApplicationUser actor, int targetUserId)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        var target = await users.FindByIdAsync(targetUserId.ToString());
        if (target is null) { return AdminAccountOpResult.Fail("User not found."); }

        target.IsEnabled = true;
        target.EnabledByAdminUserId = actor.Id;
        target.EnabledAt = DateTimeOffset.UtcNow;
        target.DisabledByAdminUserId = null;
        target.DisabledAt = null;
        target.LockoutEnd = null;
        target.AccessFailedCount = 0;
        var updated = await users.UpdateAsync(target);
        if (!updated.Succeeded) { return AdminAccountOpResult.Fail("The account could not be enabled."); }
        // Rotate on enable so any captured pre-disable cookie can never become valid again.
        var stampResult = await users.UpdateSecurityStampAsync(target);
        if (!stampResult.Succeeded) { return AdminAccountOpResult.Fail("The account could not be enabled."); }
        return AdminAccountOpResult.Ok(target);
    }

    /// <summary>
    /// Owner-initiated employee password reset (PH02). Employees have no
    /// self-service change/reset path anywhere in the API; only an Owner may
    /// set a new password for an account. The change runs inside the audit
    /// transaction, rotates the security stamp (invalidating every existing
    /// session for the target), clears lockout state, and is audited without
    /// passwords or hashes in the payload. No plaintext password is stored.
    /// </summary>
    public async Task<AdminAccountOpResult> ResetPasswordByOwnerAsync(
        ApplicationUser actor, int targetUserId, string? newPassword)
    {
        var before = await SnapshotUserAsync(targetUserId);
        var tx = await BeginAuditTransactionAsync();
        try
        {
            // Serialize with other owner lifecycle operations (same pattern as
            // Disable/SetRoles): concurrent resets on the same target otherwise
            // deadlock on the Serializable transaction (SQL 1205 -> HTTP 500).
            if (!await AcquireOwnerLifecycleLockAsync())
            {
                if (tx is not null) { await tx.RollbackAsync(); }
                return AdminAccountOpResult.Fail("Another owner lifecycle operation is in progress. Retry.");
            }
            var result = await ResetPasswordCoreAsync(actor, targetUserId, newPassword);
            if (result.Success && result.User is not null)
            {
                await WriteAuditAsync(actor, "AdminUserPasswordReset", "AdminUser", result.User.Id.ToString(),
                    before, await DescribeUserAsync(result.User));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> ResetPasswordCoreAsync(
        ApplicationUser actor, int targetUserId, string? newPassword)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        var target = await users.FindByIdAsync(targetUserId.ToString());
        if (target is null) { return AdminAccountOpResult.Fail("User not found."); }
        if (string.IsNullOrEmpty(newPassword)) { return AdminAccountOpResult.Fail("A new password is required."); }

        var removeResult = await users.RemovePasswordAsync(target);
        if (!removeResult.Succeeded)
        {
            return AdminAccountOpResult.Fail(string.Join(" ", removeResult.Errors.Select(error => error.Description)));
        }
        var addResult = await users.AddPasswordAsync(target, newPassword);
        if (!addResult.Succeeded)
        {
            return AdminAccountOpResult.Fail(string.Join(" ", addResult.Errors.Select(error => error.Description)));
        }

        target.AccessFailedCount = 0;
        target.LockoutEnd = null;
        var stampResult = await users.UpdateSecurityStampAsync(target);
        if (!stampResult.Succeeded)
        {
            return AdminAccountOpResult.Fail("The password could not be reset.");
        }
        return AdminAccountOpResult.Ok(target);
    }

    public async Task<AdminAccountOpResult> SetRolesAsync(
        ApplicationUser actor, int targetUserId, IReadOnlyList<string>? roleNames)
    {
        var before = await SnapshotUserAsync(targetUserId);
        var tx = await BeginAuditTransactionAsync();
        try
        {
            if (!await AcquireOwnerLifecycleLockAsync())
            {
                if (tx is not null) { await tx.RollbackAsync(); }
                return AdminAccountOpResult.Fail("Another owner lifecycle operation is in progress. Retry.");
            }
            var result = await SetRolesCoreAsync(actor, targetUserId, roleNames);
            if (result.Success && result.User is not null)
            {
                await WriteAuditAsync(actor, "AdminRolesChanged", "AdminUser", result.User.Id.ToString(),
                    before, await DescribeUserAsync(result.User));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> SetRolesCoreAsync(
        ApplicationUser actor, int targetUserId, IReadOnlyList<string>? roleNames)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        var target = await users.FindByIdAsync(targetUserId.ToString());
        if (target is null) { return AdminAccountOpResult.Fail("User not found."); }

        var desired = (roleNames ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var current = await users.GetRolesAsync(target);

        if (target.IsEnabled
            && current.Contains(AdminRoles.Owner, StringComparer.OrdinalIgnoreCase)
            && !desired.Contains(AdminRoles.Owner, StringComparer.OrdinalIgnoreCase)
            && await EnabledOwnerCountAsync() <= 1)
        {
            return AdminAccountOpResult.Fail("The last enabled Owner cannot lose the Owner role.");
        }

        foreach (var roleName in desired.Where(name => !current.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            var ensured = await EnsureRoleAsync(roleName);
            if (!ensured.Success) { return ensured; }
            var added = await users.AddToRoleAsync(target, roleName);
            if (!added.Succeeded) { return AdminAccountOpResult.Fail("A role could not be assigned."); }
        }

        foreach (var roleName in current.Where(name => !desired.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            var removed = await users.RemoveFromRoleAsync(target, roleName);
            if (!removed.Succeeded) { return AdminAccountOpResult.Fail("A role could not be removed."); }
        }

        // Role changes take effect on the next request via principal rebuild; rotating
        // the stamp additionally kills any captured cookie copy of the old session.
        var stampResult = await users.UpdateSecurityStampAsync(target);
        if (!stampResult.Succeeded) { return AdminAccountOpResult.Fail("Roles could not be updated."); }
        return AdminAccountOpResult.Ok(target);
    }

    public async Task<AdminAccountOpResult> GrantPermissionsAsync(
        ApplicationUser actor, string? roleName, IReadOnlyList<string>? permissions)
    {
        var before = string.IsNullOrWhiteSpace(roleName) ? null : await GetRolePermissionsAsync(roleName.Trim());
        var tx = await BeginAuditTransactionAsync();
        try
        {
            var result = await GrantPermissionsCoreAsync(actor, roleName, permissions);
            if (result.Success && !string.IsNullOrWhiteSpace(roleName))
            {
                await WriteAuditAsync(actor, "RolePermissionsGranted", "Role", roleName.Trim(),
                    before, await GetRolePermissionsAsync(roleName.Trim()));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> GrantPermissionsCoreAsync(
        ApplicationUser actor, string? roleName, IReadOnlyList<string>? permissions)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        if (string.IsNullOrWhiteSpace(roleName)) { return AdminAccountOpResult.Fail("A role is required."); }
        var desired = NormalizePermissions(permissions);
        if (desired is null) { return AdminAccountOpResult.Fail("Unknown permission."); }

        var ensured = await EnsureRoleAsync(roleName.Trim());
        if (!ensured.Success) { return ensured; }
        var role = await roles.FindByNameAsync(roleName.Trim());
        var existing = await roles.GetClaimsAsync(role!);
        foreach (var permission in desired)
        {
            if (!existing.Any(claim =>
                string.Equals(claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(claim.Value, permission, StringComparison.OrdinalIgnoreCase)))
            {
                await roles.AddClaimAsync(role!, new Claim(AdminPermissions.ClaimType, permission));
            }
        }

        return AdminAccountOpResult.Ok();
    }

    public async Task<AdminAccountOpResult> RevokePermissionsAsync(
        ApplicationUser actor, string? roleName, IReadOnlyList<string>? permissions)
    {
        var before = string.IsNullOrWhiteSpace(roleName) ? null : await GetRolePermissionsAsync(roleName.Trim());
        var tx = await BeginAuditTransactionAsync();
        try
        {
            var result = await RevokePermissionsCoreAsync(actor, roleName, permissions);
            if (result.Success && !string.IsNullOrWhiteSpace(roleName))
            {
                await WriteAuditAsync(actor, "RolePermissionsRevoked", "Role", roleName.Trim(),
                    before, await GetRolePermissionsAsync(roleName.Trim()));
            }
            if (tx is not null) { if (result.Success) { await tx.CommitAsync(); } else { await tx.RollbackAsync(); } }
            return result;
        }
        catch { if (tx is not null) { await tx.RollbackAsync(); } throw; }
    }

    private async Task<AdminAccountOpResult> RevokePermissionsCoreAsync(
        ApplicationUser actor, string? roleName, IReadOnlyList<string>? permissions)
    {
        if (!await IsOwnerAsync(actor)) { return AdminAccountOpResult.Fail(OwnerRequired); }
        if (string.IsNullOrWhiteSpace(roleName)) { return AdminAccountOpResult.Fail("A role is required."); }
        var desired = NormalizePermissions(permissions);
        if (desired is null) { return AdminAccountOpResult.Fail("Unknown permission."); }

        var role = await roles.FindByNameAsync(roleName.Trim());
        if (role is null) { return AdminAccountOpResult.Fail("Role not found."); }
        foreach (var permission in desired)
        {
            await roles.RemoveClaimAsync(role, new Claim(AdminPermissions.ClaimType, permission));
        }

        // Revocation must kill captured sessions of every member of the role: rotate
        // each member's security stamp (fail the whole operation if any rotation fails).
        foreach (var member in await users.GetUsersInRoleAsync(role.Name!))
        {
            var stampResult = await users.UpdateSecurityStampAsync(member);
            if (!stampResult.Succeeded) { return AdminAccountOpResult.Fail("Permissions could not be revoked."); }
        }

        return AdminAccountOpResult.Ok();
    }

    public async Task<IReadOnlyList<string>> GetRolePermissionsAsync(string roleName)
    {
        var role = await roles.FindByNameAsync(roleName);
        if (role is null) { return []; }
        return (await roles.GetClaimsAsync(role))
            .Where(claim => AdminPermissions.All.Contains(claim.Value, StringComparer.OrdinalIgnoreCase)
                && string.Equals(claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase))
            .Select(claim => AdminPermissions.All.First(value =>
                string.Equals(value, claim.Value, StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .ToList();
    }

    public IReadOnlyList<ApplicationUser> ListUsers() => users.Users.AsEnumerable().ToList();

    private async Task<bool> IsOwnerAsync(ApplicationUser actor) =>
        await users.IsInRoleAsync(actor, AdminRoles.Owner);

    // Count from DATABASE values, never tracked identity-map instances: under the
    // lifecycle lock a concurrent disable may have committed after this context
    // tracked the user as enabled, and GetUsersInRoleAsync would identity-resolve
    // to those stale tracked instances and overcount (live-proven race 2026-12-11).
    // Relational path queries AsNoTracking so the tracker (and the target instance
    // about to be mutated) is undisturbed; non-relational test providers fall back
    // to the Identity store count.
    private async Task<int> EnabledOwnerCountAsync()
    {
        if (db is not null && db.Database.IsRelational())
        {
            return await (from user in db.Users.AsNoTracking()
                          join userRole in db.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
                          join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                          where role.Name == AdminRoles.Owner && user.IsEnabled
                          select user.Id).CountAsync();
        }
        return (await users.GetUsersInRoleAsync(AdminRoles.Owner)).Count(user => user.IsEnabled);
    }

    private async Task<AdminAccountOpResult> EnsureRoleAsync(string roleName)
    {
        if (await roles.FindByNameAsync(roleName) is not null) { return AdminAccountOpResult.Ok(); }
        var created = await roles.CreateAsync(new ApplicationRole { Name = roleName });
        return created.Succeeded
            ? AdminAccountOpResult.Ok()
            : AdminAccountOpResult.Fail("The role could not be created.");
    }

    // Serializable on relational providers, plus the shared exclusive application lock
    // below: the last-enabled-Owner count check and the mutation it guards must be one
    // atomic step. Serializable alone proved insufficient live (2026-12-11: two racing
    // disables both committed, leaving zero enabled Owners), so Disable/SetRoles also
    // take sp_getapplock (Transaction owner) on the transaction connection before the
    // guarded mutation — the lock serializes every owner-count-reducing path.
    // Non-relational providers (in-memory tests) have no SQL lock to take.
    private async Task<IDbContextTransaction?> BeginAuditTransactionAsync()
    {
        // Fail closed: unaudited lifecycle execution is unrepresentable. Production and
        // HTTP callers always pass the scoped DbContext; a null context is a wiring bug.
        if (db is null)
        {
            throw new InvalidOperationException("Admin lifecycle requires a DbContext for transactional audit.");
        }
        return await (db.Database.IsRelational()
            ? db.Database.BeginTransactionAsync(IsolationLevel.Serializable)
            : db.Database.BeginTransactionAsync());
    }

    private const string OwnerLifecycleLockResource = "KemraAdminOwnerLifecycle";

    /// <summary>
    /// Acquires the shared Exclusive/Transaction sp_getapplock on the current EF
    /// transaction connection. Returns true when held (or when no relational provider
    /// is in use); false on any negative return code (timeout/failure) — fail closed.
    /// The lock is released automatically at transaction commit/rollback.
    /// </summary>
    private async Task<bool> AcquireOwnerLifecycleLockAsync()
    {
        if (db is null || !db.Database.IsRelational()) { return true; }
        var connection = db.Database.GetDbConnection();
        if (connection.State == ConnectionState.Closed)
        {
            await connection.OpenAsync();
        }
        await using var command = connection.CreateCommand();
        if (db.Database.CurrentTransaction is { } currentTransaction)
        {
            command.Transaction = currentTransaction.GetDbTransaction();
        }
        command.CommandText =
            $"DECLARE @rc INT; EXEC @rc = sys.sp_getapplock @Resource = N'{OwnerLifecycleLockResource}', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 5000; SELECT @rc;";
        var result = await command.ExecuteScalarAsync();
        return result is not null && Convert.ToInt32(result) >= 0;
    }

    private async Task WriteAuditAsync(
        ApplicationUser actor, string action, string entityType, string entityId,
        object? before, object? after)
    {
        if (db is null) { throw new InvalidOperationException("Admin lifecycle audit requires a DbContext."); }
        db.AuditLogs.Add(new AuditLog
        {
            ActorKind = "Admin",
            AdminUserId = actor.Id,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after),
            CorrelationId = Guid.NewGuid(),
            OccurredAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<object?> SnapshotUserAsync(int userId)
    {
        var target = await users.FindByIdAsync(userId.ToString());
        return target is null ? null : await DescribeUserAsync(target);
    }

    private async Task<object> DescribeUserAsync(ApplicationUser user)
    {
        var roleNames = await users.GetRolesAsync(user);
        var permissions = new List<string>();
        foreach (var roleName in roleNames)
        {
            foreach (var permission in await GetRolePermissionsAsync(roleName))
            {
                if (!permissions.Contains(permission)) { permissions.Add(permission); }
            }
        }
        return new { email = user.Email, isEnabled = user.IsEnabled, roles = roleNames.ToArray(), permissions = permissions.ToArray() };
    }

    private static List<string>? NormalizePermissions(IReadOnlyList<string>? permissions)
    {
        var result = new List<string>();
        foreach (var permission in permissions ?? [])
        {
            var catalogValue = AdminPermissions.All.FirstOrDefault(candidate =>
                string.Equals(candidate, permission, StringComparison.OrdinalIgnoreCase));
            if (catalogValue is null) { return null; }
            if (!result.Contains(catalogValue)) { result.Add(catalogValue); }
        }
        return result;
    }
}
