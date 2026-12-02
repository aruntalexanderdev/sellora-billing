namespace Sellora.Infrastructure.Services;

/// <summary>
/// Web Push settings, bound from <c>Push:*</c> (Deployment notes "VAPID"). Never committed: set <c>Push__VapidPublicKey</c>, <c>Push__VapidPrivateKey</c>,
/// <c>Push__Subject</c> (a <c>mailto:</c> or <c>https:</c> contact) as application settings. Any of them missing disables push entirely.
/// </summary>
public sealed class PushOptions
{
    public const string SectionName = "Push";

    public string? VapidPublicKey { get; set; }
    public string? VapidPrivateKey { get; set; }
    public string? Subject { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(VapidPublicKey) && !string.IsNullOrWhiteSpace(VapidPrivateKey) && !string.IsNullOrWhiteSpace(Subject);
}
