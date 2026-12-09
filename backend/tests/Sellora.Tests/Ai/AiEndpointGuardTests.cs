using System.Net;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class AiEndpointGuardTests
{
    private static AiEndpointGuard Guard(bool custom = false, bool privateNet = false) =>
        new(new TestOptionsMonitor<AiOptions>(new AiOptions { AllowCustomEndpoints = custom, AllowPrivateNetworkEndpoints = privateNet }));

    private static (Uri? Uri, string? Problem) Resolve(AiEndpointGuard g, AiProviderType type, string? url)
    {
        var uri = g.ResolveEndpoint(type, url, out var problem);
        return (uri, problem);
    }

    // ---- fixed providers ----

    [Theory]
    [InlineData(AiProviderType.OpenAi, "https://api.openai.com/v1")]
    [InlineData(AiProviderType.Gemini, "https://generativelanguage.googleapis.com/v1beta/openai/")]
    [InlineData(AiProviderType.Anthropic, "https://api.anthropic.com/")]
    public void ResolveEndpoint_FixedProviderWithoutUrl_UsesTheFixedHttpsHost(AiProviderType type, string expected)
    {
        var (uri, problem) = Resolve(Guard(), type, null);

        Assert.Equal(new Uri(expected), uri);
        Assert.Null(problem);
    }

    [Theory]
    [InlineData(AiProviderType.OpenAi)]
    [InlineData(AiProviderType.Gemini)]
    [InlineData(AiProviderType.Anthropic)]
    public void ResolveEndpoint_FixedProviderWithAnEndpointUrl_IsRejected(AiProviderType type)
    {
        var (uri, problem) = Resolve(Guard(custom: true, privateNet: true), type, "https://evil.example.com");

        Assert.Null(uri);
        Assert.Contains("fixed endpoint", problem);
    }

    // ---- HTTPS only ----

    [Theory]
    [InlineData("http://res.openai.azure.com")]
    [InlineData("ftp://res.openai.azure.com")]
    [InlineData("res.openai.azure.com")]
    [InlineData("//res.openai.azure.com")]
    [InlineData("")]
    public void ResolveEndpoint_AzureNotHttps_IsRejected(string url) => Assert.Null(Resolve(Guard(), AiProviderType.AzureOpenAi, url).Uri);

    [Theory]
    [InlineData("http://llm.example.com/v1")]
    [InlineData("ws://llm.example.com/v1")]
    public void ResolveEndpoint_CompatibleNotHttps_IsRejected(string url) => Assert.Null(Resolve(Guard(custom: true), AiProviderType.OpenAiCompatible, url).Uri);

    [Theory]
    [InlineData("https://user:pass@res.openai.azure.com")]
    [InlineData("https://res.openai.azure.com/?api-key=1")]
    [InlineData("https://res.openai.azure.com/#frag")]
    public void ResolveEndpoint_CredentialsQueryOrFragment_AreRejected(string url) => Assert.Null(Resolve(Guard(), AiProviderType.AzureOpenAi, url).Uri);

    // ---- Azure host suffixes ----

    [Theory]
    [InlineData("https://myres.openai.azure.com", "https://myres.openai.azure.com/openai/v1/")]
    [InlineData("https://myres.openai.azure.com/", "https://myres.openai.azure.com/openai/v1/")]
    [InlineData("https://myres.cognitiveservices.azure.com", "https://myres.cognitiveservices.azure.com/openai/v1/")]
    [InlineData("https://myres.services.ai.azure.com", "https://myres.services.ai.azure.com/openai/v1/")]
    [InlineData("https://MyRes.OpenAI.Azure.com/openai/v1", "https://myres.openai.azure.com/openai/v1/")]
    public void ResolveEndpoint_AzureHostSuffix_IsAccepted(string url, string expected) =>
        Assert.Equal(new Uri(expected), Resolve(Guard(), AiProviderType.AzureOpenAi, url).Uri);

    [Theory]
    [InlineData("https://evil.example.com")]
    [InlineData("https://openai.azure.com.evil.com")]
    [InlineData("https://evilopenai.azure.com")]
    [InlineData("https://azure.com")]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://169.254.169.254")]
    public void ResolveEndpoint_AzureOtherHost_IsRejected(string url) => Assert.Null(Resolve(Guard(custom: true, privateNet: true), AiProviderType.AzureOpenAi, url).Uri);

    // ---- OpenAiCompatible ----

    [Fact]
    public void ResolveEndpoint_Compatible_BlockedUnlessAllowCustomEndpoints()
    {
        var (blocked, problem) = Resolve(Guard(custom: false), AiProviderType.OpenAiCompatible, "https://llm.example.com/v1");
        var (allowed, _) = Resolve(Guard(custom: true), AiProviderType.OpenAiCompatible, "https://llm.example.com/v1");

        Assert.Null(blocked);
        Assert.Contains("Custom endpoints", problem);
        Assert.Equal(new Uri("https://llm.example.com/v1/"), allowed);
    }

    [Fact]
    public void ResolveEndpoint_CompatibleWithoutUrl_IsRejected() => Assert.Null(Resolve(Guard(custom: true), AiProviderType.OpenAiCompatible, null).Uri);

    // ---- literal addresses and names ----

    [Theory]
    [InlineData("https://127.0.0.1/v1")]
    [InlineData("https://127.5.5.5/v1")]
    [InlineData("https://[::1]/v1")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://169.254.1.1/v1")]
    [InlineData("https://[fe80::1]/v1")]
    [InlineData("https://[fd00:ec2::254]/v1")]
    [InlineData("https://100.100.100.200/v1")]
    [InlineData("https://0.0.0.0/v1")]
    [InlineData("https://[::ffff:127.0.0.1]/v1")]
    [InlineData("https://[::ffff:169.254.169.254]/v1")]
    [InlineData("https://localhost/v1")]
    [InlineData("https://api.localhost/v1")]
    [InlineData("https://metadata.google.internal/v1")]
    public void ResolveEndpoint_LoopbackLinkLocalAndImds_AreBlockedEvenWhenPrivateNetworksAreAllowed(string url) =>
        Assert.Null(Resolve(Guard(custom: true, privateNet: true), AiProviderType.OpenAiCompatible, url).Uri);

    [Theory]
    [InlineData("https://10.0.0.5/v1")]
    [InlineData("https://172.16.0.9/v1")]
    [InlineData("https://172.31.255.1/v1")]
    [InlineData("https://192.168.1.20/v1")]
    [InlineData("https://100.64.0.1/v1")]
    [InlineData("https://[fd12:3456::1]/v1")]
    public void ResolveEndpoint_PrivateRanges_DependOnAllowPrivateNetworkEndpoints(string url)
    {
        Assert.Null(Resolve(Guard(custom: true, privateNet: false), AiProviderType.OpenAiCompatible, url).Uri);
        Assert.NotNull(Resolve(Guard(custom: true, privateNet: true), AiProviderType.OpenAiCompatible, url).Uri);
    }

    // ---- IsAllowed (the connect-time check) ----

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("52.0.0.1")]
    [InlineData("172.15.0.1")]     // just outside 172.16/12
    [InlineData("172.32.0.1")]
    [InlineData("100.63.0.1")]     // just outside 100.64/10
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700::1111")]
    public void IsAllowed_PublicAddresses_AreAllowedAlways(string ip)
    {
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("::1")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("100.100.100.200")]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("::")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    public void IsAllowed_LoopbackLinkLocalImdsAndSpecial_AreNeverAllowed(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("fc00::1")]
    [InlineData("fd12::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void IsAllowed_PrivateRanges_AreAllowedOnlyWhenConfigured(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    // ---- IPv6 transition prefixes carrying an IPv4 address ----

    [Theory]
    [InlineData("::127.0.0.1")]                  // IPv4-compatible loopback
    [InlineData("::169.254.169.254")]            // IPv4-compatible IMDS
    [InlineData("::10.0.0.1")]                   // IPv4-compatible private
    [InlineData("64:ff9b::7f00:1")]              // NAT64 of 127.0.0.1
    [InlineData("64:ff9b::a9fe:a9fe")]           // NAT64 of 169.254.169.254
    [InlineData("64:ff9b::a00:1")]               // NAT64 of 10.0.0.1
    [InlineData("2002:7f00:1::")]                // 6to4 of 127.0.0.1
    [InlineData("2002:a9fe:a9fe::1")]            // 6to4 of 169.254.169.254
    [InlineData("2002:a00:1::1")]                // 6to4 of 10.0.0.1
    public void IsAllowed_TransitionAddressesEmbeddingABlockedOrPrivateIPv4_AreBlockedUnlessPrivateAllowed(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
    }

    [Theory]
    [InlineData("::127.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2002:7f00:1::")]
    [InlineData("2002:a9fe:a9fe::1")]
    public void IsAllowed_TransitionAddressesEmbeddingLoopbackOrImds_AreNeverAllowed(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    [Theory]
    [InlineData("64:ff9b::a00:1")]               // NAT64 of 10.0.0.1
    [InlineData("2002:a00:1::1")]                // 6to4 of 10.0.0.1
    [InlineData("::10.0.0.1")]
    public void IsAllowed_TransitionAddressesEmbeddingAPrivateIPv4_AreAllowedOnlyWhenPrivateNetworksAreAllowed(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    [Theory]
    [InlineData("64:ff9b::808:808")]             // NAT64 of 8.8.8.8
    [InlineData("2002:808:808::1")]              // 6to4 of 8.8.8.8
    [InlineData("::8.8.8.8")]
    public void IsAllowed_TransitionAddressesEmbeddingAPublicIPv4_FollowTheIPv4Rule(string ip)
    {
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
    }

    [Theory]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]   // Teredo (client 192.0.2.45)
    [InlineData("2001:0:4136:e378:8000:63bf:f7f7:f7f7")]   // Teredo (client 8.8.8.8)
    public void IsAllowed_Teredo_IsAllowedOnlyWithAllowPrivateNetworkEndpoints(string ip)
    {
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));
        Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));
    }

    [Theory]
    [InlineData("64:ff9b:1::1")]                 // NAT64 local-use /48
    [InlineData("64:ff9b:1:2:3:4:5:6")]
    public void IsAllowed_Nat64LocalUse_IsBlockedByDefault(string ip) => Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: false));

    // DEFECT (reported to the lead): TryEmbeddedIPv4 returns ipv4 = IPAddress.None for 64:ff9b:1::/48, so IsAllowed(.., allowPrivate: true) is
    // still false (255.255.255.255 is refused). Intended: allowed with AllowPrivateNetworkEndpoints. This test fails until src is fixed.
    [Theory]
    [InlineData("64:ff9b:1::1")]
    [InlineData("64:ff9b:1:2:3:4:5:6")]
    public void IsAllowed_Nat64LocalUse_IsAllowedWithAllowPrivateNetworkEndpoints(string ip) => Assert.True(AiEndpointGuard.IsAllowed(IPAddress.Parse(ip), allowPrivate: true));

    [Fact]
    public void IsAllowed_TeredoWithABlockedClientAddress_IsRefusedEvenWhenPrivateIsAllowed()
    {
        // client 127.0.0.1 is stored inverted (80ff:fffe) in the last 32 bits
        Assert.False(AiEndpointGuard.IsAllowed(IPAddress.Parse("2001:0:4136:e378:8000:63bf:80ff:fffe"), allowPrivate: true));
    }

    // ---- connect callback (DNS rebinding layer) ----

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.1")]
    public async Task ConnectCallback_BlockedAddress_FailsBeforeAnyConnection(string ip)
    {
        var guard = Guard(custom: true, privateNet: false);
        using var handler = new SocketsHttpHandler { ConnectCallback = guard.ConnectAsync, AllowAutoRedirect = false };
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"https://{ip}:9/v1"));

        Assert.Contains("not allowed", ex.InnerException?.Message ?? ex.Message);
    }

    [Fact]
    public async Task HttpsOnlyHandler_PlainHttpRequest_IsRefusedBeforeItLeavesTheProcess()
    {
        using var client = new HttpClient(new HttpsOnlyHandler { InnerHandler = new HttpClientHandler() });

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("http://example.invalid/"));
    }
}
