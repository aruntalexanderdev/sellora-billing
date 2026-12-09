using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using Anthropic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Ai;

/// <summary>Builds (and caches per connection Id + config fields) the provider chat client. Replace in DI so tests can inject a fake <see cref="IChatClient"/>.</summary>
public interface IAiClientFactory
{
    /// <exception cref="AiUnavailableException"><c>ai_not_configured</c> when the key cannot be decrypted or the endpoint is refused.</exception>
    IChatClient GetClient(AiProviderConnection connection);

    /// <summary>Drops the cached client of the connection (called on save).</summary>
    void Evict(Guid connectionId);
}

/// <summary>
/// Singleton. Clients are cached by (Id, config fields): a changed configuration (another instance saved the connection) rebuilds on the next request, so AC6
/// holds without a restart. All provider traffic goes through the named <c>"ai"</c> HttpClient (no redirects, SSRF-guarded connect callback);
/// SDK retries are off and the per-request timeout is applied by the caller from the connection.
/// </summary>
public sealed class AiClientFactory(
    IHttpClientFactory httpClients, ISecretProtector protector, AiEndpointGuard guard, ILogger<AiClientFactory> logger) : IAiClientFactory
{
    public const string HttpClientName = "ai";
    private readonly ConcurrentDictionary<Guid, (ConfigKey Key, IChatClient Client)> _cache = new();

    public IChatClient GetClient(AiProviderConnection connection)
    {
        if (_cache.TryGetValue(connection.Id, out var hit) && hit.Key == ConfigKey.Of(connection)) return hit.Client;

        var client = Build(connection);
        _cache[connection.Id] = (ConfigKey.Of(connection), client);
        return client;
    }

    /// <summary>The fields that determine the client. Status writes (LastError, LastTested*) change the row's Version but not this key, so they never rebuild the client.</summary>
    private readonly record struct ConfigKey(AiProviderType Type, string? Endpoint, string Model, string? ProtectedKey, int TimeoutSeconds, int MaxConcurrent)
    {
        public static ConfigKey Of(AiProviderConnection c) => new(c.ProviderType, c.EndpointUrl, c.ModelName, c.ApiKeyProtected, c.TimeoutSeconds, c.MaxConcurrentRequests);
    }

    public void Evict(Guid connectionId) => _cache.TryRemove(connectionId, out _);

    private IChatClient Build(AiProviderConnection c)
    {
        if (string.IsNullOrEmpty(c.ApiKeyProtected) || !protector.TryUnprotect(c.ApiKeyProtected, out var key) || key.Length == 0)
            throw new AiUnavailableException(AiErrorCodes.NotConfigured, "AI is not configured.");

        var endpoint = guard.ResolveEndpoint(c.ProviderType, c.EndpointUrl, out var problem);
        if (endpoint is null)
        {
            logger.LogWarning("AI connection {ConnectionId} refused: {Problem}", c.Id, problem);
            throw new AiUnavailableException(AiErrorCodes.NotConfigured, "AI is not configured.");
        }

        var http = httpClients.CreateClient(HttpClientName);
        return c.ProviderType switch
        {
            AiProviderType.Anthropic => BuildAnthropic(c, key, endpoint, http),
            _ => BuildOpenAiFamily(c, key, endpoint, http),
        };
    }

    private static IChatClient BuildOpenAiFamily(AiProviderConnection c, string key, Uri endpoint, HttpClient http)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            Transport = new HttpClientPipelineTransport(http),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
        };
        // Azure OpenAI (v1 endpoint) takes the key as an api-key header; the others use Bearer.
        if (c.ProviderType == AiProviderType.AzureOpenAi)
            options.AddPolicy(new ApiKeyHeaderPolicy(key), PipelinePosition.PerCall);
        var credential = new ApiKeyCredential(key);
        var client = new OpenAIClient(credential, options);
        return client.GetChatClient(c.ModelName).AsIChatClient();
    }

    private static IChatClient BuildAnthropic(AiProviderConnection c, string key, Uri endpoint, HttpClient http)
    {
        var client = new AnthropicClient
        {
            ApiKey = key,
            BaseUrl = endpoint.ToString(),
            HttpClient = http,
            MaxRetries = 0,
        };
        return client.AsIChatClient(c.ModelName);
    }

    /// <summary>Adds the Azure <c>api-key</c> header (the OpenAI SDK sends Bearer, which Azure also accepts on the v1 endpoint, but api-key is the documented form).</summary>
    private sealed class ApiKeyHeaderPolicy(string key) : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            message.Request.Headers.Set("api-key", key);
            ProcessNext(message, pipeline, currentIndex);
        }

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            message.Request.Headers.Set("api-key", key);
            await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        }
    }
}
