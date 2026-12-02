using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using WebPush;
using DomainPushSubscription = Sellora.Domain.Entities.PushSubscription;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// <see cref="IPushSender"/> for <see cref="PushChannels.WebPush"/> using VAPID (WebPush package). Disabled (<see cref="IsEnabled"/> false, no calls) without keys.
/// 404 / 410 from the push service = <see cref="PushSendResult.Gone"/>; every other problem = <see cref="PushSendResult.Failed"/>. Never throws for delivery errors.
/// </summary>
public sealed class WebPushSender : IPushSender
{
    /// <summary>Seconds a push service may hold the message for an offline device (an action prompt is stale after a day).</summary>
    public const int TimeToLiveSeconds = 24 * 60 * 60;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly WebPushClient? _client;
    private readonly VapidDetails? _vapid;
    private readonly ILogger<WebPushSender> _logger;

    public WebPushSender(HttpClient http, IOptions<PushOptions> options, ILogger<WebPushSender> logger)
    {
        _logger = logger;
        var o = options.Value;
        if (!o.IsConfigured) return;
        try
        {
            _vapid = new VapidDetails(o.Subject!.Trim(), o.VapidPublicKey!.Trim(), o.VapidPrivateKey!.Trim());
            _client = new WebPushClient(http);
        }
        catch (Exception ex)
        {
            _vapid = null;
            _client = null;
            logger.LogError(ex, "Push:* settings are invalid (subject must be mailto: or https:, keys URL-safe base64); Web Push is disabled.");
        }
    }

    public string Channel => PushChannels.WebPush;

    public bool IsEnabled => _client is not null && _vapid is not null;

    public async Task<PushSendResult> SendAsync(DomainPushSubscription subscription, PushPayload payload, CancellationToken ct)
    {
        if (_client is null || _vapid is null) return PushSendResult.Failed;
        try
        {
            var target = new WebPush.PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
            var body = JsonSerializer.Serialize(new { title = payload.Title, body = payload.Body, url = payload.Url, tag = payload.Tag }, Json);
            var options = new Dictionary<string, object> { ["vapidDetails"] = _vapid, ["TTL"] = TimeToLiveSeconds };
            await _client.SendNotificationAsync(target, body, options, ct);
            return PushSendResult.Sent;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushSendResult.Gone;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return PushSendResult.Failed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Web Push send failed ({Type}).", ex.GetType().Name);
            return PushSendResult.Failed;
        }
    }
}
