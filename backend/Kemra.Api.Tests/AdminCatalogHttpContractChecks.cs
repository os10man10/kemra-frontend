using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kemra.Api.Tests;

/// <summary>Focused non-SQL HTTP contract checks for Admin Catalog cache policy and PATCH media types.</summary>
public static class AdminCatalogHttpContractChecks
{
    public static async Task RunAsync(
        Func<string, Func<Task<bool>>, Task> checkAsync,
        Func<string, Func<WebApplication, HttpClient, Task>, Action<WebApplication>?, string[]?, Task> withAppAsync)
    {
        await withAppAsync("Development", async (app, client) =>
        {
            await checkAsync("Admin Catalog applies Cache-Control no-store on anonymous 401 responses", async () =>
            {
                using var response = await client.GetAsync(AdminCatalogEndpoints.CategoriesRoute);
                return response.StatusCode == HttpStatusCode.Unauthorized && IsNoStore(response);
            });

            await checkAsync("Admin auth CSRF success is no-store", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                using var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.OK && IsNoStore(response);
            });

            await checkAsync("Admin auth login error is no-store", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LoginRoute);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Content = JsonContent.Create(new { email = "owner@example.test", password = "NotARealPassword1!" });
                using var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest && IsNoStore(response);
            });

            await checkAsync("Admin auth session error is no-store", async () =>
            {
                using var response = await client.GetAsync(AuthEndpoints.SessionRoute);
                return response.StatusCode == HttpStatusCode.Unauthorized && IsNoStore(response);
            });

            await checkAsync("Admin auth logout error is no-store", async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpoints.LogoutRoute);
                using var response = await client.SendAsync(request);
                return response.StatusCode == HttpStatusCode.Unauthorized && IsNoStore(response);
            });

            await checkAsync("PATCH declares application/json plus application/merge-patch+json", () =>
            {
                var endpoint = app.Services.GetRequiredService<EndpointDataSource>().Endpoints
                    .OfType<RouteEndpoint>()
                    .Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "PatchAdminCatalogProduct");
                var accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>();
                return Task.FromResult(
                    accepts is not null
                    && accepts.ContentTypes.Contains("application/json")
                    && accepts.ContentTypes.Contains("application/merge-patch+json"));
            });

            await checkAsync("PATCH accepts application/merge-patch+json (not 415), reaches validation, no-store", async () =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                using var request = new HttpRequestMessage(HttpMethod.Patch, AdminCatalogEndpoints.ProductsRoute + "/1");
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.TryAddWithoutValidation("If-Match", "not-a-strong-etag");
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/merge-patch+json");
                using var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest
                    && response.StatusCode != HttpStatusCode.UnsupportedMediaType
                    && IsNoStore(response);
            });

            await checkAsync("PATCH existing application/json remains accepted (not 415), reaches validation, no-store", async () =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                using var request = new HttpRequestMessage(HttpMethod.Patch, AdminCatalogEndpoints.ProductsRoute + "/1");
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.TryAddWithoutValidation("If-Match", "not-a-strong-etag");
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
                using var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest
                    && response.StatusCode != HttpStatusCode.UnsupportedMediaType
                    && IsNoStore(response);
            });

            await checkAsync("PATCH invalid content type returns 415 no-store", async () =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                using var request = new HttpRequestMessage(HttpMethod.Patch, AdminCatalogEndpoints.ProductsRoute + "/1");
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Headers.TryAddWithoutValidation("If-Match", "not-a-strong-etag");
                request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain");
                using var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.UnsupportedMediaType && IsNoStore(response);
            });

            await checkAsync("Admin Catalog applies no-store on validation errors without database access", async () =>
            {
                using var csrfClient = CreateCookieClient(client);
                var csrfToken = await GetCsrfTokenAsync(csrfClient, AdminRoles.Owner);
                using var request = new HttpRequestMessage(HttpMethod.Post, AdminCatalogEndpoints.CategoriesRoute);
                request.Headers.Add(AuthEndpoints.CsrfHeaderName, csrfToken);
                request.Headers.Add(TestAuthHandler.RoleHeader, AdminRoles.Owner);
                request.Content = JsonContent.Create(new { slug = "Invalid Slug", name = "", position = -1 });
                using var response = await csrfClient.SendAsync(request);
                return response.StatusCode == HttpStatusCode.BadRequest && IsNoStore(response);
            });

            await checkAsync("JSON Merge Patch optional semantics preserve omitted, clear nullable, reject required null", () =>
            {
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
                options.Converters.Add(new OptionalJsonConverterFactory());
                var patch = JsonSerializer.Deserialize<AdminPatchProductRequest>(
                    "{\"price\":19.99,\"brand\":null,\"unknown\":123}", options)!;
                var baseline = new Kemra.Api.Models.Product
                {
                    Id = 1,
                    Title = "T",
                    CategoryId = 1,
                    AudienceId = AudienceIds.NotSpecified,
                    Price = 1m,
                    Brand = "B",
                    PublicationStatus = "draft"
                };
                var ok = AdminCatalogEndpoints.TryApplyProductPatch(baseline, patch, out var values, out var errors);
                var requiredNull = AdminCatalogEndpoints.TryApplyProductPatch(
                    baseline, new AdminPatchProductRequest(Title: Optional<string>.PresentNull), out _, out _);
                return Task.FromResult(
                    ok
                    && errors.Count == 0
                    && !patch.Title.IsPresent
                    && patch.Price.IsPresent && !patch.Price.IsNull
                    && patch.Brand.IsPresent && patch.Brand.IsNull
                    && values!.Title == "T"
                    && values.Brand is null
                    && values.CategoryId == 1
                    && !requiredNull);
            });
        }, AdminCatalogEndpointChecks.ConfigureTestApp, null);
    }

    private static bool IsNoStore(HttpResponseMessage response) =>
        response.Headers.CacheControl?.NoStore == true
        || (response.Headers.TryGetValues("Cache-Control", out var values)
            && values.Any(v => v.Contains("no-store", StringComparison.OrdinalIgnoreCase)));

    private static HttpClient CreateCookieClient(HttpClient client) =>
        new(new HttpClientHandler
        {
            UseCookies = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        })
        { BaseAddress = client.BaseAddress };

    private static async Task<string> GetCsrfTokenAsync(HttpClient client, string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthEndpoints.CsrfRoute);
        request.Headers.Add(TestAuthHandler.RoleHeader, role);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        return payload?.Token ?? string.Empty;
    }
}
