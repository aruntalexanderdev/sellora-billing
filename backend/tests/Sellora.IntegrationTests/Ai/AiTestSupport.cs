using Microsoft.Extensions.AI;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;

namespace Sellora.IntegrationTests.Ai;

/// <summary>Scripted chat client for the integration tests: CI never calls a real provider.</summary>
public sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<Func<ChatResponse>> _steps = new();
    private Func<ChatResponse> _last = () => new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public ScriptedChatClient Script(string text, long input = 0, long output = 0)
    {
        lock (_steps) _steps.Enqueue(() => new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output } });
        return this;
    }

    public ScriptedChatClient ScriptThrow(Exception ex)
    {
        lock (_steps) _steps.Enqueue(() => throw ex);
        return this;
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        Func<ChatResponse> step;
        lock (_steps)
        {
            step = _steps.Count > 0 ? _steps.Dequeue() : _last;
            _last = step;
        }
        return Task.FromResult(step());
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>Replaces <see cref="IAiClientFactory"/> in DI and in services built by hand.</summary>
public sealed class ScriptedClientFactory(ScriptedChatClient client) : IAiClientFactory
{
    public IChatClient GetClient(AiProviderConnection connection) => client;
    public void Evict(Guid connectionId) { }
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

public sealed class FixedOptions<T>(T value) : Microsoft.Extensions.Options.IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
