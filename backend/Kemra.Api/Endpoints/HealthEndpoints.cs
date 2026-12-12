using Kemra.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Endpoints;

/// <summary>Response shape for a liveness endpoint.</summary>
public sealed record HealthResponse(string Status, string Service, DateTimeOffset CheckedAt);

/// <summary>Minimal readiness response; no dependency details or secrets.</summary>
public sealed record ReadinessResponse(string Status, string Service);

/// <summary>Substitutable database readiness probe for isolated tests.</summary>
public interface IDatabaseReadinessProbe
{
    Task<bool> IsReadyAsync(CancellationToken cancellationToken = default);
}

public sealed class KemraDatabaseReadinessProbe(KemraDbContext dbContext) : IDatabaseReadinessProbe
{
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await dbContext.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception)
        {
            // Never expose database/server details or connection material.
            return false;
        }
    }
}

public static class HealthEndpoints
{
    public const string Route = "/api/v1/health";
    public const string ReadinessRoute = Route + "/ready";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, () => Results.Ok(new HealthResponse(
                Status: "ok",
                Service: "kemra-api",
                CheckedAt: DateTimeOffset.UtcNow)))
            .WithName("GetHealth")
            .WithTags("Health")
            .WithSummary("Reports whether the Kemra API process is running.")
            .Produces<HealthResponse>(StatusCodes.Status200OK)
            .AllowAnonymous();

        endpoints.MapGet(ReadinessRoute, async ([FromServices] IDatabaseReadinessProbe readinessProbe, CancellationToken cancellationToken) =>
        {
            var ready = await readinessProbe.IsReadyAsync(cancellationToken);
            return ready
                ? Results.Ok(new ReadinessResponse("ready", "kemra-api"))
                : Results.Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Service unavailable.",
                    detail: "Required dependencies are not ready.");
        })
        .WithName("GetReadiness")
        .WithTags("Health")
        .WithSummary("Reports whether required dependencies are ready; no details are exposed.")
        .Produces<ReadinessResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .AllowAnonymous();

        return endpoints;
    }
}
