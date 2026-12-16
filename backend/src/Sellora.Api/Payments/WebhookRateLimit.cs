using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Sellora.Api.Authorization;

namespace Sellora.Api.Payments;

/// <summary>The "payment-webhook" policy: fixed window per client IP, 600 requests a minute (gateways deliver from a few addresses and retry on 429). The key is the last
/// <c>X-Forwarded-For</c> hop, as for forgot-password. Counters are per instance.</summary>
public static class WebhookRateLimit
{
    public const string PolicyName = "payment-webhook";
    private const int PermitLimit = 600;

    public static RateLimitPartition<string> Partition(HttpContext http) =>
        RateLimitPartition.GetFixedWindowLimiter("ip:" + ForgotPasswordRateLimit.ClientKey(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PermitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    public static ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken ct)
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return ValueTask.CompletedTask;
    }
}
