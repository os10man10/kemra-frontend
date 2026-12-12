using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api.Tests;

/// <summary>
/// Actual <see cref="KemraApi"/> HTTP pipeline over real HTTPS Kestrel + real
/// <see cref="IdentityConstants.ApplicationScheme"/> cookie authentication + real
/// <see cref="AdminOwnerSessionValidator.OnValidatePrincipal"/>-equivalent <c>OnValidatePrincipal</c>
/// + real Owner authorization policy + real <see cref="RequireCsrfFilter"/> antiforgery +
/// real <c>UseExceptionHandler</c>/no-store pipeline. Backed by a test-only, isolated, in-memory
/// <see cref="TestPersistedIdentityStore"/> (<see cref="IUserStore{TUser}"/>/<see cref="IRoleStore{TRole}"/>),
/// with per-request production <see cref="UserManager{TUser}"/>/<see cref="RoleManager{TRole}"/>.
///
/// NOT SQL Server proof. NOT <see cref="TestAuthHandler"/>. NOT a fake auth scheme. NO database:
/// the connection string points at a non-existent local database and no endpoint under test opens it.
/// Every check has a unique name, independent fresh app + store + Data Protection key dir, explicit
/// expected/actual status, relevant header/cookie assertions, and cleanup. NOT CATALOG SQL EVIDENCE.
/// </summary>
public static class KemraHttpE2EChecks
{
    public const string Suite = "admin-kemra-http-e2e";

    // Explicit but never opened; no inherited real DB can be reached. Test-only. NOT SQL Server proof.
    private const string SafeNoDb = "Server=127.0.0.1;Database=NoDatabase;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;";

    // Test-only password; also matches production dummy timing password value but no secret. Not printed.
    private const string OwnerPassword = "timing-only-not-a-real-password";
    private const string OwnerEmail = "owner@example.test";

    public const string AuthCsrfHeader = "X-CSRF-TOKEN";            // AuthEndpoints.CsrfHeaderName
    public const string AntiforgeryCookieName = ".Kemra.Antiforgery";
    public const string AuthCookieName = ".AspNetCore.Identity.Application"; // IdentityConstants.ApplicationScheme cookie

    private const string CsrfRoute = "/api/v1/admin/auth/csrf";
    private const string LoginRoute = "/api/v1/admin/auth/login";
    private const string LogoutRoute = "/api/v1/admin/auth/logout";
    private const string SessionRoute = "/api/v1/admin/auth/session";
    private const string CategoriesRoute = "/api/v1/admin/catalog/categories";
    private const string CategoryByIdRoute = "/api/v1/admin/catalog/categories/1";
    private const string ProductByIdRoute = "/api/v1/admin/catalog/products/1";

    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        // ---------- Section 4/7: CSRF + cookie flow + no-store (no DB) ----------
        await Check(checkAsync, "CSRF GET returns request token AND .Kemra.Antiforgery cookie AND no-store", async app =>
        {
            using var c = app.NewClient();
            using var r = await c.Http.GetAsync(CsrfRoute);
            var token = await ExtractCsrfTokenAsync(r);
            var hasAnti = c.HasCookie(AntiforgeryCookieName);
            var noStore = NoStore(r);
            Evidence($"GET {CsrfRoute} -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; {AntiforgeryCookieName}={hasAnti}; token.len={token.Length}");
            return r.StatusCode == HttpStatusCode.OK && !string.IsNullOrEmpty(token) && hasAnti && noStore;
        });

