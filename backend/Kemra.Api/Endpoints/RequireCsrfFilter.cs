using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kemra.Api.Endpoints;

/// <summary>Marker metadata placed on every endpoint that uses the shared CSRF filter.</summary>
public sealed class RequireCsrfMetadata
{
    public static readonly RequireCsrfMetadata Instance = new();

    private RequireCsrfMetadata()
    {
    }
}

/// <summary>
/// Shared antiforgery filter. Safe methods pass through; POST/PUT/PATCH/DELETE must carry a
/// valid request token and cookie. Failures keep the existing 400 Problem Details shape.
/// </summary>
public sealed class RequireCsrfFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    private static readonly HashSet<string> UnsafeMethods =
        new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        if (UnsafeMethods.Contains(context.HttpContext.Request.Method))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context.HttpContext);
            }
            catch (AntiforgeryValidationException)
            {
                return InvalidCsrfResult();
            }
        }

        return await next(context);
    }

    /// <summary>The single generic CSRF failure used by every protected admin endpoint.</summary>
    public static IResult InvalidCsrfResult() =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Invalid or missing CSRF token.");
}

/// <summary>
/// Applies the filter and a marker together. Works on route handlers and on groups, so a
/// protected group never produces an unsafe endpoint without the CSRF marker.
/// </summary>
public static class RequireCsrfExtensions
{
    public static RouteHandlerBuilder RequireCsrf(this RouteHandlerBuilder builder)
    {
        builder.WithMetadata(RequireCsrfMetadata.Instance);
        return builder.AddEndpointFilter<RequireCsrfFilter>();
    }

    public static RouteGroupBuilder RequireCsrf(this RouteGroupBuilder builder)
    {
        builder.WithMetadata(RequireCsrfMetadata.Instance);
        return builder.AddEndpointFilter<RequireCsrfFilter>();
    }
}
