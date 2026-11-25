using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api;

/// <summary>
/// Builds the Kemra API application. Kept in one place so the local smoke test
/// exercises exactly the same pipeline as <c>Program.cs</c>.
/// </summary>
public static class KemraApi
{
    public const string CorsPolicyName = "KemraFrontend";

    public static WebApplication CreateApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // OpenAPI document for this ASP.NET Core 10 Web API template.
        builder.Services.AddOpenApi();
        builder.Services.AddProblemDetails();

        // The SQL Server provider is configured here, but no connection string is stored in
        // the repository. Supply ConnectionStrings:Kemra later through environment variables
        // or user secrets before any endpoint actually queries the database.
        builder.Services.AddDbContext<KemraDbContext>(options =>
        {
            var connectionString = builder.Configuration.GetConnectionString("Kemra");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseSqlServer();
            }
            else
            {
                options.UseSqlServer(connectionString);
            }
        });

        var allowedOrigins = builder.Configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? [];

        builder.Services.AddCors(options =>
        {
            options.AddPolicy(CorsPolicyName, policy =>
            {
                if (allowedOrigins.Length > 0)
                {
                    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
                }
            });
        });

        var app = builder.Build();

        // The OpenAPI document is a local development aid, not a public production endpoint.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        if (allowedOrigins.Length > 0)
        {
            app.UseCors(CorsPolicyName);
        }

        app.UseExceptionHandler();
        app.MapHealthEndpoints();
        app.MapCatalogEndpoints();

        return app;
    }
}
