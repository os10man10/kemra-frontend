using Kemra.Api.Data;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

public sealed record CreateAdminUserRequest(string? Email, string? Password, string? RoleName, string[]? Permissions);
public sealed record SetRolesRequest(string[]? Roles);
public sealed record RolePermissionsRequest(string? RoleName, string[]? Permissions);
public sealed record ResetPasswordRequest(string? NewPassword);
public sealed record AdminUserDto(int Id, string Email, bool IsEnabled, string[] Roles, string[] Permissions);
public sealed record RolePermissionsDto(string RoleName, string[] Permissions);

/// <summary>
/// Owner-only admin account management (PH02 Batch 4). The whole group requires the central
/// Owner policy plus CSRF; the lifecycle service re-checks the Owner actor for every operation.
/// Passwords are hashed by Identity and never returned; error messages stay generic.
/// </summary>
public static class AdminUsersEndpoints
{
    public const string UsersRoute = "/api/v1/admin/users";
    public const string UsersRoutePrefix = "/api/v1/admin/users";

    public static IEndpointRouteBuilder MapAdminUsersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup(UsersRoute)
            .RequireAuthorization(AdminPolicies.OwnerOnly)
            .RequireCsrf();

        admin.MapPost("", async (
            CreateAdminUserRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var lifecycle = new AdminAccountLifecycleService(users, roles, db);
            var result = await lifecycle.CreateAsync(
                actor, request.Email, request.Password, request.RoleName, request.Permissions);
            if (!result.Success || result.User is null) { return Failure(result.Error); }
            return Results.Created($"{UsersRoute}/{result.User.Id}", await ToDtoAsync(users, roles, result.User));
        })
        .WithName("CreateAdminUser")
        .WithTags("AdminUsers")
        .Produces<AdminUserDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("", async (
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var lifecycle = new AdminAccountLifecycleService(users, roles, db);
            var items = new List<AdminUserDto>();
            foreach (var user in lifecycle.ListUsers())
            {
                items.Add(await ToDtoAsync(users, roles, user));
            }
            return Results.Ok(items);
        })
        .WithName("ListAdminUsers")
        .WithTags("AdminUsers")
        .Produces<IReadOnlyList<AdminUserDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/{id:int}/disable", async (
            int id,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var result = await new AdminAccountLifecycleService(users, roles, db).DisableAsync(actor, id);
            return result.Success && result.User is not null
                ? Results.Ok(await ToDtoAsync(users, roles, result.User))
                : Failure(result.Error);
        })
        .WithName("DisableAdminUser")
        .WithTags("AdminUsers")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/{id:int}/enable", async (
            int id,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var result = await new AdminAccountLifecycleService(users, roles, db).EnableAsync(actor, id);
            return result.Success && result.User is not null
                ? Results.Ok(await ToDtoAsync(users, roles, result.User))
                : Failure(result.Error);
        })
        .WithName("EnableAdminUser")
        .WithTags("AdminUsers")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/{id:int}/reset-password", async (
            int id,
            ResetPasswordRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            AdminAccountOpResult result;
            try
            {
                result = await new AdminAccountLifecycleService(users, roles, db)
                    .ResetPasswordByOwnerAsync(actor, id, request.NewPassword);
            }
            catch (DbUpdateException ex) when (IsDeadlock(ex))
            {
                // The lifecycle transaction rolled back in full (no partial
                // password/stamp/audit state); surface a controlled conflict.
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Another operation changed this account. Reload and retry.");
            }
            return result.Success && result.User is not null
                ? Results.Ok(await ToDtoAsync(users, roles, result.User))
                : Failure(result.Error);
        })
        .WithName("ResetAdminUserPassword")
        .WithTags("AdminUsers")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPut("/{id:int}/roles", async (
            int id,
            SetRolesRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var result = await new AdminAccountLifecycleService(users, roles, db)
                .SetRolesAsync(actor, id, request.Roles);
            return result.Success && result.User is not null
                ? Results.Ok(await ToDtoAsync(users, roles, result.User))
                : Failure(result.Error);
        })
        .WithName("SetAdminUserRoles")
        .WithTags("AdminUsers")
        .Produces<AdminUserDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/roles/permissions", async (
            RolePermissionsRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var lifecycle = new AdminAccountLifecycleService(users, roles, db);
            var result = await lifecycle.GrantPermissionsAsync(actor, request.RoleName, request.Permissions);
            if (!result.Success) { return Failure(result.Error); }
            var permissions = await lifecycle.GetRolePermissionsAsync(request.RoleName ?? string.Empty);
            return Results.Ok(new RolePermissionsDto(request.RoleName ?? string.Empty, permissions.ToArray()));
        })
        .WithName("GrantRolePermissions")
        .WithTags("AdminUsers")
        .Produces<RolePermissionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/roles/permissions/revoke", async (
            RolePermissionsRequest request,
            HttpContext httpContext,
            UserManager<ApplicationUser> users,
            RoleManager<ApplicationRole> roles) =>
        {
            var db = httpContext.RequestServices.GetRequiredService<KemraDbContext>();
            var actor = await users.GetUserAsync(httpContext.User);
            if (actor is null) { return Results.Unauthorized(); }
            var lifecycle = new AdminAccountLifecycleService(users, roles, db);
            var result = await lifecycle.RevokePermissionsAsync(actor, request.RoleName, request.Permissions);
            if (!result.Success) { return Failure(result.Error); }
            var permissions = await lifecycle.GetRolePermissionsAsync(request.RoleName ?? string.Empty);
            return Results.Ok(new RolePermissionsDto(request.RoleName ?? string.Empty, permissions.ToArray()));
        })
        .WithName("RevokeRolePermissions")
        .WithTags("AdminUsers")
        .Produces<RolePermissionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    private static async Task<AdminUserDto> ToDtoAsync(
        UserManager<ApplicationUser> users, RoleManager<ApplicationRole> roles, ApplicationUser user)
    {
        var roleNames = await users.GetRolesAsync(user);
        var permissions = await PermissionClaimChecks.GetPermissionClaimsAsync(user, users, roles);
        return new AdminUserDto(
            user.Id,
            user.Email ?? string.Empty,
            user.IsEnabled,
            roleNames.ToArray(),
            permissions.Select(claim => claim.Value).ToArray());
    }

    private static bool IsDeadlock(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number == 1205) { return true; }
        }
        return false;
    }

    private static IResult Failure(string? error) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: error ?? "The operation was rejected.");
}
