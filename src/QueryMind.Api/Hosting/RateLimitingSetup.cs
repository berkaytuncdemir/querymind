using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using QueryMind.Api.Hubs;

namespace QueryMind.Api.Hosting;

public sealed class RateLimitOptions
{
    public const string SectionName = "QueryMind:RateLimiting";

    /// <summary>Requests per client per minute for regular endpoints.</summary>
    public int PermitsPerMinute { get; set; } = 120;

    /// <summary>Requests per client per minute for expensive endpoints (simulations, benchmarks, live analysis).</summary>
    public int HeavyPermitsPerMinute { get; set; } = 10;

    /// <summary>Token requests per IP address per minute.</summary>
    public int TokenPermitsPerMinute { get; set; } = 10;

    public IReadOnlyList<string> Validate()
        => PermitsPerMinute < 1 || HeavyPermitsPerMinute < 1 || TokenPermitsPerMinute < 1
            ? ["All QueryMind:RateLimiting permits must be at least 1."]
            : [];
}

/// <summary>Per-client fixed-window rate limiting: a global budget plus stricter named policies.</summary>
public static class RateLimitingSetup
{
    public const string HeavyPolicy = "heavy";

    public const string TokenPolicy = "token";

    public static IServiceCollection AddQueryMindRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitOptions>>((limiter, settings) =>
        {
            RateLimitOptions limits = settings.Value;
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await Results.Problem(
                    detail: "Rate limit exceeded; retry later.",
                    statusCode: StatusCodes.Status429TooManyRequests,
                    title: "Too many requests").ExecuteAsync(context.HttpContext).ConfigureAwait(false);
            };

            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                PathString path = context.Request.Path;
                if (path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments(ProgressHub.Path, StringComparison.OrdinalIgnoreCase))
                {
                    return RateLimitPartition.GetNoLimiter("unlimited");
                }

                return RateLimitPartition.GetFixedWindowLimiter("global:" + ClientKey(context), _ => Window(limits.PermitsPerMinute));
            });

            limiter.AddPolicy(HeavyPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter("heavy:" + ClientKey(context), _ => Window(limits.HeavyPermitsPerMinute)));
            limiter.AddPolicy(TokenPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter("token:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"), _ => Window(limits.TokenPermitsPerMinute)));
        });
        return services;
    }

    /// <summary>Authenticated client name when available, otherwise the remote IP address.</summary>
    public static string ClientKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name }
            ? "client:" + name
            : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    private static FixedWindowRateLimiterOptions Window(int permits) => new()
    {
        PermitLimit = permits,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    };
}
