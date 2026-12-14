using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Ai;

/// <summary>
/// Scripted <see cref="IChatClient"/> for AI tests: CI never calls a real provider. Each call takes the next scripted step (or repeats the last one):
/// optional delay (honours cancellation), optional exception, else text plus usage.
/// </summary>
public sealed class FakeChatClient : IChatClient
{
    public sealed record Step(string? Text = null, long InputTokens = 0, long OutputTokens = 0, TimeSpan? Delay = null, Exception? Throw = null, Task? Hold = null);

    private readonly Queue<Step> _steps = new();
    private Step _last = new("ok");
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);
    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
    public List<ChatOptions?> Options { get; } = [];

    public FakeChatClient Script(string? text, long inputTokens = 0, long outputTokens = 0) { _steps.Enqueue(new Step(text, inputTokens, outputTokens)); return this; }
    public FakeChatClient ScriptDelay(TimeSpan delay, string text = "late") { _steps.Enqueue(new Step(text, Delay: delay)); return this; }
    /// <summary>Answers only once <paramref name="hold"/> completes (honours cancellation): holds a concurrency slot for as long as the test needs, independent of runner speed.</summary>
    public FakeChatClient ScriptHold(Task hold, string text = "held") { _steps.Enqueue(new Step(text, Hold: hold)); return this; }
    public FakeChatClient ScriptThrow(Exception ex) { _steps.Enqueue(new Step(Throw: ex)); return this; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        Step step;
        lock (_steps)
        {
            Requests.Add(messages.ToList());
            Options.Add(options);
            step = _steps.Count > 0 ? _steps.Dequeue() : _last;
            _last = step;
        }
        if (step.Hold is { } hold) await hold.WaitAsync(cancellationToken);
        if (step.Delay is { } delay) await Task.Delay(delay, cancellationToken);
        if (step.Throw is not null) throw step.Throw;
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, step.Text ?? string.Empty));
        if (step.InputTokens > 0 || step.OutputTokens > 0) response.Usage = new UsageDetails { InputTokenCount = step.InputTokens, OutputTokenCount = step.OutputTokens };
        return response;
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>Replaceable <see cref="IAiClientFactory"/>: always returns the given fake and records the connections it was asked for.</summary>
public sealed class FakeAiClientFactory(FakeChatClient client) : IAiClientFactory
{
    public List<(Guid Id, uint Version)> Requested { get; } = [];
    public List<Guid> Evicted { get; } = [];
    public IChatClient GetClient(AiProviderConnection connection) { Requested.Add((connection.Id, connection.Version)); return client; }
    public void Evict(Guid connectionId) => Evicted.Add(connectionId);
}

public sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue { get; set; } = value;
    public T Get(string? name) => CurrentValue;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Logger that keeps every entry: formatted message, state key/values and exception text (BR4 assertions).</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    public sealed record Entry(LogLevel Level, string Message, string State, string Exception)
    {
        public string All => Message + "\n" + State + "\n" + Exception;
    }

    private readonly List<Entry> _entries = [];
    public IReadOnlyList<Entry> Entries { get { lock (_entries) return _entries.ToList(); } }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var kv = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join("; ", pairs.Select(p => p.Key + "=" + p.Value)) : state?.ToString() ?? "";
        lock (_entries) _entries.Add(new Entry(logLevel, formatter(state, exception), kv, exception?.ToString() ?? ""));
    }
}

/// <summary>InMemory world for the AI services: default company, ephemeral Data Protection, a scripted fake provider.</summary>
public sealed class AiWorld : IDisposable
{
    public const string ApiKey = "sk-test-SECRETKEY-1234567890abcdef";
    public static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    public SelloraDbContext Db { get; }
    public IMemoryCache Cache { get; } = new MemoryCache(new MemoryCacheOptions());
    public TestOptionsMonitor<AiOptions> Options { get; } = new(new AiOptions());
    public FakeChatClient Chat { get; } = new();
    public FakeAiClientFactory Factory { get; }
    public ISecretProtector Protector { get; } = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
    public FixedClock Clock { get; } = new(Now);
    public AiConcurrencyGate Gates { get; } = new();
    public CapturingLogger<AiAssistService> Log { get; } = new();
    public Guid CompanyId => TestCompany.DefaultId;
    public Guid ActorId { get; } = Guid.NewGuid();

    public AiWorld()
    {
        Db = TestCompany.NewDb(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Factory = new FakeAiClientFactory(Chat);
    }

    public AiUsageMeter Meter => new(Db, Clock);
    public AiAssistService Assist() => new(Db, Cache, Options, Factory, Protector, Meter, Gates, Clock, Log);
    public AiSettingsService Settings() => new(Db, Cache, Options, Meter, Clock);
    public AiConnectionService Connections(bool keyRingProtected = false) =>
        new(Db, Protector, Factory, new AiEndpointGuard(Options), Options, new AiKeyRingInfo(keyRingProtected), Clock);

    public async Task<CompanyAiSettings> EnableCompanyAsync(int? requestCap = null, long? tokenCap = null, bool enabled = true)
    {
        var row = new CompanyAiSettings
        {
            Id = Guid.NewGuid(), CompanyId = CompanyId, IsEnabled = enabled, MonthlyRequestCap = requestCap, MonthlyTokenCap = tokenCap,
            EnabledAt = enabled ? Now : null, EnabledByUserId = enabled ? ActorId : null,
        };
        Db.CompanyAiSettings.Add(row);
        await Db.SaveChangesAsync();
        Cache.Remove(AiCompanySwitch.CacheKey(CompanyId));
        return row;
    }

    public async Task<AiProviderConnection> AddConnectionAsync(
        string name = "Primary", AiProviderType provider = AiProviderType.OpenAi, int timeoutSeconds = 15, int maxConcurrent = 4,
        bool enabled = true, bool isDefault = true, string? protectedKey = null, string? key = ApiKey)
    {
        var c = new AiProviderConnection
        {
            Id = Guid.NewGuid(), Name = name, ProviderType = provider, Capability = AiCapability.Text, ModelName = "gpt-test",
            ApiKeyProtected = protectedKey ?? (key is null ? null : Protector.Protect(key)), ApiKeyHint = "cdef",
            TimeoutSeconds = timeoutSeconds, MaxConcurrentRequests = maxConcurrent, IsEnabled = enabled, IsDefault = isDefault,
        };
        Db.AiProviderConnections.Add(c);
        await Db.SaveChangesAsync();
        return c;
    }

    public async Task<AiUsageCounter> SeedUsageAsync(int requests, long inputTokens = 0, long outputTokens = 0)
    {
        var row = new AiUsageCounter { CompanyId = CompanyId, PeriodMonth = Meter.CurrentMonth(), Requests = requests, InputTokens = inputTokens, OutputTokens = outputTokens };
        Db.AiUsageCounters.Add(row);
        await Db.SaveChangesAsync();
        return row;
    }

    public async Task<AiUsageCounter?> UsageAsync()
    {
        Db.ChangeTracker.Clear();
        return await Db.AiUsageCounters.AsNoTracking().SingleOrDefaultAsync(u => u.CompanyId == CompanyId);
    }

    /// <summary>A fully available world: company on, default Text connection with a decryptable key.</summary>
    public async Task<AiProviderConnection> ReadyAsync(int? requestCap = null, long? tokenCap = null)
    {
        await EnableCompanyAsync(requestCap, tokenCap);
        return await AddConnectionAsync();
    }

    public void Dispose() { Db.Dispose(); Cache.Dispose(); }
}
