using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Sellora.Domain.Ai;

namespace Sellora.Infrastructure.Ai;

/// <summary>
/// SSRF rules for provider endpoints (docs/features/ai-assist.md, Implementation design). Two layers: <see cref="ResolveEndpoint"/> validates the
/// configured URL on save and on client build (HTTPS only, fixed hosts for OpenAI/Gemini/Anthropic, Azure host suffixes, custom endpoints only when
/// allowed); <see cref="ConnectAsync"/> is the <c>SocketsHttpHandler.ConnectCallback</c> that re-checks every resolved IP at connect time (DNS rebinding):
/// loopback, link-local (incl. cloud metadata), unspecified and multicast are always refused; private ranges only when
/// <c>Ai:AllowPrivateNetworkEndpoints</c>.
/// </summary>
public sealed class AiEndpointGuard(IOptionsMonitor<AiOptions> options)
{
    public static readonly Uri OpenAiEndpoint = new("https://api.openai.com/v1");
    public static readonly Uri GeminiEndpoint = new("https://generativelanguage.googleapis.com/v1beta/openai/");
    public static readonly Uri AnthropicEndpoint = new("https://api.anthropic.com");
    private static readonly string[] AzureSuffixes = [".openai.azure.com", ".cognitiveservices.azure.com", ".services.ai.azure.com"];

    /// <summary>The endpoint to call, or null with a human-readable <paramref name="problem"/> (never contains secrets).</summary>
    public Uri? ResolveEndpoint(AiProviderType provider, string? endpointUrl, out string? problem)
    {
        problem = null;
        var url = endpointUrl?.Trim();
        switch (provider)
        {
            case AiProviderType.OpenAi: return Fixed(OpenAiEndpoint, url, out problem);
            case AiProviderType.Gemini: return Fixed(GeminiEndpoint, url, out problem);
            case AiProviderType.Anthropic: return Fixed(AnthropicEndpoint, url, out problem);
        }

        if (string.IsNullOrEmpty(url)) { problem = "An endpoint URL is required."; return null; }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            problem = "The endpoint must be an absolute https:// URL."; return null;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo)) { problem = "The endpoint must not contain credentials."; return null; }
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) { problem = "The endpoint must not contain a query or fragment."; return null; }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (provider == AiProviderType.AzureOpenAi)
        {
            if (!AzureSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal)))
            {
                problem = "The Azure OpenAI endpoint must be an Azure host (…openai.azure.com)."; return null;
            }
            var path = uri.AbsolutePath.TrimEnd('/');
            // Azure "v1" API: https://{resource}.openai.azure.com/openai/v1/
            return new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/openai/v1/" : path + "/"));
        }

        // OpenAiCompatible
        var current = options.CurrentValue;
        if (!current.AllowCustomEndpoints) { problem = "Custom endpoints are not allowed on this deployment."; return null; }
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal) && !IsAllowed(literal, current.AllowPrivateNetworkEndpoints))
        {
            problem = "This address is not allowed."; return null;
        }
        if (host is "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".internal", StringComparison.Ordinal))
        {
            problem = "This host is not allowed."; return null;
        }
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/') + "/");
    }

    private static Uri? Fixed(Uri fixedEndpoint, string? supplied, out string? problem)
    {
        problem = null;
        if (!string.IsNullOrEmpty(supplied)) { problem = "This provider uses a fixed endpoint; leave the URL empty."; return null; }
        return fixedEndpoint;
    }

    /// <summary>Always-blocked ranges plus private ranges unless <paramref name="allowPrivate"/>.</summary>
    public static bool IsAllowed(IPAddress address, bool allowPrivate)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && TryEmbeddedIPv4(address, out var embedded, out var blockedPrefix))
        {
            // IPv4-compatible, NAT64, 6to4 and Teredo carry an IPv4 address: apply the IPv4 rules to it. Where that address is not
            // extractable with certainty (Teredo's server/flags, NAT64 local-use), the whole prefix is private-network only.
            // NAT64 local-use has no extractable IPv4 (IPAddress.None): the prefix itself is the private-network decision.
            if (blockedPrefix) return allowPrivate && (embedded.Equals(IPAddress.None) || IsAllowed(embedded, allowPrivate));
            return IsAllowed(embedded, allowPrivate);
        }
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.None)) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] >= 224) return false;                       // "this" network, multicast, reserved, broadcast
            if (b[0] == 169 && b[1] == 254) return false;                     // link-local incl. 169.254.169.254 metadata
            if (b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200) return false; // Alibaba metadata
            var privateRange = b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127);
            return allowPrivate || !privateRange;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal) return false;
            var b = address.GetAddressBytes();
            if (b[0] == 0xfd && b[1] == 0x00 && b[2] == 0x0e && b[3] == 0xc2) return false; // AWS IMDS fd00:ec2::254
            var unique = (b[0] & 0xFE) == 0xFC;                                              // fc00::/7
            return allowPrivate || !unique;
        }
        return false;
    }

    /// <summary>
    /// Extracts the IPv4 address of the transition prefixes: <c>::/96</c> IPv4-compatible (last 4 bytes), <c>64:ff9b::/96</c> NAT64 (last 4), <c>2002::/16</c> 6to4
    /// (bytes 2-5) and <c>2001:0::/32</c> Teredo (client address = last 4 bytes, inverted). <paramref name="privateOnly"/> marks prefixes that are refused
    /// unless private networks are allowed: Teredo and <c>64:ff9b:1::/48</c> (NAT64 local-use).
    /// </summary>
    private static bool TryEmbeddedIPv4(IPAddress address, out IPAddress ipv4, out bool privateOnly)
    {
        var b = address.GetAddressBytes();
        privateOnly = false;
        ipv4 = IPAddress.None;
        bool ZeroRange(int from, int to) { for (var i = from; i < to; i++) if (b[i] != 0) return false; return true; }

        if (ZeroRange(0, 12)) { ipv4 = new IPAddress(b[12..16]); return true; }                       // ::a.b.c.d (also ::1 -> 0.0.0.1, still refused)
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b)                              // 64:ff9b::/96 and 64:ff9b:1::/48
        {
            if (ZeroRange(4, 12)) { ipv4 = new IPAddress(b[12..16]); return true; }
            if (b[4] == 0x00 && b[5] == 0x01) { ipv4 = IPAddress.None; privateOnly = true; return true; }
            return false;
        }
        if (b[0] == 0x20 && b[1] == 0x02) { ipv4 = new IPAddress(b[2..6]); return true; }             // 6to4
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0)                                    // Teredo
        {
            ipv4 = new IPAddress([(byte)~b[12], (byte)~b[13], (byte)~b[14], (byte)~b[15]]);
            privateOnly = true;
            return true;
        }
        return false;
    }

    /// <summary><c>SocketsHttpHandler.ConnectCallback</c>: resolves the host, refuses disallowed addresses and connects to an allowed one.</summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var allowPrivate = options.CurrentValue.AllowPrivateNetworkEndpoints;
        var host = context.DnsEndPoint.Host;
        IPAddress[] addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

        var allowed = addresses.Where(a => IsAllowed(a, allowPrivate)).ToArray();
        if (allowed.Length == 0) throw new HttpRequestException("The AI endpoint address is not allowed.");

        Exception? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
        }
        throw new HttpRequestException("The AI endpoint could not be reached.", last);
    }
}

/// <summary>Rejects any non-HTTPS request before it leaves the process (defence in depth next to the connect callback).</summary>
public sealed class HttpsOnlyHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new HttpRequestException("AI requests must use HTTPS.");
        return base.SendAsync(request, cancellationToken);
    }
}
