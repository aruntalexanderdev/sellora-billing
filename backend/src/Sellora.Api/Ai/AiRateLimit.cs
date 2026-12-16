using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Sellora.Api.Search;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;

namespace Sellora.Api.Ai;

/// <summary>The "ai-assist" rate-limit policy: fixed window per membership (default 10 per 60 s), a copy of the search limiter. Counters are per instance; the monthly cap is global in the database.</summary>
public static class AiRateLimit
{
    public const string PolicyName = "ai-assist";

    public static RateLimitPartition<string> Partition(HttpContext http)
    {
        var options = http.RequestServices.GetRequiredService<IOptionsMonitor<AiOptions>>().CurrentValue.RateLimit;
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
        var window = http.RequestServices.GetRequiredService<IOptionsMonitor<AiOptions>>().CurrentValue.RateLimit.WindowSeconds;
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var span) ? (int)Math.Ceiling(span.TotalSeconds) : window;
        http.Response.Headers.RetryAfter = Math.Max(1, retryAfter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many AI requests. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["code"] = AiErrorCodes.RateLimited })
            .ExecuteAsync(http);
    }
}

/// <summary>The single <c>OnRejected</c> callback of the limiter: picks the writer (and error code) of the policy that rejected the request.</summary>
public static class RateLimitRejections
{
    public static ValueTask WriteAsync(OnRejectedContext context, CancellationToken ct)
    {
        var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        return policy switch
        {
            AiRateLimit.PolicyName => AiRateLimit.WriteRejectionAsync(context, ct),
            Sellora.Api.Authorization.ForgotPasswordRateLimit.PolicyName => Sellora.Api.Authorization.ForgotPasswordRateLimit.WriteRejectionAsync(context, ct),
            Sellora.Api.Payments.WebhookRateLimit.PolicyName => Sellora.Api.Payments.WebhookRateLimit.WriteRejectionAsync(context, ct),
            _ => SearchRateLimit.WriteRejectionAsync(context, ct),
        };
    }
}
