using System.Net;
using Kemra.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// No-DB authorization matrix for the PH02 permission policies. Requests are sent against the
/// in-memory test app only; authorized calls may fail later on the placeholder NoDatabase
/// connection (500) — the assertions distinguish that from 401 (unauthenticated) and
/// 403 (authenticated but not authorized), which are decided before any endpoint code runs.
/// No query is executed against any real database.
/// </summary>
public static class AdminPermissionMatrixChecks
{
    private const string CatalogUrl = "/api/v1/admin/catalog/products";
    private const string OrdersUrl = "/api/v1/admin/orders";
    private const string DiscountsUrl = "/api/v1/admin/discounts";
    private const string BannersUrl = "/api/v1/admin/banners";
    private const string SettingsUrl = "/api/v1/admin/store-settings";
    private const string MediaUrl = "/api/v1/admin/media";
    private const string SessionUrl = "/api/v1/admin/auth/session";

    private static readonly string[] AllGroupUrls =
        [CatalogUrl, OrdersUrl, DiscountsUrl, BannersUrl, SettingsUrl, MediaUrl];

    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await withAppAsync("Development", async (app, client) =>
        {
            async Task<int> Status(string url, string? role, string? permission) =>
                await StatusAsync(HttpMethod.Get, url, role, permission);

            async Task<int> StatusAsync(HttpMethod method, string url, string? role, string? permission)
            {
                using var request = new HttpRequestMessage(method, url);
                if (role is not null) { request.Headers.Add(TestAuthHandler.RoleHeader, role); }
                if (permission is not null) { request.Headers.Add(TestAuthHandler.PermissionHeader, permission); }
                using var response = await client.SendAsync(request);
                return (int)response.StatusCode;
            }
            static bool Authorized(int status) => status != (int)HttpStatusCode.Unauthorized && status != (int)HttpStatusCode.Forbidden;
            static bool Forbidden(int status) => status == (int)HttpStatusCode.Forbidden;

            // One representative write endpoint per module (orders use PATCH/update).
            var writeSurfaces = new (string Url, HttpMethod Method)[]
            {
                (CatalogUrl, HttpMethod.Post),
                ("/api/v1/admin/orders/1", HttpMethod.Patch),
                (DiscountsUrl, HttpMethod.Post),
                (BannersUrl, HttpMethod.Post),
                (SettingsUrl, HttpMethod.Put),
                (MediaUrl, HttpMethod.Post),
            };

            await checkAsync("permission matrix: unauthenticated requests are rejected on every admin group", async () =>
            {
                foreach (var url in AllGroupUrls)
                {
                    if (await Status(url, null, null) != (int)HttpStatusCode.Unauthorized) { return false; }
                }
                foreach (var (url, method) in writeSurfaces)
                {
                    if (await StatusAsync(method, url, null, null) != (int)HttpStatusCode.Unauthorized) { return false; }
                }
                return true;
            });

            await checkAsync("permission matrix: authenticated role without any permission is forbidden on every admin group", async () =>
            {
                foreach (var url in AllGroupUrls)
                {
                    if (!Forbidden(await Status(url, "Viewer", null))) { return false; }
                }
                foreach (var (url, method) in writeSurfaces)
                {
                    if (!Forbidden(await StatusAsync(method, url, "Viewer", null))) { return false; }
                }
                return true;
            });

            await checkAsync("permission matrix: Owner bypasses every read and write permission policy", async () =>
            {
                foreach (var url in AllGroupUrls)
                {
                    if (!Authorized(await Status(url, AdminRoles.Owner, null))) { return false; }
                }
                foreach (var (url, method) in writeSurfaces)
                {
                    if (!Authorized(await StatusAsync(method, url, AdminRoles.Owner, null))) { return false; }
                }
                return true;
            });

            await checkAsync("permission matrix: catalog read-only user can read catalog but cannot write or enter other groups", async () =>
                Authorized(await Status(CatalogUrl, "Viewer", AdminPermissions.CatalogRead))
                && Forbidden(await StatusAsync(HttpMethod.Post, CatalogUrl, "Viewer", AdminPermissions.CatalogRead))
                && Forbidden(await StatusAsync(HttpMethod.Delete, "/api/v1/admin/catalog/products/1", "Viewer", AdminPermissions.CatalogRead))
                && Forbidden(await Status(OrdersUrl, "Viewer", AdminPermissions.CatalogRead))
                && Forbidden(await Status(BannersUrl, "Viewer", AdminPermissions.CatalogRead)));

            await checkAsync("permission matrix: catalog write-only user can write catalog but cannot read it", async () =>
                Authorized(await StatusAsync(HttpMethod.Post, CatalogUrl, "Viewer", AdminPermissions.CatalogWrite))
                && Forbidden(await Status(CatalogUrl, "Viewer", AdminPermissions.CatalogWrite)));

            await checkAsync("permission matrix: catalog read+write user can read and write catalog only", async () =>
            {
                var both = $"{AdminPermissions.CatalogRead},{AdminPermissions.CatalogWrite}";
                return Authorized(await Status(CatalogUrl, "Viewer", both))
                    && Authorized(await StatusAsync(HttpMethod.Post, CatalogUrl, "Viewer", both))
                    && Forbidden(await Status(OrdersUrl, "Viewer", both))
                    && Forbidden(await Status(SettingsUrl, "Viewer", both));
            });

            await checkAsync("permission matrix: orders read and update permissions are separate", async () =>
                Authorized(await Status(OrdersUrl, "Viewer", AdminPermissions.OrdersRead))
                && Forbidden(await StatusAsync(HttpMethod.Patch, "/api/v1/admin/orders/1", "Viewer", AdminPermissions.OrdersRead))
                && Authorized(await StatusAsync(HttpMethod.Patch, "/api/v1/admin/orders/1", "Viewer", AdminPermissions.OrdersUpdate))
                && Forbidden(await Status(OrdersUrl, "Viewer", AdminPermissions.OrdersUpdate))
                && Forbidden(await Status(CatalogUrl, "Viewer", AdminPermissions.OrdersRead))
                && Forbidden(await Status(DiscountsUrl, "Viewer", AdminPermissions.OrdersUpdate)));

            await checkAsync("permission matrix: discounts, banners, media and settings read/write permissions are separate and group-scoped", async () =>
            {
                var modules = new (string Url, string Read, string Write, HttpMethod WriteMethod)[]
                {
                    (DiscountsUrl, AdminPermissions.DiscountsRead, AdminPermissions.DiscountsWrite, HttpMethod.Post),
                    (BannersUrl, AdminPermissions.BannersRead, AdminPermissions.BannersWrite, HttpMethod.Post),
                    (MediaUrl, AdminPermissions.MediaRead, AdminPermissions.MediaWrite, HttpMethod.Post),
                    (SettingsUrl, AdminPermissions.StoreSettingsRead, AdminPermissions.StoreSettingsWrite, HttpMethod.Put),
                };
                foreach (var (url, read, write, writeMethod) in modules)
                {
                    // Read-only: read authorized, write forbidden. Write-only: inverse. Both: both authorized.
                    if (!Authorized(await Status(url, "Viewer", read))) { return false; }
                    if (!Forbidden(await StatusAsync(writeMethod, url, "Viewer", read))) { return false; }
                    if (!Authorized(await StatusAsync(writeMethod, url, "Viewer", write))) { return false; }
                    if (!Forbidden(await Status(url, "Viewer", write))) { return false; }
                    if (!Authorized(await Status(url, "Viewer", $"{read},{write}"))) { return false; }
                    if (!Authorized(await StatusAsync(writeMethod, url, "Viewer", $"{read},{write}"))) { return false; }
                }
                // Cross-group isolation: one module's read does not open another module.
                return Forbidden(await Status(MediaUrl, "Viewer", AdminPermissions.StoreSettingsRead))
                    && Forbidden(await Status(SettingsUrl, "Viewer", AdminPermissions.MediaRead));
            });

            await checkAsync("permission matrix: multiple permissions grant exactly those operations", async () =>
            {
                var granted = $"{AdminPermissions.OrdersRead},{AdminPermissions.BannersWrite}";
                return Authorized(await Status(OrdersUrl, "Viewer", granted))
                    && Authorized(await StatusAsync(HttpMethod.Post, BannersUrl, "Viewer", granted))
                    && Forbidden(await Status(BannersUrl, "Viewer", granted))
                    && Forbidden(await StatusAsync(HttpMethod.Patch, "/api/v1/admin/orders/1", "Viewer", granted))
                    && Forbidden(await Status(CatalogUrl, "Viewer", granted))
                    && Forbidden(await Status(SettingsUrl, "Viewer", granted));
            });

            await checkAsync("permission matrix: auth session endpoint accepts Owner and permissioned non-Owner admins", async () =>
                Authorized(await Status(SessionUrl, "Viewer", $"{AdminPermissions.CatalogRead},{AdminPermissions.CatalogWrite}"))
                && Authorized(await Status(SessionUrl, AdminRoles.Owner, null)));
        }, app =>
        {
            var authOptions = app.Services.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
            authOptions.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
            authOptions.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            authOptions.DefaultForbidScheme = TestAuthHandler.SchemeName;
            app.Services.GetRequiredService<IAuthenticationSchemeProvider>()
                .AddScheme(new AuthenticationScheme(
                    TestAuthHandler.SchemeName,
                    TestAuthHandler.SchemeName,
                    typeof(TestAuthHandler)));
        }, null);
    }
}
