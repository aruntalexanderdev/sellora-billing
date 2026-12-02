using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>Constant values of <see cref="PushSubscription.Channel"/>. A future FCM / APNs adapter widens CK_PushSubscriptions_Channel only (NT-AC53).</summary>
public static class PushChannels
{
    public const string WebPush = "WebPush";
}

/// <summary>One browser / device registered for push by a user in a company (Notifications N5). One row per (company, endpoint): re-registering the same browser under another user moves it.</summary>
public class PushSubscription : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public string Channel { get; set; } = PushChannels.WebPush;
    public string Endpoint { get; set; } = string.Empty;
    /// <summary>Web Push key material; required when <see cref="Channel"/> is WebPush (CK_PushSubscriptions_WebPushKeys).</summary>
    public string? P256dh { get; set; }
    public string? Auth { get; set; }
    public string? UserAgent { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSuccessAt { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }
    public int FailureCount { get; set; }
}
