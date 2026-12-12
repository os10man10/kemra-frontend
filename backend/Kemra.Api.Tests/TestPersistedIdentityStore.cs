using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Kemra.Api.Models;

namespace Kemra.Api.Tests;

/// <summary>
/// Test-only, isolated, in-memory ASP.NET Core Identity store. NOT SQL Server; NOT EF; NOT a fake
/// authentication handler. It implements the real <see cref="IUserStore{TUser}"/> /
/// <see cref="IRoleStore{TRole}"/> contracts (and the optional Identity sub-interfaces production's
/// EF store also implements) over shared in-memory collections, so the SAME user / role / security
/// stamp / lockout state is visible across many HTTP requests. A single instance is registered as a
/// DI singleton; ASP.NET Core constructs a fresh, per-request, properly-disposed
/// <see cref="UserManager{TUser}"/> / <see cref="RoleManager{TRole}"/> around it, exactly as with
/// the production EF store. Behavior differs from real SQL persistence: no transactions, no
/// concurrency stamps enforced at write time, no cross-process sharing, no durability.
/// </summary>
public sealed class TestPersistedIdentityStore
{
    public InMemoryUserStore Users { get; }
    public InMemoryRoleStore Roles { get; }

    public TestPersistedIdentityStore()
    {
        Roles = new InMemoryRoleStore();
        Users = new InMemoryUserStore(Roles);
        // Owner role exists, mirroring a provisioned production role; no account is seeded here.
        Roles.Roles.Add(new ApplicationRole { Id = 1, Name = Kemra.Api.AdminRoles.Owner, NormalizedName = Normalize(Kemra.Api.AdminRoles.Owner), ConcurrencyStamp = Guid.NewGuid().ToString() });
    }

    /// <summary>Seed an Owner user with a real hashed password and Owner role membership.</summary>
    public ApplicationUser SeedOwner(string email, string password)
    {
        var user = CreateUser(email, password);
        Users.Users.Add(user);
        Users.UserRoles.Add((user.Id, 1));
        return user;
    }

    /// <summary>Seed an authenticated non-Owner user (no Owner membership).</summary>
    public ApplicationUser SeedNonOwner(string email, string password, string roleName = "Viewer")
    {
        var user = CreateUser(email, password);
        if (!string.IsNullOrEmpty(roleName))
        {
            var role = new ApplicationRole { Id = Roles.Roles.Count + 1, Name = roleName, NormalizedName = Normalize(roleName), ConcurrencyStamp = Guid.NewGuid().ToString() };
            Roles.Roles.Add(role);
            Users.UserRoles.Add((user.Id, role.Id));
        }
        Users.Users.Add(user);
        return user;
    }

    private ApplicationUser CreateUser(string email, string password)
    {
        var id = Users.Users.Count == 0 ? 1 : Users.Users.Max(u => u.Id) + 1;
        var user = new ApplicationUser
        {
            Id = id,
            UserName = email,
            NormalizedUserName = Normalize(email),
            Email = email,
            NormalizedEmail = Normalize(email),
            EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            LockoutEnabled = true,
            LockoutEnd = null,
            AccessFailedCount = 0
        };
        user.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(user, password);
        return user;
    }

    public static string Normalize(string value) => value.ToUpperInvariant();

    /// <summary>Revoke Owner role membership for a user (subsequent requests must lose access).</summary>
    public void RevokeOwner(int userId) => Users.UserRoles.RemoveAll(x => x.UserId == userId && x.RoleId == 1);

    /// <summary>Delete a user (subsequent requests with a previously issued cookie must fail closed).</summary>
    public void DeleteUser(int userId)
    {
        Users.Users.RemoveAll(u => u.Id == userId);
        Users.UserRoles.RemoveAll(x => x.UserId == userId);
    }

    public ApplicationUser? FindUser(int userId) => Users.Users.FirstOrDefault(u => u.Id == userId);
}

