using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

            await checkAsync("Development antiforgery cookie carries the Secure attribute", async () =>
            {
                // A fresh jar is needed: an existing antiforgery cookie is not re-issued.
                using var fresh = CreateCookieClient(client);
                var response = await fresh.GetAsync(AuthEndpoints.CsrfRoute);
                var setCookie = response.Headers.TryGetValues("Set-Cookie", out var values)
                    ? values.ToArray()
                    : [];

                return setCookie.Any(value =>
                    value.Contains(".Kemra.Antiforgery", StringComparison.Ordinal)
                    && value.Contains("secure", StringComparison.OrdinalIgnoreCase));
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

            await checkAsync("Login with a valid CSRF header fails generically without a database", async () =>
            {
                var response = await PostLoginAsync(cookies, csrfToken);
                var body = await response.Content.ReadAsStringAsync();

                return response.StatusCode == HttpStatusCode.ServiceUnavailable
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

            await checkAsync("Only CSRF, login, logout and session are mapped under the admin path", () =>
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
                    AdminCatalogEndpoints.ProductByIdRoute
                ];
                Array.Sort(expected, StringComparer.Ordinal);

                return Task.FromResult(
                    adminRoutes.SequenceEqual(expected)
                    && !routes.Any(route =>
                        route is "/login" or "/logout" or "/register"
                        || route.Contains("forgot-password", StringComparison.OrdinalIgnoreCase)
                        || route.Contains("reset-password", StringComparison.OrdinalIgnoreCase)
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

            await checkAsync("Owner session probe returns 200 with no personal data", async () =>
            {
                var response = await cookies.GetAsync(AuthEndpoints.SessionRoute);
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync());
                var properties = document.RootElement.EnumerateObject().ToArray();

                return response.StatusCode == HttpStatusCode.OK
                    && properties.Length == 1
                    && properties[0].Name == "authenticated"
                    && properties[0].Value.ValueKind == JsonValueKind.True;
            });

            await checkAsync("CSRF fetched after login differs from the anonymous token", () =>
                Task.FromResult(
                    anonymousToken.Length > 0
                    && ownerToken.Length > 0
                    && ownerToken != anonymousToken));

            await checkAsync("CSRF fetched after login works for the Owner-only logout", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, ownerToken);
                var response = await cookies.SendAsync(request);
                return response.StatusCode == HttpStatusCode.OK;
            });

            await checkAsync("Logout without CSRF is rejected for an authenticated Owner", async () =>
            {
                using var signedIn = CreateCookieClient(client);
                await signedIn.PostAsync(OwnerSignInRoute, null);
                var response = await signedIn.PostAsync(AuthEndpoints.LogoutRoute, null);
                return response.StatusCode == HttpStatusCode.BadRequest;
            });

            await checkAsync("Logout response does not return a CSRF token", async () =>
            {
                using var signedIn = CreateCookieClient(client);
                await signedIn.PostAsync(OwnerSignInRoute, null);
                var token = await GetCsrfTokenAsync(signedIn);
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, token);
                var response = await signedIn.SendAsync(request);
                return !await ContainsCsrfTokenAsync(response, token);
            });

            var afterLogoutToken = await GetCsrfTokenAsync(cookies);

            await checkAsync("CSRF fetched after logout differs from the Owner token", () =>
                Task.FromResult(
                    afterLogoutToken.Length > 0
                    && afterLogoutToken != ownerToken));

            await checkAsync("CSRF fetched after logout is accepted for a new anonymous login", async () =>
            {
                var response = await PostLoginAsync(cookies, afterLogoutToken);
                return response.StatusCode == HttpStatusCode.ServiceUnavailable
                    && !await ContainsCsrfTokenAsync(response, afterLogoutToken)
                    && !HasAuthCookie(response);
            });

            await checkAsync("Logout after sign-out requires authentication again", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, ownerToken);
                var response = await cookies.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Unauthorized;
            });
        }, ConfigureSignInHarness);

        await withAppAsync("Development", async (app, client) =>
        {
            using var cookies = CreateCookieClient(client);
            var signIn = await cookies.PostAsync(ViewerSignInRoute, null);
            var csrfToken = await GetCsrfTokenAsync(cookies);

            await checkAsync("Logout with CSRF is forbidden for a non-Owner", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                var response = await cookies.SendAsync(request);
                return signIn.StatusCode == HttpStatusCode.OK
                    && response.StatusCode == HttpStatusCode.Forbidden;
            });

            await checkAsync("Session probe is forbidden for a non-Owner", async () =>
            {
                var response = await cookies.GetAsync(AuthEndpoints.SessionRoute);
                return signIn.StatusCode == HttpStatusCode.OK
                    && response.StatusCode == HttpStatusCode.Forbidden;
            });
        }, ConfigureSignInHarness);

        await withAppAsync("Development", async (app, client) =>
        {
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
            // Test-only: the smoke app uses a local ASP.NET Core development certificate that
            // is deliberately not added to the machine trust store.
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
        app.MapPost(OwnerSignInRoute, context => SignInAsync(context, AdminRoles.Owner));
        app.MapPost(ViewerSignInRoute, context => SignInAsync(context, "Viewer"));
        app.MapPost(RoleFailsRoute,
            (Delegate)(Func<HttpContext, Task<IResult>>)(context =>
                RunRoleFailureAsync(context, throwOnRoleCheck: false)));
        app.MapPost(RoleThrowsRoute,
            (Delegate)(Func<HttpContext, Task<IResult>>)(context =>
                RunRoleFailureAsync(context, throwOnRoleCheck: true)));
    }

    private static async Task SignInAsync(HttpContext context, string role)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Name, "owner@example.test"),
            new Claim(ClaimTypes.Role, role)
        };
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
}
