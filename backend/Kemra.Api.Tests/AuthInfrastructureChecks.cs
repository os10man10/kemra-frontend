using System.Net;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Harness-only checks for the 1b auth infrastructure. They inspect service registration,
/// cookie options and a test-scheme probe endpoint; no Identity store is queried and no
/// database connection is opened.
/// </summary>
public static class AuthInfrastructureChecks
{
    public const string ProbeRoute = "/__smoke/admin-probe";

    // Only these exact route/method pairs may live under /api/v1/admin/auth/ without being
    // treated as a forgotten protected endpoint. A new auth route must be added here on purpose.
    private static readonly (string Route, string Method)[] AllowedAuthEndpoints =
    [
        (AuthEndpoints.CsrfRoute, "GET"),
        (AuthEndpoints.LoginRoute, "POST"),
        (AuthEndpoints.LogoutRoute, "POST"),
        (AuthEndpoints.SessionRoute, "GET")
    ];

    private static readonly HashSet<string> UnsafeMethods =
        new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, Task> withAppAsync)
    {
        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("Identity stores and managers are registered without any account or role data", () =>
            {
                using var scope = app.Services.CreateScope();
                var services = scope.ServiceProvider;
                return Task.FromResult(
                    services.GetService<IUserStore<ApplicationUser>>() is not null
                    && services.GetService<IRoleStore<ApplicationRole>>() is not null
                    && services.GetService<UserManager<ApplicationUser>>() is not null
                    && services.GetService<RoleManager<ApplicationRole>>() is not null
                    && services.GetService<SignInManager<ApplicationUser>>() is not null);
            });

            await checkAsync("Security stamp validator is registered with a five-minute validation interval", () =>
            {
                using var scope = app.Services.CreateScope();
                var services = scope.ServiceProvider;
                var validator = services.GetService<ISecurityStampValidator>();
                var stampOptions = services.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value;
                return Task.FromResult(
                    validator is SecurityStampValidator<ApplicationUser>
                    && stampOptions.ValidationInterval == TimeSpan.FromMinutes(5));
            });

            await checkAsync("Cookie OnValidatePrincipal hooks framework security stamps + Kemra per-request Owner checks", () =>
            {
                var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                    .Get(IdentityConstants.ApplicationScheme);
                if (options.Events.OnValidatePrincipal is null) return Task.FromResult(false);

                var apiRoot = Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory,
                    "..", "..", "..", "..",
                    "Kemra.Api"));
                var apiSource = File.ReadAllText(Path.Combine(apiRoot, "KemraApi.cs"));
                var validatorSource = File.ReadAllText(Path.Combine(apiRoot, "AdminOwnerSessionValidator.cs"));
                return Task.FromResult(
                    apiSource.Contains("await SecurityStampValidator.ValidatePrincipalAsync(context);", StringComparison.Ordinal)
                    && apiSource.Contains("await AdminOwnerSessionValidator.ValidateAsync(context);", StringComparison.Ordinal)
                    && validatorSource.Contains("IsInRoleAsync(session.User, AdminRoles.Owner)", StringComparison.Ordinal)
                    && validatorSource.Contains("GetSecurityStampAsync(user)", StringComparison.Ordinal)
                    && options.Events.OnRedirectToLogin is not null
                    && options.Events.OnRedirectToAccessDenied is not null);
            });

            await checkAsync("Default authenticate, challenge and sign-in schemes use IdentityConstants.ApplicationScheme", async () =>
            {
                var schemes = app.Services.GetRequiredService<IAuthenticationSchemeProvider>();
                var schemeName = IdentityConstants.ApplicationScheme;
                var authenticate = await schemes.GetDefaultAuthenticateSchemeAsync();
                var challenge = await schemes.GetDefaultChallengeSchemeAsync();
                var signIn = await schemes.GetDefaultSignInSchemeAsync();
                var registered = await schemes.GetSchemeAsync(schemeName);

                return authenticate?.Name == schemeName
                    && challenge?.Name == schemeName
                    && signIn?.Name == schemeName
                    && registered is not null;
            });

            await checkAsync("SignInManager signs in with the Identity application scheme", () =>
            {
                using var scope = app.Services.CreateScope();
                var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
                return Task.FromResult(signInManager.AuthenticationScheme == IdentityConstants.ApplicationScheme);
            });

            await checkAsync("Development cookie is HttpOnly, SameSite=Lax, SecurePolicy=SameAsRequest and has an 8-hour sliding lifetime", () =>
            {
                var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                    .Get(IdentityConstants.ApplicationScheme);
                return Task.FromResult(
                    options.Cookie.HttpOnly
                    && options.Cookie.SameSite == SameSiteMode.Lax
                    && options.Cookie.SecurePolicy == CookieSecurePolicy.SameAsRequest
                    && options.ExpireTimeSpan == KemraApi.AdminSessionLifetime
                    && options.ExpireTimeSpan > TimeSpan.Zero
                    && options.SlidingExpiration
                    && options.Events.OnRedirectToLogin is not null
                    && options.Events.OnRedirectToAccessDenied is not null);
            });

            await checkAsync("Cookie login challenge returns 401 Problem Details without a redirect", () =>
                InvokeCookieEventAsync(app, "/Account/Login", StatusCodes.Status401Unauthorized));

            await checkAsync("Cookie access-denied event returns 403 Problem Details without a redirect", () =>
                InvokeCookieEventAsync(app, "/Account/AccessDenied", StatusCodes.Status403Forbidden));

            await checkAsync("AdminOwnerOnly policy requires exactly the Owner role", async () =>
            {
                var provider = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
                var policy = await provider.GetPolicyAsync(AdminPolicies.OwnerOnly);
                var rolesRequirement = policy?.Requirements.OfType<RolesAuthorizationRequirement>().SingleOrDefault();
                return policy is not null
                    && rolesRequirement is not null
                    && rolesRequirement.AllowedRoles.SequenceEqual([AdminRoles.Owner]);
            });

            await checkAsync("Health and catalog endpoints have no authorization metadata", () =>
            {
                var publicPaths = GetRouteEndpoints(app).Where(endpoint =>
                    endpoint.RoutePattern.RawText == HealthEndpoints.Route
                    || (endpoint.RoutePattern.RawText?.StartsWith("/api/v1/catalog", StringComparison.Ordinal) ?? false))
                    .ToArray();

                return Task.FromResult(
                    publicPaths.Length >= 4
                    && publicPaths.All(endpoint => endpoint.Metadata.GetMetadata<IAuthorizeData>() is null));
            });

            await checkAsync("Owner-protected admin routes are limited to implemented features", () =>
            {
                var routes = GetRouteEndpoints(app)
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

            await checkAsync("Every non-auth admin endpoint requires a module permission policy and auth is limited to four named routes", () =>
                Task.FromResult(IsAdminPolicyGuardValid(GetRouteEndpoints(app))));

            await checkAsync("Every unsafe admin endpoint carries the shared CSRF marker", () =>
                Task.FromResult(HasCsrfMarkerOnUnsafeAdminEndpoints(GetRouteEndpoints(app))));

            await checkAsync("Antiforgery uses X-CSRF-TOKEN, an HttpOnly cookie and SameAsRequest in Development", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
                return Task.FromResult(
                    options.HeaderName == AuthEndpoints.CsrfHeaderName
                    && options.Cookie.Name == ".Kemra.Antiforgery"
                    && options.Cookie.HttpOnly
                    && options.Cookie.SameSite == SameSiteMode.Lax
                    && options.Cookie.SecurePolicy == CookieSecurePolicy.SameAsRequest);
            });

            await checkAsync("Identity lockout is enabled for new users with five attempts and five minutes", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;
                return Task.FromResult(
                    options.Lockout.AllowedForNewUsers
                    && options.Lockout.MaxFailedAccessAttempts == 5
                    && options.Lockout.DefaultLockoutTimeSpan == TimeSpan.FromMinutes(5));
            });

            await checkAsync("Identity requires admin passwords of at least 12 characters", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;
                return Task.FromResult(
                    options.Password.RequiredLength == KemraApi.AdminPasswordMinimumLength
                    && options.Password.RequiredLength >= 12);
            });

            await checkAsync("Login is rate limited; logout and session require an authenticated admin (bare authorization)", () =>
            {
                var endpoints = GetRouteEndpoints(app);
                var login = endpoints.SingleOrDefault(endpoint =>
                    endpoint.RoutePattern.RawText == AuthEndpoints.LoginRoute);
                var logout = endpoints.SingleOrDefault(endpoint =>
                    endpoint.RoutePattern.RawText == AuthEndpoints.LogoutRoute);
                var session = endpoints.SingleOrDefault(endpoint =>
                    endpoint.RoutePattern.RawText == AuthEndpoints.SessionRoute);

                return Task.FromResult(
                    login?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
                        == AuthEndpoints.LoginRateLimitPolicy
                    && logout?.Metadata.GetMetadata<IAuthorizeData>() is not null
                    && string.IsNullOrEmpty(logout?.Metadata.GetMetadata<IAuthorizeData>()?.Policy)
                    && session?.Metadata.GetMetadata<IAuthorizeData>() is not null
                    && string.IsNullOrEmpty(session?.Metadata.GetMetadata<IAuthorizeData>()?.Policy));
            });

            await checkAsync("Anonymous probe is rejected with 401 and no redirect", async () =>
            {
                var response = await client.GetAsync(ProbeRoute);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Unauthorized
                    && response.Headers.Location is null;
            });

            await checkAsync("Test identity without Owner is rejected with 403 and no redirect", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ProbeRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, "Viewer");
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.Forbidden
                    && response.Headers.Location is null;
            });

            await checkAsync("Test identity with Owner is accepted", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, ProbeRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                var response = await client.SendAsync(request);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.OK;
            });

            await checkAsync("Health remains publicly available after adding authorization", async () =>
            {
                var response = await client.GetAsync(HealthEndpoints.Route);
                Console.WriteLine($"      status = {(int)response.StatusCode} {response.StatusCode}");
                return response.StatusCode == HttpStatusCode.OK;
            });
        }, ConfigureTestApp);

        await withAppAsync("Production", async (app, _) =>
        {
            await checkAsync("Production cookie keeps SecurePolicy=Always with the sliding lifetime", () =>
            {
                var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                    .Get(IdentityConstants.ApplicationScheme);
                return Task.FromResult(
                    options.Cookie.HttpOnly
                    && options.Cookie.SecurePolicy == CookieSecurePolicy.Always
                    && options.ExpireTimeSpan == KemraApi.AdminSessionLifetime
                    && options.SlidingExpiration);
            });

            await checkAsync("Production antiforgery cookie keeps SecurePolicy=Always", () =>
            {
                var options = app.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
                return Task.FromResult(
                    options.Cookie.Name == ".Kemra.Antiforgery"
                    && options.Cookie.HttpOnly
                    && options.Cookie.SecurePolicy == CookieSecurePolicy.Always);
            });
        }, null);

        // Negative proof: the guards must reject both an unlisted auth route and an unsafe
        // admin endpoint without the CSRF marker. This app is harness-only and never affects
        // the API pipeline.
        await withAppAsync("Development", async (app, _) =>
        {
            await checkAsync("Guard rejects an unlisted auth route and an unmarked admin POST", () =>
            {
                var endpoints = GetRouteEndpoints(app);
                return Task.FromResult(
                    !HasOnlyNamedAuthRoutes(endpoints)
                    && !HasCsrfMarkerOnUnsafeAdminEndpoints(endpoints));
            });
        }, ConfigureUnprotectedAdminApp);
    }

    /// <summary>Adds a harness-only test scheme and probe endpoint to the test app instance.</summary>
    public static void ConfigureTestApp(WebApplication app)
    {
        app.Services.GetRequiredService<IAuthenticationSchemeProvider>()
            .AddScheme(new AuthenticationScheme(
                TestAuthHandler.SchemeName,
                TestAuthHandler.SchemeName,
                typeof(TestAuthHandler)));

        var policy = new AuthorizationPolicyBuilder(TestAuthHandler.SchemeName)
            .RequireRole(AdminRoles.Owner)
            .Build();

        app.MapGet(ProbeRoute, () => Results.Ok(new { authenticated = true }))
            .RequireAuthorization(policy);
    }

    /// <summary>Harness-only: deliberately unprotected routes used to prove the guards fail.</summary>
    public static void ConfigureUnprotectedAdminApp(WebApplication app)
    {
        app.MapPost("/api/v1/admin/__smoke/unprotected", () => Results.Ok());
        app.MapGet("/api/v1/admin/auth/__smoke/unlisted", () => Results.Ok());
    }

    private static RouteEndpoint[] GetRouteEndpoints(WebApplication app) =>
        app.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

    private static bool IsAdminPolicyGuardValid(IEnumerable<RouteEndpoint> endpoints) =>
        HasOnlyNamedAuthRoutes(endpoints) && AreNonAuthAdminEndpointsProtected(endpoints);

    private static bool HasOnlyNamedAuthRoutes(IEnumerable<RouteEndpoint> endpoints) =>
        endpoints.Where(IsAuthAdminRoute).All(IsNamedAuthEndpoint);

    private static bool AreNonAuthAdminEndpointsProtected(IEnumerable<RouteEndpoint> endpoints)
    {
        var protectedSlices = endpoints
            .Where(endpoint => IsAdminRoute(endpoint) && !IsAuthAdminRoute(endpoint))
            .ToArray();

        return protectedSlices.Length > 0
            && protectedSlices.All(endpoint =>
            {
                var policy = endpoint.Metadata.GetMetadata<IAuthorizeData>()?.Policy ?? string.Empty;
                var route = endpoint.RoutePattern.RawText ?? string.Empty;
                // Admin-user management is deliberately Owner-only (PH02 Batch 4); every other
                // non-auth admin slice must use a module permission policy from the catalog.
                return AdminPermissions.All.Contains(policy)
                    || (policy == AdminPolicies.OwnerOnly
                        && route.StartsWith(AdminUsersEndpoints.UsersRoutePrefix, StringComparison.Ordinal));
            });
    }

    private static bool HasCsrfMarkerOnUnsafeAdminEndpoints(IEnumerable<RouteEndpoint> endpoints)
    {
        var unsafeAdminEndpoints = endpoints
            .Where(endpoint => IsAdminRoute(endpoint)
                && HttpMethods(endpoint).Any(method => UnsafeMethods.Contains(method)))
            .ToArray();

        return unsafeAdminEndpoints.Length > 0
            && unsafeAdminEndpoints.All(endpoint =>
                endpoint.Metadata.GetMetadata<RequireCsrfMetadata>() is not null);
    }

    private static bool IsNamedAuthEndpoint(RouteEndpoint endpoint)
    {
        var route = endpoint.RoutePattern.RawText ?? string.Empty;
        return AllowedAuthEndpoints.Any(allowed =>
            string.Equals(allowed.Route, route, StringComparison.Ordinal)
            && HttpMethods(endpoint).Any(method =>
                string.Equals(method, allowed.Method, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsAdminRoute(RouteEndpoint endpoint) =>
        (endpoint.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/admin/", StringComparison.Ordinal);

    private static bool IsAuthAdminRoute(RouteEndpoint endpoint) =>
        (endpoint.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/admin/auth/", StringComparison.Ordinal);

    private static string[] HttpMethods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.ToArray() ?? [];

    private static async Task<bool> InvokeCookieEventAsync(
        WebApplication app,
        string redirectUri,
        int expectedStatus)
    {
        var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            RequestServices = app.Services,
            Response = { Body = body }
        };
        var scheme = new AuthenticationScheme(
            IdentityConstants.ApplicationScheme,
            IdentityConstants.ApplicationScheme,
            typeof(CookieAuthenticationHandler));

        var redirectContext = new RedirectContext<CookieAuthenticationOptions>(
            context, scheme, options, new AuthenticationProperties(), redirectUri);

        if (expectedStatus == StatusCodes.Status401Unauthorized && options.Events.OnRedirectToLogin is not null)
        {
            await options.Events.OnRedirectToLogin(redirectContext);
        }
        else if (options.Events.OnRedirectToAccessDenied is not null)
        {
            await options.Events.OnRedirectToAccessDenied(redirectContext);
        }
        else
        {
            return false;
        }

        body.Position = 0;
        using var document = JsonDocument.Parse(body);
        var problem = document.RootElement;
        Console.WriteLine($"      status = {context.Response.StatusCode}, content-type = {context.Response.ContentType}");
        return context.Response.StatusCode == expectedStatus
            && !context.Response.Headers.ContainsKey("Location")
            && context.Response.ContentType?.Contains("problem+json", StringComparison.OrdinalIgnoreCase) == true
            && problem.ValueKind == JsonValueKind.Object
            && problem.TryGetProperty("status", out var status) && status.GetInt32() == expectedStatus
            && problem.TryGetProperty("title", out var title) && title.GetString() is { Length: > 0 };
    }
}