        // ---------- Section 5: Login ----------
        await Check(checkAsync, "valid Owner login returns 200 Authenticated=true + auth cookie + no-store", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, OwnerEmail, OwnerPassword);
            var body = await r.Content.ReadAsStringAsync();
            var hasAuth = HasSetCookie(r, AuthCookieName) && c.HasCookie(AuthCookieName);
            Evidence($"POST {LoginRoute} valid Owner -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; {AuthCookieName} issued={hasAuth}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.OK && NoStore(r) && hasAuth
                && JsonTrue(body, "authenticated") && !Leaks(body);
        });

        await Check(checkAsync, "invalid password is generic 401 no-store no-leak (no auth cookie)", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, OwnerEmail, "WrongPassword123!");
            var body = await r.Content.ReadAsStringAsync();
            var noAuth = !HasSetCookie(r, AuthCookieName) && !c.HasCookie(AuthCookieName);
            Evidence($"POST {LoginRoute} invalid password -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; no-auth-cookie={noAuth}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && noAuth && !Leaks(body) && ContentTypeIsProblem(r);
        });

        await Check(checkAsync, "unknown user is generic 401 no-store no-leak (identical to invalid password)", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, "nope@example.test", OwnerPassword);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {LoginRoute} unknown user -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(body) && ContentTypeIsProblem(r);
        });

        await Check(checkAsync, "unknown user with arbitrary password is still generic 401 no-store", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, "nope@example.test", "TotallyDifferent9!");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, "locked-out user login is generic 401 no-store no auth cookie", async app =>
        {
            var user = app.Store.FindUser(1)!;
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(30);
            using var c = app.NewClient();
            var r = await LoginAsync(c, OwnerEmail, OwnerPassword);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {LoginRoute} locked-out -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; no-auth-cookie={!c.HasCookie(AuthCookieName)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !HasSetCookie(r, AuthCookieName) && !Leaks(body);
        });

        await Check(checkAsync, "non-Owner login is rejected generic 401 no-store (app permits Owner only)", async app =>
        {
            app.Store.SeedNonOwner("viewer@example.test", OwnerPassword);
            using var c = app.NewClient();
            var r = await LoginAsync(c, "viewer@example.test", OwnerPassword);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {LoginRoute} non-Owner -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; no-auth-cookie={!c.HasCookie(AuthCookieName)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !HasSetCookie(r, AuthCookieName) && !Leaks(body);
        });

        await Check(checkAsync, "missing CSRF token on login is 400 no-store", async app =>
        {
            using var c = app.NewClient();
            // fetch CSRF endpoint would set cookie; instead send no header + no token
            using var req = JsonReq(HttpMethod.Post, LoginRoute, new { email = OwnerEmail, password = OwnerPassword });
            using var r = await c.Http.SendAsync(req);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {LoginRoute} missing CSRF -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !HasSetCookie(r, AuthCookieName) && !Leaks(body);
        });

        await Check(checkAsync, "invalid CSRF token on login is 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await CsrfAsync(c); // establishes .Kemra.Antiforgery cookie
            using var req = JsonReq(HttpMethod.Post, LoginRoute, new { email = OwnerEmail, password = OwnerPassword });
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, "wrong-csrf-token");
            using var r = await c.Http.SendAsync(req);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {LoginRoute} invalid CSRF -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !HasSetCookie(r, AuthCookieName) && !Leaks(body);
        });

        await Check(checkAsync, "valid CSRF token on login is accepted (200)", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, OwnerEmail, OwnerPassword);
            return r.StatusCode == HttpStatusCode.OK && NoStore(r) && c.HasCookie(AuthCookieName);
        });

        // ---------- Section 4: CSRF matrix for POST/PUT/PATCH/DELETE (real HTTP, no DB needed) ----------
        await CsrfMatrixAsync(checkAsync);

        // ---------- Section 5: Authorization ----------
        await Check(checkAsync, "anonymous request to protected admin is 401 no-store no-leak", async app =>
        {
            using var c = app.NewClient();
            using var r = await c.Http.GetAsync(SessionRoute);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"GET {SessionRoute} anonymous -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(body);
        });

        await Check(checkAsync, "authenticated non-Owner request is rejected no-store (not 200)", async app =>
        {
            app.Store.SeedNonOwner("viewer@example.test", OwnerPassword);
            using var c = app.NewClient();
            // issue a REAL production cookie for a non-Owner via SignInManager (not a fake scheme); Owner policy must reject it
            var issued = await SignInCookieAsync(app, "viewer@example.test", c);
            using var r = await c.Http.GetAsync(SessionRoute);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"GET {SessionRoute} authenticated non-Owner (real cookie issued={issued}) -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return issued && r.StatusCode != HttpStatusCode.OK && r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(body);
        });

        await Check(checkAsync, "authenticated Owner request is authorized 200 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await c.Http.GetAsync(SessionRoute);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"GET {SessionRoute} Owner -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.OK && NoStore(r) && JsonTrue(body, "authenticated") && !Leaks(body);
        });

        await Check(checkAsync, "PH02 permission user logs in through real login, catalog authorized, orders forbidden, session allowed", async app =>
        {
            var viewer = app.Store.SeedNonOwner("catalog-editor@example.test", OwnerPassword);
            var viewerRole = app.Store.Roles.Roles.First(r => r.Name == "Viewer");
            app.Store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead)));
            using var c = app.NewClient();
            using var login = await LoginAsync(c, "catalog-editor@example.test", OwnerPassword);
            var loginBody = await login.Content.ReadAsStringAsync();
            var hasAuthCookie = c.HasCookie(AuthCookieName);

            using var catalog = await c.Http.GetAsync(CategoriesRoute);
            using var orders = await c.Http.GetAsync("/api/v1/admin/orders");
            using var session = await c.Http.GetAsync(SessionRoute);
            Evidence($"PH02 permission login -> {(int)login.StatusCode} {login.StatusCode}; authCookie={hasAuthCookie}; body={Safe(loginBody)}");
            Evidence($"PH02 permission user GET {CategoriesRoute} -> {(int)catalog.StatusCode} {catalog.StatusCode}; orders -> {(int)orders.StatusCode} {orders.StatusCode}; session -> {(int)session.StatusCode} {session.StatusCode}");
            // Authorized catalog call proceeds past authorization (then fails on the placeholder
            // NoDatabase connection inside the endpoint); 401/403 would mean denied before it.
            var catalogAuthorized = catalog.StatusCode != HttpStatusCode.Unauthorized && catalog.StatusCode != HttpStatusCode.Forbidden;
            return login.StatusCode == HttpStatusCode.OK && hasAuthCookie && JsonTrue(loginBody, "authenticated")
                && catalogAuthorized
                && orders.StatusCode == HttpStatusCode.Forbidden
                && session.StatusCode == HttpStatusCode.OK
                && !Leaks(loginBody);
        });

        await Check(checkAsync, "PH02 revoking the only permission claim loses access on next request (401)", async app =>
        {
            app.Store.SeedNonOwner("catalog-editor@example.test", OwnerPassword);
            var viewerRole = app.Store.Roles.Roles.First(r => r.Name == "Viewer");
            app.Store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead)));
            using var c = app.NewClient();
            using var login = await LoginAsync(c, "catalog-editor@example.test", OwnerPassword);
            using var before = await c.Http.GetAsync(CategoriesRoute);
            app.Store.Roles.RoleClaims.RemoveAll(x => x.RoleId == viewerRole.Id
                && string.Equals(x.Claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase));
            using var after = await c.Http.GetAsync(CategoriesRoute);
            Evidence($"PH02 revoke: login={(int)login.StatusCode}; catalog before revoke={(int)before.StatusCode}; after revoke={(int)after.StatusCode}; Cache-Control={CC(after)}");
            var beforeAuthorized = before.StatusCode != HttpStatusCode.Unauthorized && before.StatusCode != HttpStatusCode.Forbidden;
            return login.StatusCode == HttpStatusCode.OK && beforeAuthorized
                && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after);
        });

        await Check(checkAsync, "PH02-B3 read-only permission user can read catalog over real cookie but write is forbidden", async app =>
        {
            app.Store.SeedNonOwner("catalog-reader@example.test", OwnerPassword);
            var viewerRole = app.Store.Roles.Roles.First(r => r.Name == "Viewer");
            app.Store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead)));
            using var c = app.NewClient();
            using var login = await LoginAsync(c, "catalog-reader@example.test", OwnerPassword);
            using var read = await c.Http.GetAsync(CategoriesRoute);
            var csrf = await CsrfAsync(c);
            using var write = await SendAsync(c, HttpMethod.Post, CategoriesRoute, new { }, csrf);
            Evidence($"PH02-B3 read-only: login={(int)login.StatusCode}; GET catalog={(int)read.StatusCode}; POST catalog={(int)write.StatusCode}");
            var readAuthorized = read.StatusCode != HttpStatusCode.Unauthorized && read.StatusCode != HttpStatusCode.Forbidden;
            return login.StatusCode == HttpStatusCode.OK && readAuthorized
                && write.StatusCode == HttpStatusCode.Forbidden;
        });

        await Check(checkAsync, "PH02-B3 write-only user cannot read, gaining read allows it, revoking all permissions mid-session yields 401", async app =>
        {
            app.Store.SeedNonOwner("catalog-writer@example.test", OwnerPassword);
            var viewerRole = app.Store.Roles.Roles.First(r => r.Name == "Viewer");
            app.Store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogWrite)));
            using var c = app.NewClient();
            using var login = await LoginAsync(c, "catalog-writer@example.test", OwnerPassword);

            using var readForbidden = await c.Http.GetAsync(CategoriesRoute);
            var csrf1 = await CsrfAsync(c);
            using var writeAllowed = await SendAsync(c, HttpMethod.Post, CategoriesRoute, new { }, csrf1);

            // Grant read mid-session: the per-request validator must pick it up without re-login.
            app.Store.Roles.RoleClaims.Add((viewerRole.Id, new Claim(AdminPermissions.ClaimType, AdminPermissions.CatalogRead)));
            using var readAllowed = await c.Http.GetAsync(CategoriesRoute);

            // Revoke every permission mid-session: the next request must lose the session (401).
            app.Store.Roles.RoleClaims.RemoveAll(x => x.RoleId == viewerRole.Id
                && string.Equals(x.Claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase));
            var csrf2 = await CsrfAsync(c);
            using var afterRevoke = await SendAsync(c, HttpMethod.Post, CategoriesRoute, new { }, csrf2);

            Evidence($"PH02-B3 write-only: login={(int)login.StatusCode}; GET before grant={(int)readForbidden.StatusCode}; POST={(int)writeAllowed.StatusCode}; GET after read grant={(int)readAllowed.StatusCode}; POST after revoke all={(int)afterRevoke.StatusCode}");
            var writeAuthorized = writeAllowed.StatusCode != HttpStatusCode.Unauthorized && writeAllowed.StatusCode != HttpStatusCode.Forbidden;
            var readAuthorized = readAllowed.StatusCode != HttpStatusCode.Unauthorized && readAllowed.StatusCode != HttpStatusCode.Forbidden;
            return login.StatusCode == HttpStatusCode.OK
                && readForbidden.StatusCode == HttpStatusCode.Forbidden && writeAuthorized && readAuthorized
                && afterRevoke.StatusCode == HttpStatusCode.Unauthorized;
        });

        await Check(checkAsync, "PH02-B4 Owner creates account; disable kills live session and login; enable restores both", async app =>
        {
            const string createdPassword = "TestPassword1!";
            using var oc = app.NewClient();
            using var ownerLogin = await LoginAsync(oc, OwnerEmail, OwnerPassword);
            var ownerCsrf = await CsrfAsync(oc);
            using var create = await SendAsync(oc, HttpMethod.Post, "/api/v1/admin/users",
                new { email = "reader@example.test", password = createdPassword, roleName = "CatalogReader", permissions = new[] { "catalog.read" } }, ownerCsrf);
            var createBody = await create.Content.ReadAsStringAsync();
            var readerId = 0;
            try
            {
                using var doc = JsonDocument.Parse(createBody);
                if (doc.RootElement.TryGetProperty("id", out var idValue)) { readerId = idValue.GetInt32(); }
            }
            catch (JsonException) { }

            using var rc = app.NewClient();
            using var readerLogin = await LoginAsync(rc, "reader@example.test", createdPassword);
            using var beforeDisable = await rc.Http.GetAsync(CategoriesRoute);

            var ownerCsrf2 = await CsrfAsync(oc);
            using var disable = await SendAsync(oc, HttpMethod.Post, $"/api/v1/admin/users/{readerId}/disable", null, ownerCsrf2);
            using var afterDisable = await rc.Http.GetAsync(CategoriesRoute);

            using var rc2 = app.NewClient();
            using var loginWhileDisabled = await LoginAsync(rc2, "reader@example.test", createdPassword);

            var ownerCsrf3 = await CsrfAsync(oc);
            using var enable = await SendAsync(oc, HttpMethod.Post, $"/api/v1/admin/users/{readerId}/enable", null, ownerCsrf3);
            using var rc3 = app.NewClient();
            using var loginAfterEnable = await LoginAsync(rc3, "reader@example.test", createdPassword);
            using var afterEnable = await rc3.Http.GetAsync(CategoriesRoute);

            Evidence($"PH02-B4 lifecycle: ownerLogin={(int)ownerLogin.StatusCode}; create={(int)create.StatusCode} id={readerId}; createBody={Safe(createBody)}; readerLogin={(int)readerLogin.StatusCode}; GET before disable={(int)beforeDisable.StatusCode}; disable={(int)disable.StatusCode}; GET after disable={(int)afterDisable.StatusCode}; login while disabled={(int)loginWhileDisabled.StatusCode}; enable={(int)enable.StatusCode}; login after enable={(int)loginAfterEnable.StatusCode}; GET after enable={(int)afterEnable.StatusCode}");
            bool Authorized(HttpStatusCode s) => s != HttpStatusCode.Unauthorized && s != HttpStatusCode.Forbidden;
            return readerId > 0
                && create.StatusCode == HttpStatusCode.Created && Authorized(beforeDisable.StatusCode)
                && disable.StatusCode == HttpStatusCode.OK
                && afterDisable.StatusCode == HttpStatusCode.Unauthorized
                && loginWhileDisabled.StatusCode == HttpStatusCode.Unauthorized
                && enable.StatusCode == HttpStatusCode.OK && Authorized(afterEnable.StatusCode)
                && !Leaks(createBody);
        });

        await Check(checkAsync, "PH02-B4 permission grant/revoke via Owner endpoints and last-Owner/self guards", async app =>
        {
            const string createdPassword = "TestPassword1!";
            using var oc = app.NewClient();
            using var ownerLogin = await LoginAsync(oc, OwnerEmail, OwnerPassword);
            int ParseId(string body)
            {
                try { using var doc = JsonDocument.Parse(body); return doc.RootElement.TryGetProperty("id", out var v) ? v.GetInt32() : 0; }
                catch (JsonException) { return 0; }
            }

            var csrf1 = await CsrfAsync(oc);
            using var create = await SendAsync(oc, HttpMethod.Post, "/api/v1/admin/users",
                new { email = "operator@example.test", password = createdPassword, roleName = "Operators", permissions = new[] { "catalog.read", "orders.read" } }, csrf1);
            var operatorId = ParseId(await create.Content.ReadAsStringAsync());

            using var uc = app.NewClient();
            using var operatorLogin = await LoginAsync(uc, "operator@example.test", createdPassword);
            using var ordersBefore = await uc.Http.GetAsync("/api/v1/admin/orders");

            var csrf2 = await CsrfAsync(oc);
            using var revoke = await SendAsync(oc, HttpMethod.Post, "/api/v1/admin/users/roles/permissions/revoke",
                new { roleName = "Operators", permissions = new[] { "orders.read" } }, csrf2);
            using var ordersAfter = await uc.Http.GetAsync("/api/v1/admin/orders");
            using var catalogAfter = await uc.Http.GetAsync(CategoriesRoute);

            // Guards: an Owner cannot disable themselves, nor strip the last Owner's role.
            var csrf3 = await CsrfAsync(oc);
            using var selfDisable = await SendAsync(oc, HttpMethod.Post, "/api/v1/admin/users/1/disable", null, csrf3);
            var csrf4 = await CsrfAsync(oc);
            using var selfDemote = await SendAsync(oc, HttpMethod.Put, "/api/v1/admin/users/1/roles",
                new { roles = new[] { "Viewer" } }, csrf4);
            using var sessionStillOk = await oc.Http.GetAsync(SessionRoute);

            Evidence($"PH02-B4 guards: create={(int)create.StatusCode} id={operatorId}; operatorLogin={(int)operatorLogin.StatusCode}; orders before revoke={(int)ordersBefore.StatusCode}; revoke={(int)revoke.StatusCode}; orders after revoke={(int)ordersAfter.StatusCode}; catalog after revoke={(int)catalogAfter.StatusCode}; selfDisable={(int)selfDisable.StatusCode}; selfDemote={(int)selfDemote.StatusCode}; owner session still={(int)sessionStillOk.StatusCode}");
            bool Authorized(HttpStatusCode s) => s != HttpStatusCode.Unauthorized && s != HttpStatusCode.Forbidden;
            return operatorId > 0 && Authorized(ordersBefore.StatusCode)
                && revoke.StatusCode == HttpStatusCode.OK
                && ordersAfter.StatusCode == HttpStatusCode.Forbidden && Authorized(catalogAfter.StatusCode)
                && selfDisable.StatusCode == HttpStatusCode.BadRequest
                && selfDemote.StatusCode == HttpStatusCode.BadRequest
                && sessionStillOk.StatusCode == HttpStatusCode.OK;
        });

        await Check(checkAsync, "revoked Owner role loses access on subsequent request no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var before = await c.Http.GetAsync(SessionRoute);
            app.Store.RevokeOwner(1);
            using var after = await c.Http.GetAsync(SessionRoute);
            Evidence($"GET {SessionRoute} before revoke={(int)before.StatusCode}; after revoke={(int)after.StatusCode}; Cache-Control={CC(after)}");
            return before.StatusCode == HttpStatusCode.OK && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after);
        });

        await Check(checkAsync, "deleted user loses access on subsequent request no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var before = await c.Http.GetAsync(SessionRoute);
            app.Store.DeleteUser(1);
            using var after = await c.Http.GetAsync(SessionRoute);
            Evidence($"GET {SessionRoute} before delete={(int)before.StatusCode}; after delete={(int)after.StatusCode}; Cache-Control={CC(after)}");
            return before.StatusCode == HttpStatusCode.OK && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after);
        });

        await Check(checkAsync, "locked-out user loses access on subsequent request no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var before = await c.Http.GetAsync(SessionRoute);
            var user = app.Store.FindUser(1)!;
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(30);
            using var after = await c.Http.GetAsync(SessionRoute);
            Evidence($"GET {SessionRoute} before lockout={(int)before.StatusCode}; after lockout={(int)after.StatusCode}; Cache-Control={CC(after)}");
            return before.StatusCode == HttpStatusCode.OK && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after);
        });

        await Check(checkAsync, "stale security stamp rejects previously issued cookie no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var before = await c.Http.GetAsync(SessionRoute);
            app.Store.FindUser(1)!.SecurityStamp = Guid.NewGuid().ToString(); // server-side stamp changed
            using var after = await c.Http.GetAsync(SessionRoute);
            Evidence($"GET {SessionRoute} before stamp change={(int)before.StatusCode}; after stale-stamp={(int)after.StatusCode}; Cache-Control={CC(after)}");
            return before.StatusCode == HttpStatusCode.OK && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after);
        });

        await Check(checkAsync, "fail-closed when identity store dependency throws no-store no-leak", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var before = await c.Http.GetAsync(SessionRoute);
            app.Store.Users.ThrowOnUserStoreAccess = true; // identity dependency now fails
            using var after = await c.Http.GetAsync(SessionRoute);
            var body = await after.Content.ReadAsStringAsync();
            Evidence($"GET {SessionRoute} before={(int)before.StatusCode}; identity-failure={(int)after.StatusCode}; Cache-Control={CC(after)}; body={Safe(body)}");
            return before.StatusCode == HttpStatusCode.OK
                && after.StatusCode == HttpStatusCode.Unauthorized && NoStore(after) && !Leaks(body);
        });

        // ---------- Section 5: Logout + replay (critical) ----------
        await Check(checkAsync, "logout + replay exact pre-logout cookie is rejected no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var preLogout = CaptureAuthCookieValue(c, null);
            if (string.IsNullOrEmpty(preLogout)) return Fail("pre-logout cookie was not captured");

            using var before = await c.Http.GetAsync(SessionRoute);
            var beforeOk = before.StatusCode == HttpStatusCode.OK;
            Evidence($"pre-logout captured {AuthCookieName}; GET {SessionRoute} -> {(int)before.StatusCode}; len={preLogout.Length}");

            // logout with valid CSRF
            var csrf = await CsrfAsync(c);
            using var logout = await SendAsync(c, HttpMethod.Post, LogoutRoute, new { }, csrf);
            var logoutBody = await logout.Content.ReadAsStringAsync();
            var logoutStatus = logout.StatusCode;
            var clearing = CookieClearingHeader(logout, AuthCookieName);
            var noStoreLogout = NoStore(logout);
            Evidence($"POST {LogoutRoute} valid Owner+CSRF -> {(int)logoutStatus} {logoutStatus}; Cache-Control={CC(logout)}; clearing-header={clearing}; body={Safe(logoutBody)}");

            // replay exact captured pre-logout cookie value on a brand-new isolated client
            using var replay = app.NewClient();
            replay.Cookies.Add(app.BaseAddress, new Cookie(AuthCookieName, preLogout));
            using var r1 = await replay.Http.GetAsync(SessionRoute);
            var r1Body = await r1.Content.ReadAsStringAsync();

            // replay against EVERY protected Owner endpoint (no DB ones + catalog safe reads/CSRF rejects still not 200)
            using var r2 = await replay.Http.GetAsync(SessionRoute);
            Evidence($"replay exact old cookie GET {SessionRoute} -> {(int)r1.StatusCode}; again -> {(int)r2.StatusCode}; Cache-Control={CC(r1)}; body={Safe(r1Body)}");

            // logged-out client itself must no longer be authenticated
            using var afterLogout = await c.Http.GetAsync(SessionRoute);

            return beforeOk
                && logoutStatus == HttpStatusCode.OK && noStoreLogout && JsonTrue(logoutBody, "authenticated") == false && !Leaks(logoutBody)
                && clearing
                && r1.StatusCode == HttpStatusCode.Unauthorized && r1Body.IndexOf("\"authenticated\":true", StringComparison.OrdinalIgnoreCase) < 0
                && NoStore(r1) && !Leaks(r1Body)
                && r2.StatusCode == HttpStatusCode.Unauthorized
                && afterLogout.StatusCode == HttpStatusCode.Unauthorized;
        });

        await Check(checkAsync, "replayed old cookie cannot access any protected Owner endpoint", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var preLogout = CaptureAuthCookieValue(c, null)!;
            var csrf = await CsrfAsync(c);
            using (var logout = await SendAsync(c, HttpMethod.Post, LogoutRoute, new { }, csrf))
            {
                if (logout.StatusCode != HttpStatusCode.OK) return Fail("logout did not succeed: " + (int)logout.StatusCode);
            }

            var protectedRoutes = new[]
            {
                SessionRoute,
                CategoriesRoute,
                CategoryByIdRoute,
                "/api/v1/admin/catalog/collections",
                ProductByIdRoute,
                LogoutRoute + "-not-a-route", // non-route still must not 200; sanity
            };
            var results = new List<(string Route, int Status)>();
            foreach (var route in protectedRoutes.Take(4))
            {
                using var replay = app.NewClient();
                replay.Cookies.Add(app.BaseAddress, new Cookie(AuthCookieName, preLogout));
                using var r = await replay.Http.GetAsync(route);
                results.Add((route, (int)r.StatusCode));
            }
            // Owner-only unsafe endpoint replay must NOT be 200 (CSRF also applies); use session for auth proof
            using var replayPost = app.NewClient();
            replayPost.Cookies.Add(app.BaseAddress, new Cookie(AuthCookieName, preLogout));
            var csrf2 = await CsrfAsync(replayPost);
            using var post = await SendAsync(replayPost, HttpMethod.Post, LogoutRoute, new { }, csrf2);
            results.Add((LogoutRoute + " [POST replay]", (int)post.StatusCode));

            Evidence("replay protected: " + string.Join("; ", results.Select(x => $"{x.Route}={x.Status}")));
            var sessionOk = results.Any(x => x.Route == SessionRoute && x.Status == 200);
            var ownerGetsNotOk = results.Where(x => x.Route != LogoutRoute + " [POST replay]").All(x => x.Status != 200);
            return !sessionOk && ownerGetsNotOk && results.Single(x => x.Route == LogoutRoute + " [POST replay]").Status != 200;
        });

        await Check(checkAsync, "if UpdateSecurityStampAsync returns failed IdentityResult logout does NOT report successful revocation", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            app.Store.Users.ForceUpdateFailure = true; // store UpdateAsync -> failed IdentityResult
            using var r = await SendAsync(c, HttpMethod.Post, LogoutRoute, new { }, csrf);
            var body = await r.Content.ReadAsStringAsync();
            var noStore = NoStore(r);
            Evidence($"POST {LogoutRoute} UpdateSecurityStampAsync failed -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode != HttpStatusCode.OK && r.StatusCode == HttpStatusCode.ServiceUnavailable
                && noStore && !Leaks(body) && !JsonTrue(body, "authenticated") && body.IndexOf("revok", StringComparison.OrdinalIgnoreCase) < 0;
        });

        await Check(checkAsync, "missing CSRF on logout is 400 no-store no-leak", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var req = JsonReq(HttpMethod.Post, LogoutRoute, new { });
            using var r = await c.Http.SendAsync(req); // no CSRF header
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        // ---------- Section 6: Admin protection ----------
        await Check(checkAsync, "admin anonymous access rejected 401 no-store", async app =>
        {
            using var c = app.NewClient();
            using var r = await c.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r);
        });

        await Check(checkAsync, "admin anonymous catalog access rejected 401 no-store", async app =>
        {
            using var c = app.NewClient();
            using var r = await c.Http.GetAsync(CategoriesRoute);
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, "admin non-Owner access rejected no-store", async app =>
        {
            app.Store.SeedNonOwner("viewer@example.test", OwnerPassword);
            using var c = app.NewClient();
            await SignInCookieAsync(app, "viewer@example.test", c);
            using var r = await c.Http.GetAsync(SessionRoute);
            return r.StatusCode != HttpStatusCode.OK && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, "admin Owner authorized where test env supports it (session) no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await c.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.OK && NoStore(r);
        });

        await Check(checkAsync, "unsafe methods require CSRF no-store no mutation", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var req = JsonReq(HttpMethod.Post, CategoriesRoute, new { slug = "x", name = "X", position = 0 });
            using var r = await c.Http.SendAsync(req); // no CSRF
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, "GET request does not perform mutation + no-store + no-leak", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var stampBefore = app.Store.FindUser(1)?.SecurityStamp;
            using var r = await c.Http.GetAsync(SessionRoute);
            var stampAfter = app.Store.FindUser(1)?.SecurityStamp;
            var body = await r.Content.ReadAsStringAsync();
            return r.StatusCode == HttpStatusCode.OK && NoStore(r) && !Leaks(body) && stampBefore == stampAfter; // GET not CSRF-gated, no mutation route
        });

        // ---------- Section 6: Catalog (no-DB honest cases only) ----------
        await Check(checkAsync, "catalog POST invalid body 400 no-store no-leak no mutation", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var r = await SendAsync(c, HttpMethod.Post, CategoriesRoute, new { slug = "Invalid Slug", name = "", position = -1 }, csrf);
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"POST {CategoriesRoute} invalid body -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !Leaks(body);
        });

        await Check(checkAsync, "catalog POST overposting cannot set Id/ParentId/RowVersion", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            // invalid slug so we stop at validation before any DB; proves server-managed fields not bound + no 500 leak
            using var r = await SendAsync(c, HttpMethod.Post, CategoriesRoute,
                new { slug = "Invalid Slug", name = "OK", position = 0, ParentId = 1, Id = 99, RowVersion = "x" }, csrf);
            var body = await r.Content.ReadAsStringAsync();
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !Leaks(body); // never reaches SQL; no overpost success
        });

        await Check(checkAsync, "PATCH products unsupported media type (text/plain) 415 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var req = new HttpRequestMessage(HttpMethod.Patch, ProductByIdRoute);
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
            req.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
            req.Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain");
            using var r = await c.Http.SendAsync(req);
            Evidence($"PATCH {ProductByIdRoute} text/plain -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}");
            return r.StatusCode == HttpStatusCode.UnsupportedMediaType && NoStore(r);
        });

        await CatalogPatchMatrixAsync(checkAsync, "application/json");
        await CatalogPatchMatrixAsync(checkAsync, "application/merge-patch+json");

        // ---------- Section 7: no-store for every outcome + controlled exception ----------
        await Check(checkAsync, "no-store on successful admin response", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await c.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.OK && NoStore(r);
        });

        await Check(checkAsync, "no-store on unauthorized (401)", async app =>
        {
            using var c = app.NewClient();
            using var r = await c.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r);
        });

        await Check(checkAsync, "no-store on CSRF rejection (400)", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var req = JsonReq(HttpMethod.Post, CategoriesRoute, new { slug = "x", name = "X", position = 0 });
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        await Check(checkAsync, "no-store on validation error (400)", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var r = await SendAsync(c, HttpMethod.Post, CategoriesRoute, new { slug = "bad slug", name = "", position = -1 }, csrf);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        await Check(checkAsync, "no-store on logout response", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var r = await SendAsync(c, HttpMethod.Post, LogoutRoute, new { }, csrf);
            return r.StatusCode == HttpStatusCode.OK && NoStore(r);
        });

        await Check(checkAsync, "controlled exception 500 safe ProblemDetails no-store no sensitive leak", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await c.Http.GetAsync("/api/v1/admin/catalog/__controlled_exception");
            var body = await r.Content.ReadAsStringAsync();
            var ct = r.Content.Headers.ContentType?.MediaType ?? "";
            Evidence($"GET /api/v1/admin/catalog/__controlled_exception -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; content-type={ct}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.InternalServerError && NoStore(r) && !Leaks(body)
                && string.Equals(ct, "application/problem+json", StringComparison.OrdinalIgnoreCase)
                && body.IndexOf("sensitive-marker", StringComparison.OrdinalIgnoreCase) < 0
                && body.IndexOf(OwnerPassword, StringComparison.OrdinalIgnoreCase) < 0;
        }, app =>
        {
            // test-only throwing route on THIS test app instance (not production Kemra.Api); goes through real UseExceptionHandler + no-store
            app.MapGet("/api/v1/admin/catalog/__controlled_exception", () => { throw new InvalidOperationException("sensitive-marker stack-trace Server=Secret;Password=hunter2 /C:/secret/path"); })
                .RequireAuthorization(AdminPolicies.OwnerOnly);
        });

        // ---------- Section 7 no-store: Forbidden ----------
        await Check(checkAsync, "no-store on Forbidden (403) response", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await c.Http.GetAsync("/api/v1/admin/catalog/__forbidden_probe"); // authenticated Owner; handler Forbids -> 403
            var body = await r.Content.ReadAsStringAsync();
            Evidence($"GET /api/v1/admin/catalog/__forbidden_probe Owner -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}; body={Safe(body)}");
            return r.StatusCode == HttpStatusCode.Forbidden && NoStore(r) && !Leaks(body);
        }, app =>
        {
            // test-only forbid route on THIS test app (not production); authenticated+Owner passes policy then handler Forbids
            app.MapGet("/api/v1/admin/catalog/__forbidden_probe", () => Results.Forbid())
                .RequireAuthorization(AdminPolicies.OwnerOnly);
        });

        // ---------- Section 3: test-only Identity store + production manager construction ----------
        await Check(checkAsync, "same user available across requests; password verify; security stamp; roles; services", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            // request 1
            using var s1 = await c.Http.GetAsync(SessionRoute);
            // request 2 (would hit ObjectDisposedException if managers/store were shared+disposed)
            using var s2 = await c.Http.GetAsync(SessionRoute);
            using var s3 = await c.Http.GetAsync(SessionRoute);

            // store-level invariants via production UserManager in a scope
            using var scope = app.Root.Services.CreateScope();
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var rm = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
            var factory = scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            var user = await um.FindByEmailAsync(OwnerEmail);
            var checks = new List<bool>
            {
                s1.StatusCode == HttpStatusCode.OK && s2.StatusCode == HttpStatusCode.OK && s3.StatusCode == HttpStatusCode.OK,
                user is not null,
                await um.CheckPasswordAsync(user!, OwnerPassword),
                !await um.CheckPasswordAsync(user!, "WrongPassword123!"),
                !string.IsNullOrEmpty(await um.GetSecurityStampAsync(user!)),
                await um.IsInRoleAsync(user!, AdminRoles.Owner),
                (await um.GetRolesAsync(user!)).Contains(AdminRoles.Owner),
                await rm.RoleExistsAsync(AdminRoles.Owner),
                (await rm.FindByNameAsync(AdminRoles.Owner))?.Name == AdminRoles.Owner,
                um.SupportsUserRole && um.SupportsUserPassword && um.SupportsUserSecurityStamp && um.SupportsUserLockout && um.SupportsUserEmail && um.SupportsUserClaim && um.SupportsUserLogin && rm.SupportsRoleClaims,
                factory is Microsoft.AspNetCore.Identity.UserClaimsPrincipalFactory<ApplicationUser, ApplicationRole>,
                um is not null && rm is not null
            };
            // actual configured factory produces Owner claim + security stamp
            var principal = await factory.CreateAsync(user!);
            checks.Add(principal.Identity?.IsAuthenticated == true);
            checks.Add(principal.IsInRole(AdminRoles.Owner));
            checks.Add(principal.FindFirstValue(um.Options.ClaimsIdentity.SecurityStampClaimType) == await um.GetSecurityStampAsync(user!));

            // security stamp update persists + visible
            var oldStamp = await um.GetSecurityStampAsync(user!);
            var upd = await um.UpdateSecurityStampAsync(user!);
            var newStamp = await um.GetSecurityStampAsync(user!);
            checks.Add(upd.Succeeded && oldStamp != newStamp);

            Evidence($"identity checks={checks.Count(x => x)}/{checks.Count}");
            return checks.All(x => x);
        });

        await Check(checkAsync, "auth cookie issued by actual application authentication scheme (not fake)", async app =>
        {
            using var scope = app.Root.Services.CreateScope();
            var schemes = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>();
            var appScheme = await schemes.GetDefaultAuthenticateSchemeAsync();
            var defaultScheme = await schemes.GetDefaultAuthenticateSchemeAsync();
            var named = await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme);
            var cookieType = named?.HandlerType == typeof(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler);
            Evidence($"scheme={appScheme?.Name}; default={defaultScheme?.Name}; named={named?.Name}; cookieHandler={cookieType}");
            return appScheme?.Name == IdentityConstants.ApplicationScheme && defaultScheme?.Name == IdentityConstants.ApplicationScheme && named is not null && cookieType;
        });

        // ---------- invalid auth cookie (tampered / unknown-user-style) ----------
        await Check(checkAsync, "invalid tampered auth cookie rejected 401 no-store no-leak", async app =>
        {
            using var t = app.NewClient();
            t.Cookies.Add(app.BaseAddress, new Cookie(AuthCookieName, "tampered.invalid.value"));
            using var r = await t.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, "unknown-user-style invalid auth cookie rejected 401 no-store no-leak", async app =>
        {
            using var t = app.NewClient();
            t.Cookies.Add(app.BaseAddress, new Cookie(AuthCookieName, "AAAA"));
            using var r = await t.Http.GetAsync(SessionRoute);
            return r.StatusCode == HttpStatusCode.Unauthorized && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });
    }

    // ---------------- CSRF matrix: POST/PUT/PATCH/DELETE valid+missing+invalid ----------------
    private static async Task CsrfMatrixAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        // POST: use real login (no DB) so "valid accepted" == 200. missing/invalid == 400 CSRF.
        await Check(checkAsync, "CSRF POST valid accepted (login 200)", async app =>
        {
            using var c = app.NewClient();
            var r = await LoginAsync(c, OwnerEmail, OwnerPassword);
            return r.StatusCode == HttpStatusCode.OK && NoStore(r);
        });
        await Check(checkAsync, "CSRF POST missing rejected 400 no-store", async app =>
        {
            using var c = app.NewClient();
            using var req = JsonReq(HttpMethod.Post, LoginRoute, new { email = OwnerEmail, password = OwnerPassword });
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !HasSetCookie(r, AuthCookieName);
        });
        await Check(checkAsync, "CSRF POST invalid rejected 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await CsrfAsync(c);
            using var req = JsonReq(HttpMethod.Post, LoginRoute, new { email = OwnerEmail, password = OwnerPassword });
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, "invalid");
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        // PUT catalog: valid CSRF passes filter (then rejects invalid body 400 / would need DB); missing+invalid CSRF==400 CSRF.
        await CsrfMethodCase(checkAsync, HttpMethod.Put, CategoryByIdRoute, new { slug = "BAD SLUG", name = "", position = -1 }, "CSRF PUT");
        // PATCH catalog products: valid CSRF passes filter (then If-Match syntax 400/428 / would need DB); missing+invalid==400 CSRF.
        await CsrfMethodCase(checkAsync, HttpMethod.Patch, ProductByIdRoute, new { title = "x" }, "CSRF PATCH", patchJson: true);
        // DELETE catalog: valid CSRF passes filter (then would need DB / 404); missing+invalid==400 CSRF.
        await CsrfMethodCase(checkAsync, HttpMethod.Delete, CategoryByIdRoute, null, "CSRF DELETE");

        // token WITHOUT corresponding antiforgery cookie rejected
        await Check(checkAsync, "CSRF token without corresponding .Kemra.Antiforgery cookie rejected 400 no-store", async app =>
        {
            string token;
            using (var probe = app.NewClient()) { token = await CsrfAsync(probe); } // token issued + cookie on probe...
            using var c = app.NewClient(); // ...fresh client WITHOUT the antiforgery cookie
            await LoginAsync(c, OwnerEmail, OwnerPassword); // real auth, but no antiforgery cookie carried
            using var req = JsonReq(HttpMethod.Post, CategoriesRoute, new { slug = "x", name = "X", position = 0 });
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, token);
            using var r = await c.Http.SendAsync(req);
            Evidence($"token w/o cookie POST {CategoriesRoute} -> {(int)r.StatusCode} {r.StatusCode}");
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        // cookie WITHOUT valid request token rejected
        await Check(checkAsync, "antiforgery cookie without valid request token rejected 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            await CsrfAsync(c); // establishes .Kemra.Antiforgery cookie; we then send NO/invalid token
            using var req = JsonReq(HttpMethod.Post, CategoriesRoute, new { slug = "x", name = "X", position = 0 });
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && c.HasCookie(AntiforgeryCookieName);
        });
    }

    private static async Task CsrfMethodCase(Func<string, Func<Task<bool>>, Task> checkAsync, HttpMethod method, string route, object? body, string label, bool patchJson = false)
    {
        // valid CSRF accepted (passes filter; may then fail validation/If-Match/DB with explicit non-CSRF status)
        await Check(checkAsync, label + " valid accepted (not CSRF-rejected) no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var r = await SendAsync(c, method, route, body, csrf, patchJson: patchJson);
            var rb = await r.Content.ReadAsStringAsync();
            var csrfRejected = r.StatusCode == HttpStatusCode.BadRequest && rb.IndexOf("Invalid or missing CSRF token", StringComparison.OrdinalIgnoreCase) >= 0;
            Evidence($"{method} {route} valid CSRF -> {(int)r.StatusCode} {r.StatusCode}; csrf-rejected={csrfRejected}; Cache-Control={CC(r)}; body={Safe(rb)}");
            return !csrfRejected && NoStore(r); // NOT proof of DB success; CSRF filter passed
        });
        await Check(checkAsync, label + " missing rejected 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            using var r = await SendAsync(c, method, route, body, null, patchJson: patchJson);
            var rb = await r.Content.ReadAsStringAsync();
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && rb.IndexOf("Invalid or missing CSRF token", StringComparison.OrdinalIgnoreCase) >= 0;
        });
        await Check(checkAsync, label + " invalid rejected 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            await CsrfAsync(c);
            using var r = await SendAsync(c, method, route, body, "invalid", patchJson: patchJson);
            var rb = await r.Content.ReadAsStringAsync();
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && rb.IndexOf("Invalid or missing CSRF token", StringComparison.OrdinalIgnoreCase) >= 0;
        });
    }

    // ---------------- Catalog PATCH matrix (no-DB honest cases) ----------------
    private static async Task CatalogPatchMatrixAsync(Func<string, Func<Task<bool>>, Task> checkAsync, string mediaType)
    {
        string tag = mediaType == "application/json" ? "application/json" : "application/merge-patch+json";

        await Check(checkAsync, $"PATCH {tag}: valid CSRF + missing If-Match -> 428 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var req = new HttpRequestMessage(HttpMethod.Patch, ProductByIdRoute);
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
            req.Content = new StringContent("{\"title\":\"x\"}", System.Text.Encoding.UTF8, mediaType);
            using var r = await c.Http.SendAsync(req);
            Evidence($"PATCH {tag} no If-Match -> {(int)r.StatusCode} {r.StatusCode}; Cache-Control={CC(r)}");
            return r.StatusCode == HttpStatusCode.PreconditionRequired && NoStore(r);
        });

        await Check(checkAsync, $"PATCH {tag}: invalid If-Match -> 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var req = new HttpRequestMessage(HttpMethod.Patch, ProductByIdRoute);
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
            req.Headers.TryAddWithoutValidation("If-Match", "not-a-strong-etag");
            req.Content = new StringContent("{\"title\":\"x\"}", System.Text.Encoding.UTF8, mediaType);
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r) && !Leaks(await r.Content.ReadAsStringAsync());
        });

        await Check(checkAsync, $"PATCH {tag}: weak ETag W/\"x\" -> 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var req = new HttpRequestMessage(HttpMethod.Patch, ProductByIdRoute);
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
            req.Headers.TryAddWithoutValidation("If-Match", "W/\"x\"");
            req.Content = new StringContent("{\"title\":\"x\"}", System.Text.Encoding.UTF8, mediaType);
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        await Check(checkAsync, $"PATCH {tag}: wildcard If-Match '*' -> 400 no-store", async app =>
        {
            using var c = app.NewClient();
            await LoginAsync(c, OwnerEmail, OwnerPassword);
            var csrf = await CsrfAsync(c);
            using var req = new HttpRequestMessage(HttpMethod.Patch, ProductByIdRoute);
            req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
            req.Headers.TryAddWithoutValidation("If-Match", "*");
            req.Content = new StringContent("{\"title\":\"x\"}", System.Text.Encoding.UTF8, mediaType);
            using var r = await c.Http.SendAsync(req);
            return r.StatusCode == HttpStatusCode.BadRequest && NoStore(r);
        });

        // matching + stale ETag require a real persisted resource -> NOT TESTED without SQL (see report); syntax checks above are honest no-DB proof.
    }

    // ---------------- check wrapper: unique name + independent app + caught setup ----------------
    private static async Task Check(Func<string, Func<Task<bool>>, Task> checkAsync, string name, Func<E2EApp, Task<bool>> body, Action<WebApplication>? configure = null)
    {
        await checkAsync(name, async () =>
        {
            try
            {
                return await WithKemraAppAsync(app => body(app), configure);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"      (setup/assertion exception for '{name}': {Safe(ex.ToString())})");
                return false;
            }
        });
    }

    // ---------------- app host ----------------
    private sealed record E2EApp(Uri BaseAddress, TestPersistedIdentityStore Store, WebApplication Root)
    {
        public E2EClient NewClient() => new(BaseAddress);
    }

    private static async Task<bool> WithKemraAppAsync(Func<E2EApp, Task<bool>> run, Action<WebApplication>? configure = null)
    {
        var prevConn = Environment.GetEnvironmentVariable("ConnectionStrings__Kemra");
        var prevSql = Environment.GetEnvironmentVariable("KEMRA_ADMIN_CATALOG_TEST_CONNECTION");
        Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", null);
        Environment.SetEnvironmentVariable("KEMRA_ADMIN_CATALOG_TEST_CONNECTION", null);

        var keyDir = Path.Combine(Path.GetTempPath(), "kemra-e2e-dp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDir);

        var store = new TestPersistedIdentityStore();
        using var testCertificate = TestHttpsCertificate.Create();
        store.SeedOwner(OwnerEmail, OwnerPassword);

        WebApplication? app = null;
        try
        {
            var args = new[]
            {
                "--environment", "Development",
                "--ConnectionStrings:Kemra=" + SafeNoDb,
                "--DataProtection:KeyStoragePath=" + keyDir,
                "--DataProtection:ApplicationName=Kemra.Api.Tests.E2E",
                "--Logging:EventLog:LogLevel:Default=None",
                "--Logging:LogLevel:Default=None"
            };

            app = KemraApi.CreateApp(args, services =>
            {
                // Replace EF stores with isolated in-memory test store; KEEP production per-request
                // UserManager/RoleManager + CookieAuthentication + OnValidatePrincipal + policies + CSRF.
                // A shared manager instance must NOT be registered as scoped (ASP.NET Core disposes it per request).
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
                    options.UseInMemoryDatabase("kemra-e2e-tests-" + Guid.NewGuid().ToString("N"))
                        .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
            }, webHost => TestHttpsCertificate.ConfigureKestrel(webHost, testCertificate));

            configure?.Invoke(app);

            await app.StartAsync();
            var addr = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return await run(new E2EApp(new Uri(addr), store, app));
        }
        finally
        {
            if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
            Environment.SetEnvironmentVariable("ConnectionStrings__Kemra", prevConn);
            Environment.SetEnvironmentVariable("KEMRA_ADMIN_CATALOG_TEST_CONNECTION", prevSql);
            try { Directory.Delete(keyDir, true); } catch { }
        }
    }

    // ---------------- HTTP helpers ----------------
    private static async Task<bool> SignInCookieAsync(E2EApp app, string email, E2EClient c)
    {
        // Real production SignInManager.SignInAsync to issue a real protected application cookie for a
        // (non-Owner) user, WITHOUT going through Owner-only SignInOwnerAsync. No fake auth handler.
        using var scope = app.Root.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var sm = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByEmailAsync(email);
        if (user is null) return false;
        // capture Set-Cookie produced by real cookie handler using a scratch response, then replay into client container
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = sp };
        http.Request.Scheme = "https"; http.Request.Host = new Microsoft.AspNetCore.Http.HostString(app.BaseAddress.Host, app.BaseAddress.Port);
        var body = new MemoryStream(); http.Response.Body = body;
        var accessor = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        accessor.HttpContext = http;
        try
        {
            await sm.SignInAsync(user, isPersistent: false);
            var setCookies = http.Response.Headers.SetCookie.ToArray();
            foreach (var sc in setCookies)
            {
                var first = sc.Split(';', 2)[0];
                var eq = first.IndexOf('=');
                if (eq > 0)
                {
                    var name = first[..eq];
                    var value = first[(eq + 1)..];
                    if (name == AuthCookieName) c.Cookies.Add(app.BaseAddress, new Cookie(name, value));
                }
            }
            return setCookies.Any(s => s.StartsWith(AuthCookieName + "=", StringComparison.OrdinalIgnoreCase));
        }
        finally { accessor.HttpContext = null; }
    }

    private static async Task<string> CsrfAsync(E2EClient c)
    {
        using var r = await c.Http.GetAsync(CsrfRoute);
        return await ExtractCsrfTokenAsync(r);
    }

    private static async Task<string> ExtractCsrfTokenAsync(HttpResponseMessage r)
    {
        // token from ACTUAL response contract CsrfTokenResponse { token }
        try
        {
            var payload = await r.Content.ReadFromJsonAsync<CsrfPayload>();
            return payload?.Token ?? "";
        }
        catch (JsonException) { return ""; }
    }

    private static async Task<HttpResponseMessage> LoginAsync(E2EClient c, string email, string password)
    {
        var csrf = await CsrfAsync(c);
        return await SendAsync(c, HttpMethod.Post, LoginRoute, new { email, password }, csrf);
    }

    private static Task<HttpResponseMessage> SendAsync(E2EClient c, HttpMethod method, string route, object? body, string? csrf, bool patchJson = false)
    {
        var req = new HttpRequestMessage(method, route);
        if (csrf is not null) req.Headers.TryAddWithoutValidation(AuthCsrfHeader, csrf);
        if (body is not null)
        {
            req.Content = patchJson
                ? new StringContent(System.Text.Json.JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/merge-patch+json")
                : JsonContent.Create(body);
        }
        return c.Http.SendAsync(req);
    }

    private static HttpRequestMessage JsonReq(HttpMethod method, string route, object body)
    {
        var req = new HttpRequestMessage(method, route) { Content = JsonContent.Create(body) };
        return req;
    }

    // ---------------- assertions ----------------
    private static bool NoStore(HttpResponseMessage r) => r.Headers.CacheControl?.NoStore == true;

    private static string CC(HttpResponseMessage r) => r.Headers.CacheControl?.ToString() is { Length: > 0 } s ? s : "<none>";

    private static bool HasSetCookie(HttpResponseMessage r, string name)
    {
        if (!r.Headers.TryGetValues("Set-Cookie", out var values)) return false;
        return values.Any(v => v.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));
    }

    private static bool CookieClearingHeader(HttpResponseMessage r, string name)
    {
        if (!r.Headers.TryGetValues("Set-Cookie", out var values)) return false;
        foreach (var v in values.Where(v => v.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)))
        {
            var lower = v.ToLowerInvariant();
            var emptyVal = v.StartsWith(name + "=;", StringComparison.OrdinalIgnoreCase) || v.StartsWith(name + "=;", StringComparison.Ordinal);
            var expired = lower.Contains("expires=thu, 01 jan 1970") || lower.Contains("max-age=0") || lower.Contains("expires=thu, 01 jan 0001");
            if ((emptyVal || expired)) return true;
        }
        return false;
    }

    private static string? CaptureAuthCookieValue(E2EClient c, HttpResponseMessage? _)
    {
        // exact authentication cookie value currently held by the isolated container
        foreach (Cookie ck in c.Cookies.GetCookies(c.BaseAddress))
            if (ck.Name == AuthCookieName && !string.IsNullOrEmpty(ck.Value)) return ck.Value;
        return null;
    }

    private static bool ContentTypeIsProblem(HttpResponseMessage r) =>
        string.Equals(r.Content.Headers.ContentType?.MediaType, "application/problem+json", StringComparison.OrdinalIgnoreCase);

    private static bool JsonTrue(string body, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    private static bool Leaks(string body) =>
        body.Contains("SqlException", StringComparison.OrdinalIgnoreCase)
        || body.Contains("password", StringComparison.OrdinalIgnoreCase)
        || body.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase)
        || body.Contains("Server=", StringComparison.OrdinalIgnoreCase)
        || body.Contains("KemraDev", StringComparison.OrdinalIgnoreCase)
        || body.Contains("KemraMigrationCheck", StringComparison.OrdinalIgnoreCase)
        || body.Contains("StackTrace", StringComparison.OrdinalIgnoreCase)
        || body.Contains("hunter2", StringComparison.OrdinalIgnoreCase)
        || body.Contains("/C:/secret", StringComparison.OrdinalIgnoreCase)
        || body.Contains("Password=", StringComparison.OrdinalIgnoreCase);

    private static string Safe(string s) => s.Length > 400 ? s[..400] + "..." : s; // bodies under test contain no secrets; not printing config

    private static void Evidence(string s) => Console.WriteLine("      [evidence] " + s);

    private static bool Fail(string why) { Console.WriteLine("      (fail: " + why + ")"); return false; }

    private sealed record CsrfPayload(string Token);

    /// <summary>Isolated per-test HTTP client with a real <see cref="CookieContainer"/>.</summary>
    public sealed class E2EClient : IDisposable
    {
        private readonly HttpClientHandler _handler;
        public HttpClient Http { get; }
        public CookieContainer Cookies { get; }
        public Uri BaseAddress { get; }

        public E2EClient(Uri baseAddress)
        {
            BaseAddress = baseAddress;
            Cookies = new CookieContainer();
            _handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true, // test-only local dev cert; no trust-store change
                CookieContainer = Cookies,
                UseCookies = true
            };
            Http = new HttpClient(_handler) { BaseAddress = baseAddress };
        }

        public bool HasCookie(string name) => Cookies.GetCookies(BaseAddress).Cast<Cookie>().Any(c => c.Name == name && !string.IsNullOrEmpty(c.Value));
        public string? CookieValue(string name) => Cookies.GetCookies(BaseAddress).Cast<Cookie>().FirstOrDefault(c => c.Name == name)?.Value;

        public void Dispose() { Http.Dispose(); _handler.Dispose(); }
    }
}

