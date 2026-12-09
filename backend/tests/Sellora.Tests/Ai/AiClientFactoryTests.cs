using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class AiClientFactoryTests
{
    private sealed class PlainHttpClientFactory : IHttpClientFactory
    {
        public int Created { get; private set; }
        public HttpClient CreateClient(string name) { Created++; Assert.Equal(AiClientFactory.HttpClientName, name); return new HttpClient(); }
    }

    private static (AiClientFactory Factory, ISecretProtector Protector, PlainHttpClientFactory Http, TestOptionsMonitor<AiOptions> Options) Create()
    {
        var protector = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
        var options = new TestOptionsMonitor<AiOptions>(new AiOptions());
        var http = new PlainHttpClientFactory();
        return (new AiClientFactory(http, protector, new AiEndpointGuard(options), NullLogger<AiClientFactory>.Instance), protector, http, options);
    }

    private static AiProviderConnection Connection(ISecretProtector p, AiProviderType type = AiProviderType.OpenAi, uint version = 1, Guid? id = null, string? endpoint = null, string key = "sk-key-1234567890") => new()
    {
        Id = id ?? Guid.NewGuid(), Name = "c", ProviderType = type, Capability = AiCapability.Text, ModelName = "m", EndpointUrl = endpoint,
        ApiKeyProtected = p.Protect(key), IsEnabled = true, IsDefault = true, Version = version,
    };

    [Fact]
    public void GetClient_SameVersion_ReturnsTheCachedClient()
    {
        var (factory, protector, http, _) = Create();
        var c = Connection(protector);

        var first = factory.GetClient(c);
        var second = factory.GetClient(c);

        Assert.Same(first, second);
        Assert.Equal(1, http.Created);
    }

    // CHANGED: the cache is keyed by config fields, not Version, so a config change (here ModelName) is what rebuilds.
    [Fact]
    public void GetClient_ConfigFieldChanged_BuildsANewClient()
    {
        var (factory, protector, http, _) = Create();
        var c = Connection(protector);
        var first = factory.GetClient(c);

        c.ModelName = "other-model";
        var second = factory.GetClient(c);

        Assert.NotSame(first, second);
        Assert.Equal(2, http.Created);
        Assert.Same(second, factory.GetClient(c));
    }

    [Fact]
    public void GetClient_VersionOnlyBump_KeepsTheCachedClient()
    {
        var (factory, protector, http, _) = Create();
        var c = Connection(protector, version: 1);
        var first = factory.GetClient(c);

        c.Version = 2;   // status write (LastError / LastTested*) moved xmin, config unchanged

        Assert.Same(first, factory.GetClient(c));
        Assert.Equal(1, http.Created);
    }

    [Fact]
    public void GetClient_DifferentConnections_AreCachedSeparately()
    {
        var (factory, protector, _, _) = Create();

        Assert.NotSame(factory.GetClient(Connection(protector)), factory.GetClient(Connection(protector)));
    }

    [Fact]
    public void Evict_DropsTheCachedClient()
    {
        var (factory, protector, _, _) = Create();
        var c = Connection(protector);
        var first = factory.GetClient(c);

        factory.Evict(c.Id);

        Assert.NotSame(first, factory.GetClient(c));
    }

    [Fact]
    public void GetClient_AnthropicAndAzureAndGemini_BuildWithoutCallingTheNetwork()
    {
        var (factory, protector, _, _) = Create();

        Assert.NotNull(factory.GetClient(Connection(protector, AiProviderType.Anthropic)));
        Assert.NotNull(factory.GetClient(Connection(protector, AiProviderType.Gemini)));
        Assert.NotNull(factory.GetClient(Connection(protector, AiProviderType.AzureOpenAi, endpoint: "https://res.openai.azure.com")));
    }

    [Fact]
    public void GetClient_KeyCannotBeDecrypted_ThrowsNotConfigured()
    {
        var (factory, _, _, _) = Create();
        var foreign = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());

        var ex = Assert.Throws<AiUnavailableException>(() => factory.GetClient(Connection(foreign)));

        Assert.Equal(AiErrorCodes.NotConfigured, ex.Code);
    }

    [Fact]
    public void GetClient_EndpointNotAllowed_ThrowsNotConfiguredWithoutBuilding()
    {
        var (factory, protector, http, _) = Create();   // OpenAiCompatible needs Ai:AllowCustomEndpoints

        var ex = Assert.Throws<AiUnavailableException>(() => factory.GetClient(Connection(protector, AiProviderType.OpenAiCompatible, endpoint: "https://llm.example.com/v1")));

        Assert.Equal(AiErrorCodes.NotConfigured, ex.Code);
        Assert.Equal(0, http.Created);
    }

    [Fact]
    public void GetClient_CustomEndpointAllowed_Builds()
    {
        var (factory, protector, _, options) = Create();
        options.CurrentValue.AllowCustomEndpoints = true;

        Assert.NotNull(factory.GetClient(Connection(protector, AiProviderType.OpenAiCompatible, endpoint: "https://llm.example.com/v1")));
    }
}
