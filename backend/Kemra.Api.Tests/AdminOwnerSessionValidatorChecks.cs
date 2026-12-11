using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Kemra.Api;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>No-database checks for per-request Owner/session revalidation.</summary>
public static class AdminOwnerSessionValidatorChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        var user = new ApplicationUser
        {
            Id = 1,
            UserName = "owner@example.test",
            Email = "owner@example.test",
            SecurityStamp = "stamp",
            LockoutEnabled = true
        };

        await checkAsync("Valid Owner session remains authorized", async () =>
        {
            var users = Fake(user, owner: true, lockedOut: false, securityStamp: "stamp");
            return await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", AdminRoles.Owner, "stamp"), users);
        });

        await checkAsync("Revoked Owner role loses access", async () =>
        {
            var users = Fake(user, owner: false, lockedOut: false, securityStamp: "stamp");
            return !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", AdminRoles.Owner, "stamp"), users);
        });

        await checkAsync("Disabled/locked-out user loses access", async () =>
        {
            var users = Fake(user, owner: true, lockedOut: true, securityStamp: "stamp");
            return !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", AdminRoles.Owner, "stamp"), users);
        });

        // T3: IsEnabled=false ALONE must reject (not locked out, security stamp still matches,
        // Owner role still present) — the IsEnabled gate is isolated from lockout/stamp effects.
        await checkAsync("T3: IsEnabled=false alone (matching stamp, not locked out) loses access", async () =>
        {
            var disabledUser = new ApplicationUser
            {
                Id = 1,
                UserName = "owner@example.test",
                Email = "owner@example.test",
                SecurityStamp = "stamp",
                LockoutEnabled = true,
                IsEnabled = false
            };
            var users = Fake(disabledUser, owner: true, lockedOut: false, securityStamp: "stamp");
            return !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", AdminRoles.Owner, "stamp"), users);
        });

        await checkAsync("T3: ValidateAsync rejects and signs out an IsEnabled=false session", async () =>
        {
            var disabledUser = new ApplicationUser
            {
                Id = 1,
                UserName = "owner@example.test",
                Email = "owner@example.test",
                SecurityStamp = "stamp",
                LockoutEnabled = true,
                IsEnabled = false
            };
            var users = Fake(disabledUser, owner: true, lockedOut: false, securityStamp: "stamp");
            var services = new ServiceCollection();
            services.AddSingleton<UserManager<ApplicationUser>>(users);
            using var provider = services.BuildServiceProvider();
            var scheme = new AuthenticationScheme(
                IdentityConstants.ApplicationScheme,
                IdentityConstants.ApplicationScheme,
                typeof(CookieAuthenticationHandler));
            var http = new DefaultHttpContext { RequestServices = provider };
            var principal = Principal("1", AdminRoles.Owner, "stamp");
            var context = new CookieValidatePrincipalContext(
                http,
                scheme,
                new CookieAuthenticationOptions(),
                new AuthenticationTicket(principal, scheme.Name));

            await AdminOwnerSessionValidator.ValidateAsync(context);

            return context.Principal is null;
        });

        await checkAsync("Security-stamp invalidation rejects old session", async () =>
        {
            var users = Fake(user, owner: true, lockedOut: false, securityStamp: "new-stamp");
            return !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", AdminRoles.Owner, "old-stamp"), users);
        });

        await checkAsync("Anonymous request denied", async () =>
            !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(new ClaimsPrincipal(new ClaimsIdentity()), Fake(user, true, false, "stamp")));

        await checkAsync("Non-Owner request denied", async () =>
        {
            var users = Fake(user, owner: false, lockedOut: false, securityStamp: "stamp");
            return !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("1", "Viewer", "stamp"), users);
        });

        await checkAsync("Missing user denied", async () =>
            !await AdminOwnerSessionValidator.IsAuthorizedOwnerAsync(Principal("999", AdminRoles.Owner, "stamp"), Fake(null, true, false, "stamp")));

        await checkAsync("Validator fails closed when UserManager dependency cannot be resolved", async () =>
        {
            var http = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().BuildServiceProvider()
            };
            var scheme = new AuthenticationScheme(
                IdentityConstants.ApplicationScheme,
                IdentityConstants.ApplicationScheme,
                typeof(CookieAuthenticationHandler));
            var options = new CookieAuthenticationOptions();
            var ticket = new AuthenticationTicket(Principal("1", AdminRoles.Owner, "stamp"), IdentityConstants.ApplicationScheme);
            var context = new CookieValidatePrincipalContext(http, scheme, options, ticket);

            await AdminOwnerSessionValidator.ValidateAsync(context);

            return context.Principal is null;
        });

        await checkAsync("ValidateAsync rejects an authenticated session whose user is no longer Owner", async () =>
        {
            var users = Fake(user, owner: false, lockedOut: false, securityStamp: "stamp");
            var services = new ServiceCollection();
            services.AddSingleton<UserManager<ApplicationUser>>(users);
            using var provider = services.BuildServiceProvider();
            var scheme = new AuthenticationScheme(
                IdentityConstants.ApplicationScheme,
                IdentityConstants.ApplicationScheme,
                typeof(CookieAuthenticationHandler));
            var http = new DefaultHttpContext { RequestServices = provider };
            var principal = Principal("1", AdminRoles.Owner, "stamp");
            var context = new CookieValidatePrincipalContext(
                http,
                scheme,
                new CookieAuthenticationOptions(),
                new AuthenticationTicket(principal, scheme.Name));

            await AdminOwnerSessionValidator.ValidateAsync(context);

            return context.Principal is null;
        });

        await checkAsync("ValidateAsync rejects a changed security stamp before principal reconstruction", async () =>
        {
            var users = Fake(user, owner: true, lockedOut: false, securityStamp: "new-stamp");
            var services = new ServiceCollection();
            services.AddSingleton<UserManager<ApplicationUser>>(users);
            using var provider = services.BuildServiceProvider();
            var scheme = new AuthenticationScheme(
                IdentityConstants.ApplicationScheme,
                IdentityConstants.ApplicationScheme,
                typeof(CookieAuthenticationHandler));
            var http = new DefaultHttpContext { RequestServices = provider };
            var principal = Principal("1", AdminRoles.Owner, "old-stamp");
            var context = new CookieValidatePrincipalContext(
                http,
                scheme,
                new CookieAuthenticationOptions(),
                new AuthenticationTicket(principal, scheme.Name));

            await AdminOwnerSessionValidator.ValidateAsync(context);

            return context.Principal is null;
        });

        await checkAsync("TryAuthorizeOwnerAsync returns user only when fully authorized", async () =>
        {
            var users = Fake(user, owner: true, lockedOut: false, securityStamp: "stamp");
            var ok = await AdminOwnerSessionValidator.TryAuthorizeOwnerAsync(Principal("1", AdminRoles.Owner, "stamp"), users);
            return ok.Success && ok.User is not null && ok.User.Id == 1;
        });
    }

    private static ClaimsPrincipal Principal(string id, string role, string securityStamp) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, id),
            new Claim(ClaimTypes.Role, role),
            new Claim("AspNet.Identity.SecurityStamp", securityStamp)
        ], IdentityConstants.ApplicationScheme));

    private static FakeUserManager Fake(ApplicationUser? user, bool owner, bool lockedOut, string securityStamp) =>
        new(user, owner, lockedOut, securityStamp);

    private sealed class FakeUserManager : UserManager<ApplicationUser>
    {
        private readonly ApplicationUser? _user;
        private readonly bool _owner;
        private readonly bool _lockedOut;
        private readonly string _securityStamp;

        public FakeUserManager(ApplicationUser? user, bool owner, bool lockedOut, string securityStamp)
            : base(new NoopUserStore(),
                global::Microsoft.Extensions.Options.Options.Create(new IdentityOptions()),
                new PasswordHasher<ApplicationUser>(),
                [],
                [],
                new UpperInvariantLookupNormalizer(),
                new IdentityErrorDescriber(),
                services: new ServiceCollectionShim(),
                NullLogger<UserManager<ApplicationUser>>.Instance)
        {
            _user = user;
            _owner = owner;
            _lockedOut = lockedOut;
            _securityStamp = securityStamp;
        }

        public override Task<ApplicationUser?> FindByIdAsync(string userId) => Task.FromResult(_user);
        public override Task<bool> IsInRoleAsync(ApplicationUser user, string role) => Task.FromResult(_owner && role == AdminRoles.Owner);
        public override Task<bool> IsLockedOutAsync(ApplicationUser user) => Task.FromResult(_lockedOut);
        public override Task<string> GetSecurityStampAsync(ApplicationUser user) => Task.FromResult(_securityStamp);
    }

    private sealed class ServiceCollectionShim : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class NoopUserStore : IUserStore<ApplicationUser>
    {
        public void Dispose() { }
        public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.Id.ToString());
        public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);
        public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.NormalizedUserName);
        public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
        public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
    }
}
