using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Shared factory for protected admin groups. New admin slices call MapAdminGroup so the
/// Owner policy and the marked CSRF filter are applied in one place.
/// </summary>
public static class AdminEndpointGroups
{
    public const string AdminPrefix = "/api/v1/admin";

    public static RouteGroupBuilder MapAdminGroup(this IEndpointRouteBuilder endpoints, string relativePath)
    {
        var path = relativePath.StartsWith('/') ? relativePath : "/" + relativePath;
        return endpoints.MapGroup($"{AdminPrefix}{path}")
            .RequireAuthorization(AdminPolicies.OwnerOnly)
            .RequireCsrf();
    }
}
