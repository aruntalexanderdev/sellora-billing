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

    /// <summary>
    /// Push-service host suffixes a subscription endpoint may use (SSRF guard: the server POSTs to the stored endpoint). A host matches when it equals an entry or is a
    /// subdomain of it (case-insensitive; a leading dot is ignored). Override with <c>Push__AllowedEndpointHosts__0</c>... to add a service.
    /// </summary>
    public string[] AllowedEndpointHosts { get; set; } = ["fcm.googleapis.com", "push.services.mozilla.com", "notify.windows.com", "web.push.apple.com"];

    /// <summary>Subscriptions kept per user and company; registering one more drops the oldest.</summary>
    public const int MaxSubscriptionsPerUser = 10;

    /// <summary>https on the default port, no userinfo, a DNS host name (no IP literal) that is on <see cref="AllowedEndpointHosts"/>.</summary>
    public bool IsEndpointAllowed(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (uri.HostNameType != UriHostNameType.Dns) return false;
        var host = uri.Host.TrimEnd('.');
        foreach (var raw in AllowedEndpointHosts)
        {
            var suffix = raw?.Trim().TrimStart('.').TrimEnd('.');
            if (string.IsNullOrEmpty(suffix)) continue;
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public bool IsEndpointAllowed(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && IsEndpointAllowed(uri);

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(VapidPublicKey) && !string.IsNullOrWhiteSpace(VapidPrivateKey) && !string.IsNullOrWhiteSpace(Subject);
}
