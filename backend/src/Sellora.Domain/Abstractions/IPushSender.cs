using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;

namespace Sellora.Domain.Abstractions;

/// <summary>
/// One push channel (NT-AC53). Web Push today; an FCM / APNs adapter later implements the same contract and a new <see cref="Channel"/> value.
/// Implementations never throw for a delivery problem: they map it to <see cref="PushSendResult"/>.
/// </summary>
public interface IPushSender
{
    /// <summary>The <see cref="PushSubscription.Channel"/> value this sender serves (<see cref="PushChannels"/>).</summary>
    string Channel { get; }

    /// <summary>False when the channel is not configured (e.g. no VAPID keys): the dispatcher then makes no calls for it.</summary>
    bool IsEnabled { get; }

    Task<PushSendResult> SendAsync(PushSubscription subscription, PushPayload payload, CancellationToken ct);
}

/// <summary>Sends the push for committed notifications, off the request path (called by the API's hosted dispatcher). Must never throw.</summary>
public interface INotificationPushDispatcher
{
    /// <summary>True when at least one channel can send; the hosted dispatcher does nothing at all otherwise.</summary>
    bool IsEnabled { get; }

    Task DispatchAsync(IReadOnlyCollection<Sellora.Domain.Notifications.PushCandidate> committed, CancellationToken ct);
}

/// <summary>Own-user push subscription management (AC49).</summary>
public interface IPushSubscriptionService
{
    /// <summary>Registers or refreshes the browser for the current user; an endpoint registered by another user of the company moves to the caller.</summary>
    Task UpsertAsync(PushSubscriptionInput input, CancellationToken ct = default);

    /// <summary>Deletes the caller's own row for the endpoint; true when one existed.</summary>
    Task<bool> DeleteAsync(string? endpoint, CancellationToken ct = default);
}
