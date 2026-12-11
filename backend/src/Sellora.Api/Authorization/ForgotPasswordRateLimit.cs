using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Sellora.Api.Authorization;

/// <summary>
/// The "forgot-password" rate-limit policy (BR9): fixed window per client IP, 5 requests per 15 minutes. Counters are per instance.
/// The API runs behind a proxy (Azure App Service) without forwarded-header processing, so <c>RemoteIpAddress</c> is the proxy's and would put
/// every client in one bucket. The key is therefore the LAST <c>X-Forwarded-For</c> entry - the hop the platform proxy appended, which a client
/// cannot forge (client-supplied entries come before it) - falling back to the connection address when the header is absent (local/dev).
/// </summary>
public static class ForgotPasswordRateLimit
{
    public const string PolicyName = "forgot-password";
    public const string RateLimitedCode = "rate_limited";
    public const string GenericReply = "If an account exists for this email, your administrator has been asked to reset your password.";

    /// <summary>BR1 timing: every reply takes at least this long, so a real account is not distinguishable from an unknown one by latency.</summary>
    public static readonly TimeSpan MinimumReplyTime = TimeSpan.FromMilliseconds(600);

    private const int PermitLimit = 5;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public static RateLimitPartition<string> Partition(HttpContext http) =>
        RateLimitPartition.GetFixedWindowLimiter("ip:" + ClientKey(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PermitLimit,
            Window = Window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    internal static string ClientKey(HttpContext http)
    {
        var forwarded = http.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (!string.IsNullOrEmpty(last)) return last.Length > 64 ? last[..64] : last;
        }
        return http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    public static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken ct)
    {
        var http = context.HttpContext;
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var span) ? (int)Math.Ceiling(span.TotalSeconds) : (int)Window.TotalSeconds;
        http.Response.Headers.RetryAfter = Math.Max(1, retryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many requests. Try again later.",
            extensions: new Dictionary<string, object?> { ["code"] = RateLimitedCode })
            .ExecuteAsync(http);
    }
}
