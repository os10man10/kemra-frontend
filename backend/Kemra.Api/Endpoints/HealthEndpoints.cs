namespace Kemra.Api.Endpoints;

/// <summary>Response shape for the liveness endpoint.</summary>
public sealed record HealthResponse(string Status, string Service, DateTimeOffset CheckedAt);

public static class HealthEndpoints
{
    public const string Route = "/api/v1/health";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Route, () => Results.Ok(new HealthResponse(
            Status: "ok",
            Service: "kemra-api",
            CheckedAt: DateTimeOffset.UtcNow)))
            .WithName("GetHealth")
            .WithTags("Health")
            .WithSummary("Reports whether the Kemra API process is running.")
            .Produces<HealthResponse>(StatusCodes.Status200OK);

        return endpoints;
    }
}
