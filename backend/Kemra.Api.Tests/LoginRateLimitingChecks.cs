using System.Net;
using Kemra.Api;
using Kemra.Api.Endpoints;
using Microsoft.AspNetCore.Http;

namespace Kemra.Api.Tests;

/// <summary>No-network checks for chained per-IP + global login rate limiting.</summary>
public static class LoginRateLimitingChecks
{
    public static async Task RunAsync(Func<string, Func<Task<bool>>, Task> checkAsync)
    {
        await checkAsync("AdminLogin keeps 5 per IP + 30 across all IPs; shared 1-minute fixed windows; 429 policy", () =>
        {
            var apiSource = File.ReadAllText(Path.Combine(ApiRoot(), "KemraApi.cs"));
            return Task.FromResult(
                KemraApi.LoginPerIpPermitLimit == 5
                && KemraApi.LoginGlobalPermitLimit == 30
                && apiSource.Contains("PartitionedRateLimiter.CreateChained(perIpLogin, globalLogin)", StringComparison.Ordinal)
                && apiSource.Contains("Window = TimeSpan.FromMinutes(1)", StringComparison.Ordinal)
                && apiSource.Contains("options.RejectionStatusCode = StatusCodes.Status429TooManyRequests", StringComparison.Ordinal)
                && apiSource.Contains("options.GlobalLimiter = CreateLoginRateLimiter();", StringComparison.Ordinal));
        });

        await checkAsync("AdminLogin per-IP chained limiter rejects attempt 6 from one IP", async () =>
        {
            await using var limiter = KemraApi.CreateLoginRateLimiter();
            for (var attempt = 1; attempt <= KemraApi.LoginPerIpPermitLimit; attempt++)
            {
                using var acquired = limiter.AttemptAcquire(LoginRequest(IPAddress.Parse("127.0.0.1")));
                if (!acquired.IsAcquired) return false;
            }

            using var rejected = limiter.AttemptAcquire(LoginRequest(IPAddress.Parse("127.0.0.1")));
            return !rejected.IsAcquired;
        });

        await checkAsync("AdminLogin chained global limiter rejects attempt 31 across distinct IPs", async () =>
        {
            await using var limiter = KemraApi.CreateLoginRateLimiter();
            for (var attempt = 1; attempt <= KemraApi.LoginGlobalPermitLimit; attempt++)
            {
                var ip = IPAddress.Parse($"127.0.0.{attempt}");
                using var acquired = limiter.AttemptAcquire(LoginRequest(ip));
                if (!acquired.IsAcquired) return false;
            }

            using var rejected = limiter.AttemptAcquire(LoginRequest(IPAddress.Parse("127.0.1.1")));
            return !rejected.IsAcquired;
        });

        await checkAsync("AdminLogin chained limiter does not affect non-login routes", async () =>
        {
            await using var limiter = KemraApi.CreateLoginRateLimiter();
            for (var attempt = 0; attempt < KemraApi.LoginGlobalPermitLimit + 10; attempt++)
            {
                var context = LoginRequest(IPAddress.Parse("127.0.0.1"));
                context.Request.Path = "/api/v1/health";
                using var acquired = limiter.AttemptAcquire(context);
                if (!acquired.IsAcquired) return false;
            }

            return true;
        });
    }

    private static string ApiRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Kemra.Api"));

    private static DefaultHttpContext LoginRequest(IPAddress ip)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = AuthEndpoints.LoginRoute;
        context.Connection.RemoteIpAddress = ip;
        return context;
    }
}