/// <summary>In-memory <see cref="IUserStore{TUser}"/> + optional Identity sub-interfaces. No SQL.</summary>
public sealed class InMemoryUserStore :
    IUserStore<ApplicationUser>,
    IUserRoleStore<ApplicationUser>,
    IUserPasswordStore<ApplicationUser>,
    IUserSecurityStampStore<ApplicationUser>,
    IUserLockoutStore<ApplicationUser>,
    IUserEmailStore<ApplicationUser>,
    IUserClaimStore<ApplicationUser>,
    IUserLoginStore<ApplicationUser>,
    IQueryableUserStore<ApplicationUser>,
    IUserPhoneNumberStore<ApplicationUser>,
    IUserTwoFactorStore<ApplicationUser>
{
    private readonly InMemoryRoleStore _roles;

    public InMemoryUserStore(InMemoryRoleStore roles) => _roles = roles;

    public List<ApplicationUser> Users { get; } = [];
    public List<(int UserId, int RoleId)> UserRoles { get; } = [];
    public List<(int UserId, Claim Claim)> UserClaims { get; } = [];
    public List<(int UserId, UserLoginInfo Login)> UserLogins { get; } = [];

    IQueryable<ApplicationUser> IQueryableUserStore<ApplicationUser>.Users => Users.AsQueryable();

    /// <summary>Test hook: force <see cref="IUserStore{TUser}.UpdateAsync"/> to return a failed IdentityResult.</summary>
    public bool ForceUpdateFailure { get; set; }

    /// <summary>Test hook: make reads throw to verify fail-closed behavior.</summary>
    public bool ThrowOnUserStoreAccess { get; set; }

    private void GuardAccess()
    {
        if (ThrowOnUserStoreAccess) throw new InvalidOperationException("test identity store access failure");
    }

    // ---- IUserStore ----
    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.Id.ToString());
    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.UserName);
    public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken ct) { user.UserName = userName; return Task.CompletedTask; }
    public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.NormalizedUserName);
    public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken ct) { user.NormalizedUserName = normalizedName; return Task.CompletedTask; }
    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken ct)
    {
        // Simulate a database identity column: EF/SQL Server generates the key on insert,
        // so a caller-created user with Id 0 must receive the next id here.
        if (user.Id == 0) { user.Id = Users.Count == 0 ? 1 : Users.Max(u => u.Id) + 1; }
        Users.Add(user); return Task.FromResult(IdentityResult.Success);
    }
    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken ct)
    {
        // Stored object is shared by reference; mutations applied by UserManager are already visible.
        // ForceUpdateFailure models a persistence failure (nothing committed) returning failed IdentityResult.
        return Task.FromResult(ForceUpdateFailure
            ? IdentityResult.Failed(new IdentityError { Code = "TestUpdateFailed", Description = "Test update failed." })
            : IdentityResult.Success);
    }
    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken ct)
    {
        Users.RemoveAll(u => u.Id == user.Id);
        UserRoles.RemoveAll(x => x.UserId == user.Id);
        UserClaims.RemoveAll(x => x.UserId == user.Id);
        UserLogins.RemoveAll(x => x.UserId == user.Id);
        return Task.FromResult(IdentityResult.Success);
    }
    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken ct)
    {
        GuardAccess();
        return Task.FromResult(Users.FirstOrDefault(u => u.Id.ToString() == userId));
    }
    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken ct)
    {
        GuardAccess();
        return Task.FromResult(Users.FirstOrDefault(u => u.NormalizedUserName == normalizedUserName));
    }
    public void Dispose() { }

    // ---- IUserRoleStore (roleName passed by UserManager is already normalized) ----
    public Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken ct)
    {
        var names = UserRoles.Where(x => x.UserId == user.Id)
            .Select(x => _roles.Roles.FirstOrDefault(r => r.Id == x.RoleId)?.Name)
            .Where(n => n is not null).Select(n => n!).ToList();
        return Task.FromResult<IList<string>>(names);
    }
    public Task AddToRoleAsync(ApplicationUser user, string roleName, CancellationToken ct)
    {
        var role = _roles.FindByNormalizedName(roleName);
        if (role is not null && !UserRoles.Any(x => x.UserId == user.Id && x.RoleId == role.Id)) UserRoles.Add((user.Id, role.Id));
        return Task.CompletedTask;
    }
    public Task RemoveFromRoleAsync(ApplicationUser user, string roleName, CancellationToken ct)
    {
        var role = _roles.FindByNormalizedName(roleName);
        if (role is not null) UserRoles.RemoveAll(x => x.UserId == user.Id && x.RoleId == role.Id);
        return Task.CompletedTask;
    }
    public Task<bool> IsInRoleAsync(ApplicationUser user, string roleName, CancellationToken ct)
    {
        GuardAccess();
        var role = _roles.FindByNormalizedName(roleName); // roleName is normalized ("OWNER"), not "Owner"
        return Task.FromResult(role is not null && UserRoles.Any(x => x.UserId == user.Id && x.RoleId == role.Id));
    }
    public Task<IList<ApplicationUser>> GetUsersInRoleAsync(string roleName, CancellationToken ct)
    {
        var role = _roles.FindByNormalizedName(roleName);
        var result = role is null ? [] : Users.Where(u => UserRoles.Any(x => x.UserId == u.Id && x.RoleId == role.Id)).ToList();
        return Task.FromResult<IList<ApplicationUser>>(result);
    }

    // ---- IUserPasswordStore ----
    public Task<string?> GetPasswordHashAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task SetPasswordHashAsync(ApplicationUser user, string? passwordHash, CancellationToken ct) { user.PasswordHash = passwordHash; return Task.CompletedTask; }
    public Task<bool> HasPasswordAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PasswordHash != null);

    // ---- IUserSecurityStampStore ----
    public Task<string?> GetSecurityStampAsync(ApplicationUser user, CancellationToken ct) { GuardAccess(); return Task.FromResult(user.SecurityStamp); }
    public Task SetSecurityStampAsync(ApplicationUser user, string stamp, CancellationToken ct) { user.SecurityStamp = stamp; return Task.CompletedTask; }

    // ---- IUserLockoutStore ----
    public Task<bool> GetLockoutEnabledAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnabled);
    public Task SetLockoutEnabledAsync(ApplicationUser user, bool enabled, CancellationToken ct) { user.LockoutEnabled = enabled; return Task.CompletedTask; }
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.LockoutEnd);
    public Task SetLockoutEndDateAsync(ApplicationUser user, DateTimeOffset? lockoutEnd, CancellationToken ct) { user.LockoutEnd = lockoutEnd; return Task.CompletedTask; }
    public Task<int> GetAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.AccessFailedCount);
    public Task ResetAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) { user.AccessFailedCount = 0; return Task.CompletedTask; }
    public Task<int> IncrementAccessFailedCountAsync(ApplicationUser user, CancellationToken ct) { user.AccessFailedCount++; return Task.FromResult(user.AccessFailedCount); }

    // ---- IUserEmailStore ----
    public Task SetEmailAsync(ApplicationUser user, string? email, CancellationToken ct) { user.Email = email; return Task.CompletedTask; }
    public Task<string?> GetEmailAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.Email);
    public Task<bool> GetEmailConfirmedAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.EmailConfirmed);
    public Task SetEmailConfirmedAsync(ApplicationUser user, bool confirmed, CancellationToken ct) { user.EmailConfirmed = confirmed; return Task.CompletedTask; }
    public Task<string?> GetNormalizedEmailAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.NormalizedEmail);
    public Task SetNormalizedEmailAsync(ApplicationUser user, string? normalizedEmail, CancellationToken ct) { user.NormalizedEmail = normalizedEmail; return Task.CompletedTask; }
    public Task<ApplicationUser?> FindByEmailAsync(string normalizedEmail, CancellationToken ct)
    {
        GuardAccess();
        return Task.FromResult(Users.FirstOrDefault(u => u.NormalizedEmail == normalizedEmail));
    }

    // ---- IUserClaimStore ----
    public Task<IList<Claim>> GetClaimsAsync(ApplicationUser user, CancellationToken ct)
    {
        var claims = UserClaims.Where(x => x.UserId == user.Id).Select(x => x.Claim).ToList();
        return Task.FromResult<IList<Claim>>(claims);
    }
    public Task AddClaimsAsync(ApplicationUser user, IEnumerable<Claim> claims, CancellationToken ct) { foreach (var c in claims) UserClaims.Add((user.Id, c)); return Task.CompletedTask; }
    public Task ReplaceClaimAsync(ApplicationUser user, Claim claim, Claim newClaim, CancellationToken ct) { UserClaims.RemoveAll(x => x.UserId == user.Id && x.Claim.Type == claim.Type && x.Claim.Value == claim.Value); UserClaims.Add((user.Id, newClaim)); return Task.CompletedTask; }
    public Task RemoveClaimsAsync(ApplicationUser user, IEnumerable<Claim> claims, CancellationToken ct) { foreach (var c in claims) UserClaims.RemoveAll(x => x.UserId == user.Id && x.Claim.Type == c.Type && x.Claim.Value == c.Value); return Task.CompletedTask; }
    public Task<IList<ApplicationUser>> GetUsersForClaimAsync(Claim claim, CancellationToken ct) => Task.FromResult<IList<ApplicationUser>>(Users.Where(u => UserClaims.Any(x => x.UserId == u.Id && x.Claim.Type == claim.Type && x.Claim.Value == claim.Value)).ToList());

    // ---- IUserLoginStore ----
    public Task<IList<UserLoginInfo>> GetLoginsAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult<IList<UserLoginInfo>>(UserLogins.Where(x => x.UserId == user.Id).Select(x => x.Login).ToList());
    public Task<ApplicationUser?> FindByLoginAsync(string loginProvider, string providerKey, CancellationToken ct) => Task.FromResult(UserLogins.FirstOrDefault(x => x.Login.LoginProvider == loginProvider && x.Login.ProviderKey == providerKey) is { } hit ? Users.FirstOrDefault(u => u.Id == hit.UserId) : null);
    public Task AddLoginAsync(ApplicationUser user, UserLoginInfo login, CancellationToken ct) { UserLogins.Add((user.Id, login)); return Task.CompletedTask; }
    public Task RemoveLoginAsync(ApplicationUser user, string loginProvider, string providerKey, CancellationToken ct) { UserLogins.RemoveAll(x => x.UserId == user.Id && x.Login.LoginProvider == loginProvider && x.Login.ProviderKey == providerKey); return Task.CompletedTask; }

    // ---- IUserPhoneNumberStore ----
    public Task SetPhoneNumberAsync(ApplicationUser user, string? phoneNumber, CancellationToken ct) { user.PhoneNumber = phoneNumber; return Task.CompletedTask; }
    public Task<string?> GetPhoneNumberAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PhoneNumber);
    public Task<bool> GetPhoneNumberConfirmedAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.PhoneNumberConfirmed);
    public Task SetPhoneNumberConfirmedAsync(ApplicationUser user, bool confirmed, CancellationToken ct) { user.PhoneNumberConfirmed = confirmed; return Task.CompletedTask; }

    // ---- IUserTwoFactorStore ----
    public Task SetTwoFactorEnabledAsync(ApplicationUser user, bool enabled, CancellationToken ct) { user.TwoFactorEnabled = enabled; return Task.CompletedTask; }
    public Task<bool> GetTwoFactorEnabledAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(user.TwoFactorEnabled);
}

