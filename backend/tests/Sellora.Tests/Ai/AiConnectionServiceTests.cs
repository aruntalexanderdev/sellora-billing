using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class AiConnectionServiceTests
{
    private const string Key = "sk-live-TOPSECRET-ABCDEFGH1234";

    private static UpsertAiConnectionInput Input(
        string name = "Primary", AiProviderType type = AiProviderType.OpenAi, AiCapability capability = AiCapability.Text, string? endpoint = null,
        string? key = Key, bool enabled = true, bool isDefault = true, uint? version = null, int timeout = 15, int concurrent = 4) =>
        new(name, type, capability, endpoint, "gpt-test", key, timeout, concurrent, enabled, isDefault, version);

    private static Task<AiProviderConnection> CreateAsync(AiWorld w, UpsertAiConnectionInput input) => w.Connections().CreateAsync(input, w.ActorId, "corr-1");

    private static async Task<List<PlatformAuditEvent>> AuditAsync(AiWorld w) =>
        await w.Db.PlatformAuditEvents.AsNoTracking().OrderBy(e => e.OccurredAt).ToListAsync();

    // ---- the key never leaks ----

    [Fact]
    public async Task Create_KeyIsStoredProtected_NotAsPlaintext()
    {
        using var w = new AiWorld();

        var c = await CreateAsync(w, Input());

        Assert.NotNull(c.ApiKeyProtected);
        Assert.DoesNotContain("TOPSECRET", c.ApiKeyProtected);
        Assert.True(w.Protector.TryUnprotect(c.ApiKeyProtected!, out var plain));
        Assert.Equal(Key, plain);
    }

    [Fact]
    public async Task Create_KeyNeverAppearsInAnyPlatformAuditBeforeOrAfter()
    {
        using var w = new AiWorld();

        await CreateAsync(w, Input());
        await CreateAsync(w, Input("Second", isDefault: false, key: Key + "-2"));

        var events = await AuditAsync(w);
        Assert.NotEmpty(events);
        foreach (var e in events)
        {
            Assert.DoesNotContain("TOPSECRET", e.Before ?? "");
            Assert.DoesNotContain("TOPSECRET", e.After ?? "");
            Assert.DoesNotContain("ABCDEFGH", e.After ?? "");
            Assert.DoesNotContain("1234\"", e.After ?? "");      // not even the hint
            Assert.DoesNotContain("apiKeyProtected", e.After ?? "", StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("\"apiKeyChanged\":true", events.First(e => e.Action == PlatformAuditActions.AiConnectionCreated).After);
    }

    [Fact]
    public async Task Update_KeyNeverAppearsInAuditBeforeOrAfter_AndOnlyTheChangeFlagIsRecorded()
    {
        using var w = new AiWorld();
        var created = await CreateAsync(w, Input());

        await w.Connections().UpdateAsync(created.Id, Input(key: "sk-new-NEWSECRET-ZZZZ9999"), w.ActorId, "corr-2");

        var update = (await AuditAsync(w)).Single(e => e.Action == PlatformAuditActions.AiConnectionUpdated);
        Assert.DoesNotContain("TOPSECRET", update.Before + update.After);
        Assert.DoesNotContain("NEWSECRET", update.Before + update.After);
        Assert.Contains("\"apiKeyChanged\":false", update.Before);
        Assert.Contains("\"apiKeyChanged\":true", update.After);
    }

    [Fact]
    public async Task Test_AuditAndStoredErrorNeverContainTheKey()
    {
        using var w = new AiWorld();
        var created = await CreateAsync(w, Input());
        w.Chat.ScriptThrow(new HttpRequestException("Invalid key " + Key, null, System.Net.HttpStatusCode.Unauthorized));

        var result = await w.Connections().TestAsync(created.Id, w.ActorId, "corr-3");

        Assert.False(result!.Ok);
        Assert.DoesNotContain("TOPSECRET", result.Error);
        Assert.StartsWith("HTTP 401", result.Error);
        var audit = (await AuditAsync(w)).Single(e => e.Action == PlatformAuditActions.AiConnectionTested);
        Assert.DoesNotContain("TOPSECRET", audit.Before + audit.After);
        w.Db.ChangeTracker.Clear();
        var stored = await w.Db.AiProviderConnections.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("TOPSECRET", stored.LastError);
        Assert.Equal("Failed", stored.LastTestResult);
    }

    [Fact]
    public void ConnectionDto_HasNoMemberThatCouldCarryTheKey()
    {
        var names = typeof(AiConnectionDto).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(names, n => n.Contains("Key", StringComparison.OrdinalIgnoreCase) && n is not ("HasApiKey" or "ApiKeyHint"));
        Assert.Contains("HasApiKey", names);
        Assert.Contains("ApiKeyHint", names);
    }

    [Fact]
    public async Task ConnectionDto_SerialisedFromAStoredConnection_ContainsNoKeyAndNoCiphertext()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());
        var dto = new AiConnectionDto(
            c.Id, c.Name, c.ProviderType, c.Capability, c.EndpointUrl, c.ModelName, !string.IsNullOrEmpty(c.ApiKeyProtected), c.ApiKeyHint,
            c.TimeoutSeconds, c.MaxConcurrentRequests, c.IsEnabled, c.IsDefault, c.LastTestedAt, c.LastTestResult, c.LastLatencyMs, c.LastError, c.LastErrorAt,
            c.CreatedAt, c.UpdatedAt, c.Version);

        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain("TOPSECRET", json);
        Assert.DoesNotContain(c.ApiKeyProtected!, json);
        Assert.Contains("\"hasApiKey\":true", json);
        Assert.Contains("\"apiKeyHint\":\"1234\"", json);
    }

    // ---- hint ----

    [Theory]
    [InlineData("sk-12345678", "5678")]
    [InlineData("12345678", "5678")]      // exactly 8 characters: hint kept
    public async Task Create_KeyOfEightOrMoreCharacters_KeepsTheLastFourAsHint(string key, string hint)
    {
        using var w = new AiWorld();

        Assert.Equal(hint, (await CreateAsync(w, Input(key: key))).ApiKeyHint);
    }

    [Theory]
    [InlineData("1234567")]       // 7
    [InlineData("abc")]
    [InlineData("x")]
    public async Task Create_KeyShorterThanEightCharacters_HasNoHint(string key)
    {
        using var w = new AiWorld();

        var c = await CreateAsync(w, Input(key: key));

        Assert.Null(c.ApiKeyHint);
        Assert.True(w.Protector.TryUnprotect(c.ApiKeyProtected!, out var plain));
        Assert.Equal(key, plain);   // still stored (protected) and usable
    }

    [Fact]
    public async Task Create_KeyIsTrimmedBeforeProtecting()
    {
        using var w = new AiWorld();

        var c = await CreateAsync(w, Input(key: "  " + Key + "  "));

        Assert.True(w.Protector.TryUnprotect(c.ApiKeyProtected!, out var plain));
        Assert.Equal(Key, plain);
        Assert.Equal("1234", c.ApiKeyHint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_BlankKey_Throws400OnApiKey(string? key)
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(key: key)));

        Assert.Equal("apiKey", ex.Field);
    }

    [Fact]
    public async Task Update_NewKey_ReplacesTheKeyAndTheHint()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());

        var updated = await w.Connections().UpdateAsync(c.Id, Input(key: "sk-another-WXYZ6789"), w.ActorId, null);

        Assert.Equal("6789", updated!.ApiKeyHint);
        Assert.True(w.Protector.TryUnprotect(updated.ApiKeyProtected!, out var plain));
        Assert.Equal("sk-another-WXYZ6789", plain);
    }

    [Fact]
    public async Task Update_NewShortKey_ClearsTheOldHint()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());

        var updated = await w.Connections().UpdateAsync(c.Id, Input(key: "short"), w.ActorId, null);

        Assert.Null(updated!.ApiKeyHint);   // a stale hint of the previous key must not survive
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Update_BlankKey_KeepsTheStoredKeyAndHint(string? blank)
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());
        var protectedBefore = c.ApiKeyProtected;

        var updated = await w.Connections().UpdateAsync(c.Id, Input(name: "Renamed", key: blank), w.ActorId, null);

        Assert.Equal("Renamed", updated!.Name);
        Assert.Equal(protectedBefore, updated.ApiKeyProtected);
        Assert.Equal("1234", updated.ApiKeyHint);
        Assert.True(w.Protector.TryUnprotect(updated.ApiKeyProtected!, out var plain));
        Assert.Equal(Key, plain);
    }

    [Fact]
    public async Task Update_UnknownId_ReturnsNull()
    {
        using var w = new AiWorld();

        Assert.Null(await w.Connections().UpdateAsync(Guid.NewGuid(), Input(), w.ActorId, null));
    }

    // ---- default handling ----

    [Fact]
    public async Task Create_NewDefault_ClearsThePreviousDefaultOfTheSameCapability()
    {
        using var w = new AiWorld();
        var first = await CreateAsync(w, Input("First"));

        var second = await CreateAsync(w, Input("Second", type: AiProviderType.Gemini));

        w.Db.ChangeTracker.Clear();
        var rows = await w.Db.AiProviderConnections.AsNoTracking().ToListAsync();
        Assert.False(rows.Single(r => r.Id == first.Id).IsDefault);
        Assert.True(rows.Single(r => r.Id == second.Id).IsDefault);
        Assert.Equal(1, rows.Count(r => r.IsDefault && r.IsEnabled));
    }

    [Fact]
    public async Task Update_MakeDefault_ClearsThePreviousDefault()
    {
        using var w = new AiWorld();
        var first = await CreateAsync(w, Input("First"));
        var second = await CreateAsync(w, Input("Second", isDefault: false));

        await w.Connections().UpdateAsync(second.Id, Input("Second", isDefault: true), w.ActorId, null);

        w.Db.ChangeTracker.Clear();
        var rows = await w.Db.AiProviderConnections.AsNoTracking().ToListAsync();
        Assert.False(rows.Single(r => r.Id == first.Id).IsDefault);
        Assert.True(rows.Single(r => r.Id == second.Id).IsDefault);
    }

    [Fact]
    public async Task Create_NonDefault_LeavesTheExistingDefaultAlone()
    {
        using var w = new AiWorld();
        var first = await CreateAsync(w, Input("First"));

        await CreateAsync(w, Input("Second", isDefault: false));

        w.Db.ChangeTracker.Clear();
        Assert.True((await w.Db.AiProviderConnections.AsNoTracking().SingleAsync(c => c.Id == first.Id)).IsDefault);
    }

    [Fact]
    public async Task Create_DefaultThatIsNotEnabled_Throws400OnIsDefault()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(enabled: false, isDefault: true)));

        Assert.Equal("isDefault", ex.Field);
    }

    [Fact]
    public async Task Create_DefaultChange_IsAuditedSeparately()
    {
        using var w = new AiWorld();

        await CreateAsync(w, Input());

        var actions = (await AuditAsync(w)).Select(e => e.Action).ToList();
        Assert.Contains(PlatformAuditActions.AiConnectionCreated, actions);
        Assert.Contains(PlatformAuditActions.AiConnectionDefaultChanged, actions);
    }

    [Fact]
    public async Task Save_EvictsTheCachedClient()
    {
        using var w = new AiWorld();

        var c = await CreateAsync(w, Input());
        await w.Connections().UpdateAsync(c.Id, Input(), w.ActorId, null);

        Assert.Equal([c.Id, c.Id], w.Factory.Evicted);
    }

    // ---- phase 1: capability rules ----

    [Theory]
    [InlineData(AiProviderType.OpenAi)]
    [InlineData(AiProviderType.Gemini)]
    [InlineData(AiProviderType.AzureOpenAi)]
    public async Task Create_SpeechCapability_IsRejectedInPhase1(AiProviderType type)
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            CreateAsync(w, Input(type: type, capability: AiCapability.Speech, endpoint: type == AiProviderType.AzureOpenAi ? "https://r.openai.azure.com" : null)));

        Assert.Equal("capability", ex.Field);
        Assert.Contains("not available yet", ex.Message);
    }

    [Fact]
    public async Task Create_AnthropicWithSpeech_IsInvalidWithTheNoSpeechApiReason()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(type: AiProviderType.Anthropic, capability: AiCapability.Speech)));

        Assert.Equal("capability", ex.Field);
        Assert.Contains("Anthropic has no speech-to-text API", ex.Message);
    }

    [Fact]
    public async Task Update_SpeechCapability_IsRejectedInPhase1()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Connections().UpdateAsync(c.Id, Input(capability: AiCapability.Speech), w.ActorId, null));

        Assert.Equal("capability", ex.Field);
    }

    [Fact]
    public async Task Create_AnthropicText_IsAccepted()
    {
        using var w = new AiWorld();

        Assert.Equal(AiProviderType.Anthropic, (await CreateAsync(w, Input(type: AiProviderType.Anthropic))).ProviderType);
    }

    // ---- endpoint rules reach the field error ----

    [Fact]
    public async Task Create_FixedProviderWithEndpoint_Throws400OnEndpointUrl()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(endpoint: "https://api.openai.com/v1")));

        Assert.Equal("endpointUrl", ex.Field);
    }

    [Fact]
    public async Task Create_AzureWithHttpEndpoint_Throws400OnEndpointUrl()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(type: AiProviderType.AzureOpenAi, endpoint: "http://r.openai.azure.com")));

        Assert.Equal("endpointUrl", ex.Field);
    }

    [Fact]
    public async Task Create_CompatibleWithoutAllowCustomEndpoints_Throws400OnEndpointUrl()
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(type: AiProviderType.OpenAiCompatible, endpoint: "https://llm.example.com/v1")));

        Assert.Equal("endpointUrl", ex.Field);
    }

    [Fact]
    public async Task Create_AzureEndpoint_IsStoredNormalisedAndFixedProvidersStoreNone()
    {
        using var w = new AiWorld();

        var azure = await CreateAsync(w, Input("Az", AiProviderType.AzureOpenAi, endpoint: "https://r.openai.azure.com", isDefault: false));
        var openAi = await CreateAsync(w, Input("Oa", isDefault: false));

        Assert.Equal("https://r.openai.azure.com/openai/v1/", azure.EndpointUrl);
        Assert.Null(openAi.EndpointUrl);
    }

    // ---- other validation ----

    [Fact]
    public async Task Create_DuplicateNameIgnoringCase_Throws400OnName()
    {
        using var w = new AiWorld();
        await CreateAsync(w, Input("Primary"));

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input("primary", isDefault: false)));

        Assert.Equal("name", ex.Field);
    }

    [Theory]
    [InlineData(4, 4, "timeoutSeconds")]
    [InlineData(61, 4, "timeoutSeconds")]
    [InlineData(15, 0, "maxConcurrentRequests")]
    [InlineData(15, 51, "maxConcurrentRequests")]
    public async Task Create_OutOfRangeLimits_Throw400OnTheField(int timeout, int concurrent, string field)
    {
        using var w = new AiWorld();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input(timeout: timeout, concurrent: concurrent)));

        Assert.Equal(field, ex.Field);
    }

    [Fact]
    public async Task Create_EmptyName_Throws400OnName()
    {
        using var w = new AiWorld();

        Assert.Equal("name", (await Assert.ThrowsAsync<DomainValidationException>(() => CreateAsync(w, Input("  ")))).Field);
    }

    // ---- read / status / test ----

    [Fact]
    public async Task Get_AndList_ReturnStoredConnections()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());

        Assert.Equal(c.Id, (await w.Connections().GetAsync(c.Id))!.Id);
        Assert.Single(await w.Connections().ListAsync());
        Assert.Null(await w.Connections().GetAsync(Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetStatus_ReportsTheKillSwitchCustomEndpointsAndKeyRing(bool keyRingProtected)
    {
        using var w = new AiWorld();
        w.Options.CurrentValue.AllowCustomEndpoints = true;
        w.Options.CurrentValue.Enabled = false;

        var status = w.Connections(keyRingProtected).GetStatus();

        Assert.Equal(new AiPlatformStatus(false, true, keyRingProtected), status);
    }

    [Fact]
    public async Task Test_Success_StoresResultAndClearsTheLastError()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());
        w.Chat.ScriptThrow(new InvalidOperationException("x")).Script("pong");
        await w.Connections().TestAsync(c.Id, w.ActorId, null);

        var ok = await w.Connections().TestAsync(c.Id, w.ActorId, null);

        Assert.True(ok!.Ok);
        Assert.Null(ok.Error);
        w.Db.ChangeTracker.Clear();
        var stored = await w.Db.AiProviderConnections.AsNoTracking().SingleAsync();
        Assert.Equal("Success", stored.LastTestResult);
        Assert.Null(stored.LastError);
    }

    [Fact]
    public async Task Test_UnknownConnection_ReturnsNull()
    {
        using var w = new AiWorld();

        Assert.Null(await w.Connections().TestAsync(Guid.NewGuid(), w.ActorId, null));
    }

    [Fact]
    public async Task Create_UsesEphemeralDataProtection_ACiphertextFromAnotherRingCannotBeRead()
    {
        using var w = new AiWorld();
        var c = await CreateAsync(w, Input());
        var otherRing = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());

        Assert.False(otherRing.TryUnprotect(c.ApiKeyProtected!, out var plain));
        Assert.Equal(string.Empty, plain);
    }
}
