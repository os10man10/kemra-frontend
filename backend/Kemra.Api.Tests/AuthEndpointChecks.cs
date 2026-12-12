using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Harness-only checks for the admin auth endpoints. CSRF, CORS, rate limiting and the
/// Owner-only logout policy are exercised over HTTP; real credential checks against the
/// Identity store are deferred because they need a disposable database.
/// </summary>
public static class AuthEndpointChecks
{
    private const string OwnerSignInRoute = "/__smoke/sign-in-owner";
    private const string ViewerSignInRoute = "/__smoke/sign-in-viewer";
    private const string RoleFailsRoute = "/__smoke/sign-in-role-fails";
    private const string RoleThrowsRoute = "/__smoke/sign-in-role-throws";
    private const string AuthCookieMarker = "Identity.Application";

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, Task> withAppAsync)
    {
        // WP4: lifecycle disable writes its audit row in the same operation, with a safe
        // payload (no password, hash, or security stamp). EF InMemory context + persisted
        // in-memory identity store; no SQL is contacted.
        await checkAsync("WP4 audit: DisableAsync writes AdminUserDisabled with actor/target and no secrets", async () =>
        {
            var store = new TestPersistedIdentityStore();
            var actorSeed = store.SeedOwner("actor@example.test", "NotARealPassword1!");
            var targetSeed = store.SeedOwner("target@example.test", "NotARealPassword1!");
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase("kemra-audit-tests-" + Guid.NewGuid().ToString("N"))
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            await using var db = new KemraDbContext(options);
            var userManager = new UserManager<ApplicationUser>(
                store.Users, Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
                [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                null!, NullLogger<UserManager<ApplicationUser>>.Instance);
            var roleManager = new RoleManager<ApplicationRole>(
                store.Roles, [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                NullLogger<RoleManager<ApplicationRole>>.Instance);
            var lifecycle = new AdminAccountLifecycleService(userManager, roleManager, db);
            var actor = await userManager.FindByIdAsync(actorSeed.Id.ToString());
            var result = actor is null ? null : await lifecycle.DisableAsync(actor, targetSeed.Id);
            var row = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync();
            return result is { Success: true }
                && row is not null
                && row.Action == "AdminUserDisabled"
                && row.ActorKind == "Admin"
                && row.AdminUserId == actorSeed.Id
                && row.EntityType == "AdminUser"
                && row.EntityId == targetSeed.Id.ToString()
                && row.AfterJson is not null
                && !row.AfterJson.Contains("NotARealPassword1!", StringComparison.Ordinal)
                && (targetSeed.PasswordHash is null || !row.AfterJson.Contains(targetSeed.PasswordHash, StringComparison.Ordinal))
                && (targetSeed.SecurityStamp is null || !row.AfterJson.Contains(targetSeed.SecurityStamp, StringComparison.Ordinal));
        });

        await checkAsync("PH02 reset: Owner reset rotates stamp, audits without secrets; non-Owner actor is rejected", async () =>
        {
            var store = new TestPersistedIdentityStore();
            var actorSeed = store.SeedOwner("owner-reset@example.test", "NotARealPassword1!");
            var targetSeed = store.SeedOwner("employee-reset@example.test", "OldPassword!234");
            var options = new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase("kemra-reset-tests-" + Guid.NewGuid().ToString("N"))
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            await using var db = new KemraDbContext(options);
            var userManager = new UserManager<ApplicationUser>(
                store.Users, Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
                [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                null!, NullLogger<UserManager<ApplicationUser>>.Instance);
            var roleManager = new RoleManager<ApplicationRole>(
                store.Roles, [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                NullLogger<RoleManager<ApplicationRole>>.Instance);
            var lifecycle = new AdminAccountLifecycleService(userManager, roleManager, db);
            var actor = await userManager.FindByIdAsync(actorSeed.Id.ToString());
            var targetBefore = await userManager.FindByIdAsync(targetSeed.Id.ToString());
            var stampBefore = targetBefore?.SecurityStamp;
            var employee = new ApplicationUser
            {
                UserName = "plain-employee@example.test",
                Email = "plain-employee@example.test",
                EmailConfirmed = true,
            };
            var createEmployee = await userManager.CreateAsync(employee, "EmployeePassword!1");
            if (!createEmployee.Succeeded || actor is null) return false;
            var employeeDenied = await lifecycle.ResetPasswordByOwnerAsync(employee, targetSeed.Id, "AttackerChosen!1");
            var result = await lifecycle.ResetPasswordByOwnerAsync(actor, targetSeed.Id, "NewPassword!234");
            var targetAfter = await userManager.FindByIdAsync(targetSeed.Id.ToString());
            var row = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync();
            return !employeeDenied.Success
                && result.Success
                && targetAfter is not null
                && await userManager.CheckPasswordAsync(targetAfter, "NewPassword!234")
                && !await userManager.CheckPasswordAsync(targetAfter, "OldPassword!234")
                && !string.Equals(stampBefore, targetAfter.SecurityStamp, StringComparison.Ordinal)
                && row is not null
                && row.Action == "AdminUserPasswordReset"
                && row.AdminUserId == actorSeed.Id
                && row.EntityId == targetSeed.Id.ToString()
                && row.AfterJson is not null
                && !row.AfterJson.Contains("NewPassword!234", StringComparison.Ordinal)
                && !row.AfterJson.Contains("OldPassword!234", StringComparison.Ordinal);
        });

        await withAppAsync("Development", async (app, client) =>
        {
            using var cookies = CreateCookieClient(client);

            await checkAsync("GET /api/v1/admin/auth/csrf returns a token, cookie and no-store", async () =>
            {
                var response = await cookies.GetAsync(AuthEndpoints.CsrfRoute);
                var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
                var setCookie = response.Headers.TryGetValues("Set-Cookie", out var values)
                    ? values.ToArray()
                    : [];
                var cacheControl = response.Headers.TryGetValues("Cache-Control", out var cache)
                    ? cache.ToArray()
                    : [];

                return response.StatusCode == HttpStatusCode.OK
                    && payload is { Token.Length: > 0 }
                    && cacheControl.Any(value => value.Contains("no-store", StringComparison.OrdinalIgnoreCase))
                    && setCookie.Any(value => value.Contains(".Kemra.Antiforgery", StringComparison.Ordinal));
            });

            await checkAsync("Development antiforgery cookie omits Secure on the local HTTP endpoint", async () =>
            {
                // A fresh jar is needed: an existing antiforgery cookie is not re-issued.
                using var fresh = CreateCookieClient(client);
                var response = await fresh.GetAsync(AuthEndpoints.CsrfRoute);
                var setCookie = response.Headers.TryGetValues("Set-Cookie", out var values)
                    ? values.ToArray()
                    : [];

                return setCookie.Any(value =>
                    value.Contains(".Kemra.Antiforgery", StringComparison.Ordinal)
                    && !value.Contains("secure", StringComparison.OrdinalIgnoreCase));
            });

            var csrfToken = await GetCsrfTokenAsync(cookies);

            await checkAsync("Unknown-email timing verification fails generically without a database", () =>
            {
                using var scope = app.Services.CreateScope();
                var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<ApplicationUser>>();
                var wrong = AuthEndpoints.VerifyDummyPasswordHash(hasher, "NotARealPassword1!");
                var empty = AuthEndpoints.VerifyDummyPasswordHash(hasher, string.Empty);

                return Task.FromResult(
                    wrong == PasswordVerificationResult.Failed
                    && empty == PasswordVerificationResult.Failed);
            });

            await checkAsync("Login without a CSRF header is rejected", async () =>
            {
                var response = await PostLoginAsync(cookies, null);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("Login with a wrong CSRF header is rejected", async () =>
            {
                var response = await PostLoginAsync(cookies, "wrong-token");
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("Login with a valid CSRF header fails generically for an unknown user", async () =>
            {
                var response = await PostLoginAsync(cookies, csrfToken);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.Unauthorized
                    && !body.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase)
                    && !body.Contains("SqlException", StringComparison.OrdinalIgnoreCase)
                    && !body.Contains("password", StringComparison.OrdinalIgnoreCase)
                    && !await ContainsCsrfTokenAsync(response, csrfToken)
                    && !HasAuthCookie(response);
            });

            await checkAsync("Anonymous logout is rejected with 401", async () =>
            {
                using var anonymous = CreateCookieClient(client);
                var response = await anonymous.PostAsync(AuthEndpoints.LogoutRoute, null);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("Anonymous session probe is rejected with 401", async () =>
            {
                using var anonymous = CreateCookieClient(client);
                var response = await anonymous.GetAsync(AuthEndpoints.SessionRoute);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });

            await checkAsync("CORS allows credentials only for a configured origin", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
                request.Headers.TryAddWithoutValidation("Origin", "http://localhost:5173");
                var response = await client.SendAsync(request);

                var allowedOrigin = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins)
                    ? origins.SingleOrDefault()
                    : null;
                var allowCredentials = response.Headers.TryGetValues("Access-Control-Allow-Credentials", out var credentials)
                    ? credentials.SingleOrDefault()
                    : null;

                return allowedOrigin == "http://localhost:5173"
                    && allowCredentials == "true";
            });

            await checkAsync("CORS does not allow credentials for an unknown origin", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
                request.Headers.TryAddWithoutValidation("Origin", "https://not-allowed.example");
                var response = await client.SendAsync(request);

                return !response.Headers.Contains("Access-Control-Allow-Origin")
                    && !response.Headers.Contains("Access-Control-Allow-Credentials");
            });

            await checkAsync("Owner-protected admin routes are limited to implemented features", () =>
            {
                var routes = app.Services.GetServices<EndpointDataSource>()
                    .SelectMany(source => source.Endpoints)
                    .OfType<RouteEndpoint>()
                    .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
                    .ToArray();

                var adminRoutes = routes
                    .Where(route => route.StartsWith("/api/v1/admin", StringComparison.Ordinal))
                    .OrderBy(route => route, StringComparer.Ordinal)
                    .ToArray();

                string[] expected =
                [
                    AuthEndpoints.CsrfRoute,
                    AuthEndpoints.LoginRoute,
                    AuthEndpoints.LogoutRoute,
                    AuthEndpoints.SessionRoute,
                    // GET and POST share the same category route; GET, PUT and DELETE share the by-id route.
                    AdminCatalogEndpoints.CategoriesRoute,
                    AdminCatalogEndpoints.CategoriesRoute,
                    AdminCatalogEndpoints.CategoryByIdRoute,
                    AdminCatalogEndpoints.CategoryByIdRoute,
                    AdminCatalogEndpoints.CategoryByIdRoute,
                    // GET and POST share the collections route; PUT and DELETE share the by-id route.
                    AdminCatalogEndpoints.CollectionsRoute,
                    AdminCatalogEndpoints.CollectionsRoute,
                    AdminCatalogEndpoints.CollectionByIdRoute,
                    AdminCatalogEndpoints.CollectionByIdRoute,
                    // GET and POST share the products route.
                    AdminCatalogEndpoints.ProductsRoute,
                    AdminCatalogEndpoints.ProductsRoute,
                    // P2 by-id route: GET, PUT, PATCH and DELETE.
                    AdminCatalogEndpoints.ProductByIdRoute,
                    AdminCatalogEndpoints.ProductByIdRoute,
                    AdminCatalogEndpoints.ProductByIdRoute,
                    AdminCatalogEndpoints.ProductByIdRoute,
                    // Media library: GET + POST share /media; GET + DELETE share /media/{id:int}.
                    MediaEndpoints.AdminRoute + "/",
                    MediaEndpoints.AdminRoute + "/",
                    MediaEndpoints.AdminRoute + "/{id:int}",
                    MediaEndpoints.AdminRoute + "/{id:int}",
                    MediaEndpoints.AdminRoute + "/{id:int}",
                    // Marketing collection product links: GET + PUT share /collections/{id}/products.
                    AdminCatalogEndpoints.CollectionsRoute + "/{id}/products",
                    AdminCatalogEndpoints.CollectionsRoute + "/{id}/products",
                    // Inventory adjustments and movement history.
                    "/api/v1/admin/catalog/inventory/movements",
                    "/api/v1/admin/catalog/inventory/adjustments",
                    // Existing variant management.
                    "/api/v1/admin/catalog/products/{id:int}/variants",
                    // Server orders: list and state update.
                    "/api/v1/admin/orders/",
                    "/api/v1/admin/orders/{id:int}",
                    // Server discounts: list, create and update.
                    "/api/v1/admin/discounts/",
                    "/api/v1/admin/discounts/",
                    "/api/v1/admin/discounts/{id:int}",
                    // Single-store settings.
                    StoreSettingsEndpoints.AdminRoute + "/",
                    StoreSettingsEndpoints.AdminRoute + "/",
                    // Server banners: GET + POST share the route; GET, PUT and DELETE share the by-id route.
                    BannerEndpoints.AdminBannersRoute + "/",
                    BannerEndpoints.AdminBannersRoute + "/",
                    BannerEndpoints.BannerByIdRoute,
                    BannerEndpoints.BannerByIdRoute,
                    BannerEndpoints.BannerByIdRoute,
                    // Admin user management (PH02 Batch 4): list + create share the route.
                    AdminUsersEndpoints.UsersRoute + "/",
                    AdminUsersEndpoints.UsersRoute + "/",
                    AdminUsersEndpoints.UsersRoute + "/{id:int}/disable",
                    AdminUsersEndpoints.UsersRoute + "/{id:int}/enable",
                    AdminUsersEndpoints.UsersRoute + "/{id:int}/roles",
                    AdminUsersEndpoints.UsersRoute + "/{id:int}/reset-password",
                    AdminUsersEndpoints.UsersRoute + "/roles/permissions",
                    AdminUsersEndpoints.UsersRoute + "/roles/permissions/revoke",
                    // Batch 1 party masters: customers (list/create, get/update, lifecycle,
                    // contacts + revoke + challenges, addresses, orders, suggestions).
                    "/api/v1/admin/customers/",
                    "/api/v1/admin/customers/",
                    "/api/v1/admin/customers/{id:int}",
                    "/api/v1/admin/customers/{id:int}",
                    "/api/v1/admin/customers/{id:int}/disable",
                    "/api/v1/admin/customers/{id:int}/enable",
                    "/api/v1/admin/customers/{id:int}/contacts",
                    "/api/v1/admin/customers/{id:int}/contacts",
                    "/api/v1/admin/customers/{id:int}/contacts/{contactId:int}",
                    "/api/v1/admin/customers/{id:int}/contacts/{contactId:int}/revoke",
                    "/api/v1/admin/customers/{id:int}/contacts/{contactId:int}/challenges",
                    "/api/v1/admin/customers/{id:int}/contacts/{contactId:int}/challenges/complete",
                    "/api/v1/admin/customers/{id:int}/addresses",
                    "/api/v1/admin/customers/{id:int}/addresses",
                    "/api/v1/admin/customers/{id:int}/addresses/{addressId:int}",
                    "/api/v1/admin/customers/{id:int}/addresses/{addressId:int}",
                    "/api/v1/admin/customers/{id:int}/orders",
                    "/api/v1/admin/customers/{id:int}/link-suggestions",
                    // Batch 1 party masters: suppliers (list/create, get/update, lifecycle,
                    // contacts, addresses).
                    "/api/v1/admin/suppliers/",
                    "/api/v1/admin/suppliers/",
                    "/api/v1/admin/suppliers/{id:int}",
                    "/api/v1/admin/suppliers/{id:int}",
                    "/api/v1/admin/suppliers/{id:int}/disable",
                    "/api/v1/admin/suppliers/{id:int}/enable",
                    "/api/v1/admin/suppliers/{id:int}/contacts",
                    "/api/v1/admin/suppliers/{id:int}/contacts",
                    "/api/v1/admin/suppliers/{id:int}/contacts/{contactId:int}",
                    "/api/v1/admin/suppliers/{id:int}/contacts/{contactId:int}",
                    "/api/v1/admin/suppliers/{id:int}/addresses",
                    "/api/v1/admin/suppliers/{id:int}/addresses",
                    "/api/v1/admin/suppliers/{id:int}/addresses/{addressId:int}",
                    "/api/v1/admin/suppliers/{id:int}/addresses/{addressId:int}"
                ];
                Array.Sort(expected, StringComparer.Ordinal);

                if (!adminRoutes.SequenceEqual(expected))
                {
                    Console.WriteLine("      actual admin routes: " + string.Join(" | ", adminRoutes));
                    Console.WriteLine("      expected admin routes: " + string.Join(" | ", expected));
                }

                return Task.FromResult(
                    adminRoutes.SequenceEqual(expected)
                    && !routes.Any(route =>
                        route is "/login" or "/logout" or "/register"
                        || route.Contains("forgot-password", StringComparison.OrdinalIgnoreCase)
                        || route.Contains("change-password", StringComparison.OrdinalIgnoreCase)
                        || route.Contains("2fa", StringComparison.OrdinalIgnoreCase)));
            });
        }, null);

        await withAppAsync("Development", async (app, client) =>
        {
            using var cookies = CreateCookieClient(client);

            // The harness sign-in stands in for a successful Owner login because a real
            // credential check needs an Identity store, which is deliberately not used here.
            var anonymousToken = await GetCsrfTokenAsync(cookies);
            var signIn = await cookies.PostAsync(OwnerSignInRoute, null);
            var ownerToken = await GetCsrfTokenAsync(cookies);

            await checkAsync("Owner sign-in harness succeeded", () =>
                Task.FromResult(signIn.StatusCode == HttpStatusCode.OK));

            // Owner session probe under hardened per-request validation is covered with a real
            // in-memory store below + on a real disposable store in DisposableOwnerCsrfChecks.

            await checkAsync("CSRF fetched after login differs from the anonymous token", () =>
                Task.FromResult(
                    anonymousToken.Length > 0
                    && ownerToken.Length > 0
                    && ownerToken != anonymousToken));
        await WithInMemoryOwnerAppAsync(async (cookies, _) =>
        {
            using var csrfResponse = await cookies.GetAsync(AuthEndpoints.CsrfRoute);
            var anonymousToken = (await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>())?.Token ?? string.Empty;
            var csrfSetCookie = csrfResponse.Headers.TryGetValues("Set-Cookie", out var csrfSetCookieValues)
                ? csrfSetCookieValues.ToArray()
                : [];
            await checkAsync("HTTPS development antiforgery cookie carries the Secure attribute", () =>
                Task.FromResult(cookies.BaseAddress?.Scheme == Uri.UriSchemeHttps
                    && csrfSetCookie.Any(value => value.Contains(".Kemra.Antiforgery", StringComparison.Ordinal)
                        && value.Contains("secure", StringComparison.OrdinalIgnoreCase))));
            var signIn = await SignInRealAsync(cookies, "owner@example.test", anonymousToken);
            var ownerToken = await GetCsrfTokenAsync(cookies);

            await checkAsync("Owner session probe returns 200 with roles/permissions and no personal data", async () =>
            {
                var response = await cookies.GetAsync(AuthEndpoints.SessionRoute);
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var properties = document.RootElement.EnumerateObject().ToArray();
                var names = properties.Select(p => p.Name).ToArray();
                var roles = document.RootElement.TryGetProperty("roles", out var rolesEl) && rolesEl.ValueKind == JsonValueKind.Array
                    ? rolesEl.EnumerateArray().Select(e => e.GetString()).ToArray() : [];
                var permissions = document.RootElement.TryGetProperty("permissions", out var permsEl) && permsEl.ValueKind == JsonValueKind.Array
                    ? permsEl.EnumerateArray().Select(e => e.GetString()).ToArray() : [];
                return signIn
                    && response.StatusCode == HttpStatusCode.OK
                    && properties.Length == 3
                    && names.SequenceEqual(["authenticated", "roles", "permissions"], StringComparer.Ordinal)
                    && properties[0].Value.ValueKind == JsonValueKind.True
                    && roles.Contains("Owner")
                    && permissions.Length == AdminPermissions.All.Count
                    && !names.Any(n => n.Contains("email", StringComparison.OrdinalIgnoreCase) || n.Contains("id", StringComparison.OrdinalIgnoreCase));
            });

            await checkAsync("CSRF fetched after login works for the Owner-only logout", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, ownerToken);
                var response = await cookies.SendAsync(request);
                return signIn && response.StatusCode == HttpStatusCode.OK;
            });
        }, seedViewer: false);

        // T1: a disabled Owner (IsEnabled=false) with the CORRECT password is rejected
        // with the generic credential failure, no authentication cookie is issued, and
        // no valid session exists afterwards. Real login endpoint + persisted store.
        await WithInMemoryOwnerAppAsync(async (cookies, store) =>
        {
            var owner = store.FindUser(1);
            if (owner is not null) { owner.IsEnabled = false; }
            var token = await GetCsrfTokenAsync(cookies);
            var login = await PostLoginAsync(cookies, token);
            var loginBody = await login.Content.ReadAsStringAsync();
            var sessionAfter = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            await checkAsync("T1: disabled Owner login rejected generically with no auth cookie", () =>
                Task.FromResult(owner is not null
                    && login.StatusCode == HttpStatusCode.Unauthorized
                    && !HasAuthCookie(login)
                    && loginBody.Contains("Invalid credentials", StringComparison.OrdinalIgnoreCase)
                    && sessionAfter.StatusCode == HttpStatusCode.Unauthorized));
        }, seedViewer: false);

        // T2/T5/T4: genuine login -> DisableAsync via the real lifecycle service over the
        // same persisted store -> pre-disable cookie rejected with no protected content;
        // EnableAsync does not resurrect the old cookie, but a fresh login succeeds.
        await WithInMemoryOwnerAppAsync(async (cookies, store) =>
        {
            var actorSeed = store.SeedOwner("actor@example.test", "NotARealPassword1!");
            var token = await GetCsrfTokenAsync(cookies);
            var login = await PostLoginAsync(cookies, token);
            var sessionBefore = await cookies.GetAsync(AuthEndpoints.SessionRoute);

            var userManager = new UserManager<ApplicationUser>(
                store.Users, Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
                [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                null!, NullLogger<UserManager<ApplicationUser>>.Instance);
            var roleManager = new RoleManager<ApplicationRole>(
                store.Roles, [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
                NullLogger<RoleManager<ApplicationRole>>.Instance);
            var lifecycleDb = new KemraDbContext(new DbContextOptionsBuilder<KemraDbContext>()
                .UseInMemoryDatabase("kemra-auth-lifecycle-" + Guid.NewGuid().ToString("N"))
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options);
            var lifecycle = new AdminAccountLifecycleService(userManager, roleManager, lifecycleDb);
            var actor = await userManager.FindByIdAsync(actorSeed.Id.ToString());
            var disableResult = actor is null ? null : await lifecycle.DisableAsync(actor, 1);

            var sessionAfter = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            var sessionBody = await sessionAfter.Content.ReadAsStringAsync();
            var catalogAfter = await cookies.GetAsync("/api/v1/admin/catalog/products");
            var catalogBody = await catalogAfter.Content.ReadAsStringAsync();

            await checkAsync("T2: real login succeeds and protected session works before disable", () =>
                Task.FromResult(login.StatusCode == HttpStatusCode.OK
                    && sessionBefore.StatusCode == HttpStatusCode.OK));

            await checkAsync("T2/T5: pre-disable cookie rejected after real DisableAsync with no protected content leaked", () =>
                Task.FromResult(disableResult is { Success: true }
                    && sessionAfter.StatusCode == HttpStatusCode.Unauthorized
                    && !sessionBody.Contains("\"authenticated\":true", StringComparison.OrdinalIgnoreCase)
                    && catalogAfter.StatusCode == HttpStatusCode.Unauthorized
                    && !catalogBody.Contains("owner@example.test", StringComparison.OrdinalIgnoreCase)));

            var enableResult = actor is null ? null : await lifecycle.EnableAsync(actor, 1);
            var oldCookieSession = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            var freshToken = await GetCsrfTokenAsync(cookies);
            var relogin = await PostLoginAsync(cookies, freshToken);
            var sessionAfterRelogin = await cookies.GetAsync(AuthEndpoints.SessionRoute);

            await checkAsync("T4: old cookie stays rejected after re-enable; fresh login succeeds", () =>
                Task.FromResult(enableResult is { Success: true }
                    && oldCookieSession.StatusCode == HttpStatusCode.Unauthorized
                    && relogin.StatusCode == HttpStatusCode.OK
                    && sessionAfterRelogin.StatusCode == HttpStatusCode.OK));
        }, seedViewer: false);

        // WP2: a permissioned non-Owner admin can probe the session and log out through
        // the real login endpoint (login gate admits holders of any stored permission).
        await WithInMemoryOwnerAppAsync(async (cookies, store) =>
        {
            var viewerRole = store.Roles.Roles.First(r => r.Name == "Viewer");
            store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead)));
            var token = await GetCsrfTokenAsync(cookies);
            using var loginReq = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LoginRoute)
            {
                Content = JsonContent.Create(new { email = "viewer@example.test", password = "NotARealPassword1!" })
            };
            loginReq.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
            var login = await cookies.SendAsync(loginReq);
            var session = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            var logoutToken = await GetCsrfTokenAsync(cookies);
            using var logoutReq = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
            logoutReq.Headers.Add(AuthEndpoints.CsrfHeaderName, logoutToken);
            var logout = await cookies.SendAsync(logoutReq);
            var afterLogout = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            await checkAsync("WP2: permissioned non-Owner can probe session and log out", () =>
                Task.FromResult(login.StatusCode == HttpStatusCode.OK
                    && session.StatusCode == HttpStatusCode.OK
                    && logout.StatusCode == HttpStatusCode.OK
                    && afterLogout.StatusCode == HttpStatusCode.Unauthorized));
        }, seedViewer: true);

        await WithInMemoryOwnerAppAsync(async (cookies, _) =>
        {
            var anonymousToken = await GetCsrfTokenAsync(cookies);
            var signIn = await SignInRealAsync(cookies, "owner@example.test", anonymousToken);
            var response = await cookies.PostAsync(AuthEndpoints.LogoutRoute, null);
            await checkAsync("Logout without CSRF is rejected for an authenticated Owner", () =>
                Task.FromResult(signIn && response.StatusCode == HttpStatusCode.BadRequest));
        }, seedViewer: false);

        await WithInMemoryOwnerAppAsync(async (cookies, _) =>
        {
            var token = await GetCsrfTokenAsync(cookies);
            var signIn = await SignInRealAsync(cookies, "viewer@example.test", token);
            var csrfToken = await GetCsrfTokenAsync(cookies);

            using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
            request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
            var logoutResp = await cookies.SendAsync(request);
            await checkAsync("Logout with CSRF rejects a session that is no longer Owner", () =>
                Task.FromResult(signIn && logoutResp.StatusCode == HttpStatusCode.Unauthorized));

            var sessionResp = await cookies.GetAsync(AuthEndpoints.SessionRoute);
            await checkAsync("Session probe rejects a session that is no longer Owner", () =>
                Task.FromResult(signIn && sessionResp.StatusCode == HttpStatusCode.Unauthorized));
        }, seedViewer: true);
await checkAsync("A rejected role check issues no authentication cookie", async () =>
            {
                var response = await client.PostAsync(RoleFailsRoute, null);
                return response.StatusCode == HttpStatusCode.Unauthorized
                    && !HasAuthCookie(response)
                    && !await ContainsCsrfTokenAsync(response);
            });

            await checkAsync("An exception in the role check issues no authentication cookie", async () =>
            {
                var response = await client.PostAsync(RoleThrowsRoute, null);
                return response.StatusCode == HttpStatusCode.ServiceUnavailable
                    && !HasAuthCookie(response)
                    && !await ContainsCsrfTokenAsync(response);
            });
        }, ConfigureSignInHarness);

        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("Login attempts are rate limited with 429", async () =>
            {
                var statuses = new List<HttpStatusCode>();
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    var response = await PostLoginAsync(client, null);
                    statuses.Add(response.StatusCode);
                }

                return statuses.Take(5).All(status => status == HttpStatusCode.BadRequest)
                    && statuses[5] == HttpStatusCode.TooManyRequests;
            });
        }, null);
    }

    /// <summary>
    /// Regression for the local http://localhost:5080 setup: SameAsRequest must let the
    /// antiforgery endpoint issue a token over plain http in Development. The main auth
    /// checks stay on HTTPS so the Secure attribute is still exercised.
    /// </summary>
    public static async Task RunDevelopmentHttpCsrfCheckAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await withAppAsync("Development", async (_, client) =>
        {
            await checkAsync("GET antiforgery over plain http in Development returns 200, not 500", async () =>
            {
                var response = await client.GetAsync(AuthEndpoints.CsrfRoute);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                }

                return client.BaseAddress?.Scheme == Uri.UriSchemeHttp
                    && response.StatusCode == HttpStatusCode.OK;
            });
        }, null, ["--urls", "http://127.0.0.1:0"]);
    }

    private static HttpClient CreateCookieClient(HttpClient client) =>
        new(new HttpClientHandler
        {
            UseCookies = true,
            // Test-only: the smoke app uses an ephemeral self-signed certificate that is never
            // added to a Windows certificate store.
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        {
            BaseAddress = client.BaseAddress
        };

    private static async Task<string> GetCsrfTokenAsync(HttpClient client)
    {
        var response = await client.GetAsync(AuthEndpoints.CsrfRoute);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string? csrfToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LoginRoute)
        {
            Content = JsonContent.Create(new
            {
                email = "owner@example.test",
                password = "NotARealPassword1!"
            })
        };

        if (csrfToken is not null)
        {
            request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
        }

        return await client.SendAsync(request);
    }

    private static void ConfigureSignInHarness(WebApplication app)
    {
        app.MapPost(OwnerSignInRoute, context => SignInAsync(context, AdminRoles.Owner)).AllowAnonymous();
        app.MapPost(ViewerSignInRoute, context => SignInAsync(context, "Viewer")).AllowAnonymous();
        app.MapPost(RoleFailsRoute,
            (Delegate)(Func<HttpContext, Task<IResult>>)(context =>
                RunRoleFailureAsync(context, throwOnRoleCheck: false))).AllowAnonymous();
        app.MapPost(RoleThrowsRoute,
            (Delegate)(Func<HttpContext, Task<IResult>>)(context =>
                RunRoleFailureAsync(context, throwOnRoleCheck: true))).AllowAnonymous();
    }

    private static async Task SignInAsync(HttpContext context, string role)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Name, "owner@example.test"),
            new Claim(ClaimTypes.Role, role)
        };
        // Mirror SignInManager: embed the user's current security stamp so the
        // per-request validator (which requires it) accepts the harness session
        // even when FallbackPolicy authorization evaluates the principal first.
        var userManager = context.RequestServices.GetService<UserManager<ApplicationUser>>();
        var user = userManager is null ? null : await userManager.FindByIdAsync("1");
        if (user is not null)
        {
            claims.Add(new Claim(
                userManager!.Options.ClaimsIdentity.SecurityStampClaimType,
                await userManager.GetSecurityStampAsync(user)));
        }
        var identity = new ClaimsIdentity(claims, IdentityConstants.ApplicationScheme);

        await context.SignInAsync(
            IdentityConstants.ApplicationScheme,
            new ClaimsPrincipal(identity));

        context.Response.StatusCode = StatusCodes.Status200OK;
    }

    private static bool HasAuthCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
        && values.Any(value => value.Contains(AuthCookieMarker, StringComparison.OrdinalIgnoreCase));

    private static async Task<bool> ContainsCsrfTokenAsync(
        HttpResponseMessage response,
        string? knownToken = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        return body.Contains("csrf", StringComparison.OrdinalIgnoreCase)
            || body.Contains("\"token\"", StringComparison.OrdinalIgnoreCase)
            || (knownToken is not null && body.Contains(knownToken, StringComparison.Ordinal));
    }

    /// <summary>
    /// Calls the production sign-in helper with fakes: the password check succeeds, but the
    /// role check either rejects or throws. No cookie may be written on either path.
    /// </summary>
    private static async Task<IResult> RunRoleFailureAsync(HttpContext context, bool throwOnRoleCheck)
    {
        using var scope = context.RequestServices.CreateScope();
        var services = scope.ServiceProvider;

        var users = new FakeRoleUserManager(
            services.GetRequiredService<IUserStore<ApplicationUser>>(),
            services.GetRequiredService<IOptions<IdentityOptions>>(),
            services.GetRequiredService<IPasswordHasher<ApplicationUser>>(),
            services.GetServices<IUserValidator<ApplicationUser>>(),
            services.GetServices<IPasswordValidator<ApplicationUser>>(),
            services.GetRequiredService<ILookupNormalizer>(),
            services.GetRequiredService<IdentityErrorDescriber>(),
            services,
            services.GetRequiredService<ILogger<UserManager<ApplicationUser>>>(),
            throwOnRoleCheck);

        var signIn = new FakeSignInManager(
            users,
            services.GetService<IHttpContextAccessor>() ?? new HttpContextAccessor(),
            services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>(),
            services.GetRequiredService<IOptions<IdentityOptions>>(),
            services.GetRequiredService<ILogger<SignInManager<ApplicationUser>>>(),
            services.GetRequiredService<IAuthenticationSchemeProvider>(),
            services.GetRequiredService<IUserConfirmation<ApplicationUser>>());

        var user = new ApplicationUser
        {
            UserName = "owner@example.test",
            Email = "owner@example.test"
        };

        try
        {
            return await AuthEndpoints.SignInOwnerAsync(
                signIn, users, user, "NotARealPassword1!");
        }
        catch (Exception)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Authentication is temporarily unavailable.");
        }
    }

    private sealed class FakeRoleUserManager : UserManager<ApplicationUser>
    {
        private readonly bool _throwOnRoleCheck;

        public FakeRoleUserManager(
            IUserStore<ApplicationUser> store,
            IOptions<IdentityOptions> options,
            IPasswordHasher<ApplicationUser> passwordHasher,
            IEnumerable<IUserValidator<ApplicationUser>> userValidators,
            IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
            ILookupNormalizer keyNormalizer,
            IdentityErrorDescriber errors,
            IServiceProvider services,
            ILogger<UserManager<ApplicationUser>> logger,
            bool throwOnRoleCheck)
            : base(store, options, passwordHasher, userValidators, passwordValidators,
                keyNormalizer, errors, services, logger)
        {
            _throwOnRoleCheck = throwOnRoleCheck;
        }

        public override Task<bool> IsInRoleAsync(ApplicationUser user, string role) =>
            _throwOnRoleCheck
                ? throw new InvalidOperationException("simulated role-store failure")
                : Task.FromResult(false);

        // The combined Owner-or-permission sign-in gate also reads stored user claims;
        // this fake user has none, so a rejected role check must still reject overall.
        public override Task<IList<Claim>> GetClaimsAsync(ApplicationUser user) =>
            Task.FromResult<IList<Claim>>([]);
    }

    private sealed class FakeSignInManager : SignInManager<ApplicationUser>
    {
        public FakeSignInManager(
            UserManager<ApplicationUser> userManager,
            IHttpContextAccessor contextAccessor,
            IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
            IOptions<IdentityOptions> options,
            ILogger<SignInManager<ApplicationUser>> logger,
            IAuthenticationSchemeProvider schemes,
            IUserConfirmation<ApplicationUser> confirmation)
            : base(userManager, contextAccessor, claimsFactory, options, logger, schemes, confirmation)
        {
        }

        public override Task<SignInResult> CheckPasswordSignInAsync(
            ApplicationUser user, string password, bool lockoutOnFailure) =>
            Task.FromResult(SignInResult.Success);

        public override Task SignInAsync(
            ApplicationUser user, bool isPersistent, string? authenticationMethod = null) =>
            Task.CompletedTask;
    }

    /// <summary>
    /// Test-only app with a REAL in-memory Identity store + REAL SignInManager + production
    /// hardened per-request session validation + Owner policy + CSRF; NO database. Used for
    /// checks that need a genuine authenticated Owner / non-Owner session.
    /// </summary>
    private static async Task WithInMemoryOwnerAppAsync(
        Func<HttpClient, TestPersistedIdentityStore, Task> run,
        bool seedViewer)
    {
        var prevConn = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", null);
        var keyDir = Path.Combine(Path.GetTempPath(), "kemra-auth-dp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDir);
        var store = new TestPersistedIdentityStore();
        using var testCertificate = TestHttpsCertificate.Create();
        store.SeedOwner("owner@example.test", "NotARealPassword1!");
        if (seedViewer) store.SeedNonOwner("viewer@example.test", "NotARealPassword1!");

        WebApplication? app = null;
        try
        {
            app = KemraApi.CreateApp(
                ["--environment", "Development",
                 "--ConnectionStrings:Kemra=Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;",
                 "--DataProtection:KeyStoragePath=" + keyDir, "--DataProtection:ApplicationName=Kemra.Api.Tests.Auth",
                 "--Logging:EventLog:LogLevel:Default=None", "--Logging:LogLevel:Default=None"],
                services =>
                {
                    services.RemoveAll<IUserStore<ApplicationUser>>();
                    services.AddSingleton<IUserStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserRoleStore<ApplicationUser>>();
                    services.AddSingleton<IUserRoleStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserPasswordStore<ApplicationUser>>();
                    services.AddSingleton<IUserPasswordStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserSecurityStampStore<ApplicationUser>>();
                    services.AddSingleton<IUserSecurityStampStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserLockoutStore<ApplicationUser>>();
                    services.AddSingleton<IUserLockoutStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserEmailStore<ApplicationUser>>();
                    services.AddSingleton<IUserEmailStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserClaimStore<ApplicationUser>>();
                    services.AddSingleton<IUserClaimStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IUserLoginStore<ApplicationUser>>();
                    services.AddSingleton<IUserLoginStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IQueryableUserStore<ApplicationUser>>();
                    services.AddSingleton<IQueryableUserStore<ApplicationUser>>(store.Users);
                    services.RemoveAll<IRoleStore<ApplicationRole>>();
                    services.AddSingleton<IRoleStore<ApplicationRole>>(store.Roles);
                    services.RemoveAll<IRoleClaimStore<ApplicationRole>>();
                    services.AddSingleton<IRoleClaimStore<ApplicationRole>>(store.Roles);
                    // Audit writers persist through KemraDbContext; swap its SQL registration
                    // for an EF InMemory context so lifecycle endpoints never open SQL here.
                    services.RemoveAll<DbContextOptions<KemraDbContext>>();
                    services.RemoveAll<IDbContextOptionsConfiguration<KemraDbContext>>();
                    services.AddDbContext<KemraDbContext>(options =>
                        options.UseInMemoryDatabase("kemra-auth-tests-" + Guid.NewGuid().ToString("N"))
                            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
                },
                webHost => TestHttpsCertificate.ConfigureKestrel(webHost, testCertificate));

            app.MapPost("/__test/sign-in/{email}", async (string email, HttpContext http) =>
            {
                using var scope = app!.Services.CreateScope();
                var sp = scope.ServiceProvider;
                var um = sp.GetRequiredService<UserManager<ApplicationUser>>();
                var sm = sp.GetRequiredService<SignInManager<ApplicationUser>>();
                var user = await um.FindByEmailAsync(email);
                if (user is null) return Results.NotFound();
                // production SignInManager issues a real protected Identity.Application cookie
                var accessor = sp.GetRequiredService<IHttpContextAccessor>();
                accessor.HttpContext = http;
                await sm.SignInAsync(user, isPersistent: false);
                accessor.HttpContext = null;
                return Results.Ok();
            }).AllowAnonymous();

            await app.StartAsync();
            var addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient(new HttpClientHandler { UseCookies = true, ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            { BaseAddress = new Uri(addr) };
            await run(client, store);
        }
        finally
        {
            if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", prevConn);
            try { Directory.Delete(keyDir, true); } catch { }
        }
    }

    private static async Task<bool> SignInRealAsync(HttpClient client, string email, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/__test/sign-in/" + Uri.EscapeDataString(email));
        req.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
        var resp = await client.SendAsync(req);
        return resp.IsSuccessStatusCode;
    }
}