/// <summary>In-memory <see cref="IRoleStore{TRole}"/> (+ <see cref="IRoleClaimStore{TRole}"/>). No SQL.</summary>
public sealed class InMemoryRoleStore : IRoleStore<ApplicationRole>, IRoleClaimStore<ApplicationRole>
{
    public List<ApplicationRole> Roles { get; } = [];
    public List<(int RoleId, Claim Claim)> RoleClaims { get; } = [];

    public ApplicationRole? FindByNormalizedName(string normalizedName) => Roles.FirstOrDefault(r => r.NormalizedName == normalizedName);

    public Task<IdentityResult> CreateAsync(ApplicationRole role, CancellationToken ct)
    {
        if (role.Id == 0) { role.Id = Roles.Count == 0 ? 1 : Roles.Max(r => r.Id) + 1; }
        Roles.Add(role); return Task.FromResult(IdentityResult.Success);
    }
    public Task<IdentityResult> UpdateAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
    public Task<IdentityResult> DeleteAsync(ApplicationRole role, CancellationToken ct) { Roles.RemoveAll(r => r.Id == role.Id); RoleClaims.RemoveAll(x => x.RoleId == role.Id); return Task.FromResult(IdentityResult.Success); }
    public Task<string> GetRoleIdAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(role.Id.ToString());
    public Task<string?> GetRoleNameAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(role.Name);
    public Task SetRoleNameAsync(ApplicationRole role, string? roleName, CancellationToken ct) { role.Name = roleName; return Task.CompletedTask; }
    public Task<string?> GetNormalizedRoleNameAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(role.NormalizedName);
    public Task SetNormalizedRoleNameAsync(ApplicationRole role, string? normalizedName, CancellationToken ct) { role.NormalizedName = normalizedName; return Task.CompletedTask; }
    public Task<ApplicationRole?> FindByIdAsync(string roleId, CancellationToken ct) => Task.FromResult(Roles.FirstOrDefault(r => r.Id.ToString() == roleId));
    public Task<ApplicationRole?> FindByNameAsync(string normalizedRoleName, CancellationToken ct) => Task.FromResult(FindByNormalizedName(normalizedRoleName));
    public void Dispose() { }

    public Task<IList<Claim>> GetClaimsAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult<IList<Claim>>(RoleClaims.Where(x => x.RoleId == role.Id).Select(x => x.Claim).ToList());
    public Task AddClaimAsync(ApplicationRole role, Claim claim, CancellationToken ct) { RoleClaims.Add((role.Id, claim)); return Task.CompletedTask; }
    public Task RemoveClaimAsync(ApplicationRole role, Claim claim, CancellationToken ct) { RoleClaims.RemoveAll(x => x.RoleId == role.Id && x.Claim.Type == claim.Type && x.Claim.Value == claim.Value); return Task.CompletedTask; }
}
