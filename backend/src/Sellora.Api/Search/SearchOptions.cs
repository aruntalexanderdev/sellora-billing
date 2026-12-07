using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;

namespace Sellora.Api.Search;

/// <summary>Configuration section <c>Search</c>. Defaults are the approved contract (GS-D21, GS-D24); tests lower or raise them.</summary>
public sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>Requests per window per membership (OQ8: 30 per minute).</summary>
    public int PermitLimit { get; set; } = 30;

    public int WindowSeconds { get; set; } = 60;

    /// <summary>Per-provider budget (GS-D21: 300 ms).</summary>
    public int ProviderTimeoutMs { get; set; } = 300;

    /// <summary>Budget for all providers of one request (GS-D21: 1.5 s).</summary>
    public int TotalBudgetMs { get; set; } = 1500;
}

/// <summary>The "search" rate-limit policy: fixed window partitioned by membership id (GS-D24). Counters are per instance (accepted risk R2).</summary>
public static class SearchRateLimit
{
    public const string PolicyName = "search";
    public const string RateLimitedCode = "rate_limited";

    public static RateLimitPartition<string> Partition(HttpContext http)
    {
        var options = http.RequestServices.GetRequiredService<IOptions<SearchOptions>>().Value;
        var membership = http.RequestServices.GetService<IMembershipContext>()?.MembershipId;
        var key = membership is { } id ? "m:" + id.ToString("N")
            : "u:" + (http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub") ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous");
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, options.PermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, options.WindowSeconds)),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    }

    public static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var window = http.RequestServices.GetRequiredService<IOptions<SearchOptions>>().Value.WindowSeconds;
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var span) ? (int)Math.Ceiling(span.TotalSeconds) : window;
        http.Response.Headers.RetryAfter = Math.Max(1, retryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many searches. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["code"] = RateLimitedCode })
            .ExecuteAsync(http);
    }
}
