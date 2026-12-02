namespace Sellora.Domain.Notifications;

/// <summary>
/// What a push shows on the lock screen (NT-D51, NT-D52): generic text only - never amounts, prices, document contents or announcement text.
/// <see cref="Url"/> is a relative deep link (<c>/notifications?open={id}</c>); <see cref="Tag"/> is the notification id so the browser collapses repeats.
/// </summary>
public sealed record PushPayload(string Title, string Body, string Url, string Tag);

/// <summary>Outcome of one send. Gone = the endpoint no longer exists (HTTP 404 / 410): delete the subscription. Failed = anything else (counted).</summary>
public enum PushSendResult { Sent, Gone, Failed }

/// <summary>Validated-by-the-service input of a subscription upsert (AC49).</summary>
public sealed record PushSubscriptionInput(string? Endpoint, string? P256dh, string? Auth, string? UserAgent);

/// <summary>A committed notification that may need a push: its company and id. The dispatcher decides at send time whether and to whom.</summary>
public readonly record struct PushCandidate(Guid CompanyId, Guid NotificationId);
