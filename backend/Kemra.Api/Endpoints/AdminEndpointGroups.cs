using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Shared factory for protected admin groups. New admin slices call MapAdminGroup with the
/// module read/write permissions from <see cref="AdminPermissions"/> so that the marked CSRF
/// filter and the per-endpoint read/write authorization are applied in one place. The Owner
/// role bypasses permission checks centrally.
/// </summary>
public static class AdminEndpointGroups
{
    public const string AdminPrefix = "/api/v1/admin";

    public static RouteGroupBuilder MapAdminGroup(this IEndpointRouteBuilder endpoints, string relativePath, string readPermission, string writePermission)
    {
        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        return endpoints.MapGroup($"{AdminPrefix}{path}")
            .RequireCsrf()
            .RequireReadWriteAuthorization(readPermission, writePermission);
    }

    /// <summary>
    /// Assigns exactly one authorization policy to every endpoint in the group by HTTP method:
    /// GET/HEAD endpoints require <paramref name="readPermission"/>, every other method requires
    /// <paramref name="writePermission"/>. Unknown/absent method metadata fails safe to the write
    /// policy. The policy is endpoint metadata (AuthorizeAttribute), so the authorization
    /// middleware still produces the standard 401/403 before any endpoint code runs.
    /// </summary>
    public static RouteGroupBuilder RequireReadWriteAuthorization(
        this RouteGroupBuilder group, string readPermission, string writePermission)
    {
        ((IEndpointConventionBuilder)group).Add(builder =>
        {
            if (builder is not RouteEndpointBuilder routeBuilder)
            {
                return;
            }

            var methods = routeBuilder.Metadata.OfType<HttpMethodMetadata>().FirstOrDefault()?.HttpMethods;
            var isRead = methods is { Count: > 0 }
                && methods.All(method => HttpMethods.IsGet(method) || HttpMethods.IsHead(method));

            routeBuilder.Metadata.Add(new AuthorizeAttribute
            {
                Policy = isRead ? readPermission : writePermission,
            });
        });
        return group;
    }
}
