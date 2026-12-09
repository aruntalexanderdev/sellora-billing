using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Ai;

/// <summary>
/// Platform AI connections (D11, D14). The API key is protected with Data Protection (purpose <c>Sellora.Ai.ProviderApiKey.v1</c>), only a hint (last 4
/// characters of keys of 8+ characters) is kept in clear, a blank key on update keeps the stored one, and the key is never returned, logged or audited.
/// One enabled default per capability: the old default is cleared first, in the same transaction (the partial unique index cannot be deferred).
/// </summary>
public sealed class AiConnectionService(
    SelloraDbContext db, ISecretProtector protector, IAiClientFactory clients, AiEndpointGuard guard, IOptionsMonitor<AiOptions> options,
    AiKeyRingInfo keyRing, TimeProvider clock) : IAiConnectionService
{
    public async Task<IReadOnlyList<AiProviderConnection>> ListAsync(CancellationToken ct = default) =>
        await db.AiProviderConnections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);

    public Task<AiProviderConnection?> GetAsync(Guid id, CancellationToken ct = default) =>
        db.AiProviderConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);

    public AiPlatformStatus GetStatus()
    {
        var o = options.CurrentValue;
        return new AiPlatformStatus(o.Enabled, o.AllowCustomEndpoints, keyRing.Protected);
    }

    public async Task<AiProviderConnection> CreateAsync(UpsertAiConnectionInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default)
    {
        var v = await ValidateAsync(input, null, ct);
        if (string.IsNullOrWhiteSpace(input.ApiKey)) throw new DomainValidationException("apiKey", "The API key is required.");

        await using var tx = await StockLocks.BeginAsync(db, ct);
        var now = clock.GetUtcNow();
        var entity = new AiProviderConnection
        {
            Id = Guid.NewGuid(), Name = v.Name, ModelName = v.Model, CreatedAt = now, UpdatedAt = now,
            CreatedByUserId = actorUserId, UpdatedByUserId = actorUserId,
        };
        Apply(entity, input, v);
        SetKey(entity, input.ApiKey!.Trim());
        if (input.IsDefault) await ClearOtherDefaultsAsync(input.Capability, entity.Id, ct);

        db.AiProviderConnections.Add(entity);
        PlatformAuditLog.Append(db, PlatformAuditActions.AiConnectionCreated, PlatformAuditTargets.AiProviderConnection, entity.Id, actorUserId, null,
            null, null, Snapshot(entity, apiKeyChanged: true), correlationId);
        if (input.IsDefault)
            PlatformAuditLog.Append(db, PlatformAuditActions.AiConnectionDefaultChanged, PlatformAuditTargets.AiProviderConnection, entity.Id, actorUserId, null,
                null, new { isDefault = false }, new { isDefault = true }, correlationId);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        clients.Evict(entity.Id);
        return entity;
    }

    public async Task<AiProviderConnection?> UpdateAsync(Guid id, UpsertAiConnectionInput input, Guid actorUserId, string? correlationId, CancellationToken ct = default)
    {
        var v = await ValidateAsync(input, id, ct);

        await using var tx = await StockLocks.BeginAsync(db, ct);
        var entity = await db.AiProviderConnections.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (entity is null) return null;
        if (input.Version is { } version) db.Entry(entity).Property(c => c.Version).OriginalValue = version;

        var keyChanged = !string.IsNullOrWhiteSpace(input.ApiKey);
        if (!keyChanged && string.IsNullOrEmpty(entity.ApiKeyProtected))
            throw new DomainValidationException("apiKey", "The API key is required.");
        // The old default is cleared and saved BEFORE this row is modified (one SaveChanges would not order the two updates).
        if (input.IsDefault) await ClearOtherDefaultsAsync(input.Capability, id, ct);

        var before = Snapshot(entity, apiKeyChanged: false);
        var wasDefault = entity.IsDefault && entity.IsEnabled;
        if (keyChanged) SetKey(entity, input.ApiKey!.Trim());
        Apply(entity, input, v);
        entity.UpdatedAt = clock.GetUtcNow();
        entity.UpdatedByUserId = actorUserId;

        var nowDefault = entity.IsDefault && entity.IsEnabled;
        PlatformAuditLog.Append(db, PlatformAuditActions.AiConnectionUpdated, PlatformAuditTargets.AiProviderConnection, id, actorUserId, null,
            null, before, Snapshot(entity, keyChanged), correlationId);
        if (wasDefault != nowDefault)
            PlatformAuditLog.Append(db, PlatformAuditActions.AiConnectionDefaultChanged, PlatformAuditTargets.AiProviderConnection, id, actorUserId, null,
                null, new { isDefault = wasDefault }, new { isDefault = nowDefault }, correlationId);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        clients.Evict(id);
        return entity;
    }

    public async Task<AiConnectionTestResult?> TestAsync(Guid id, Guid actorUserId, string? correlationId, CancellationToken ct = default)
    {
        var entity = await db.AiProviderConnections.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (entity is null) return null;

        var watch = Stopwatch.StartNew();
        string? error = null;
        try
        {
            var client = clients.GetClient(entity);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(entity.TimeoutSeconds, 1, 120)));
            var response = await client.GetResponseAsync(
                [new ChatMessage(ChatRole.System, AiPrompts.TestSystem), new ChatMessage(ChatRole.User, AiPrompts.TestUser)],
                new ChatOptions { Temperature = 0, MaxOutputTokens = 16 }, timeout.Token);
            if (string.IsNullOrWhiteSpace(response.Text)) error = "The provider returned an empty answer.";
        }
        catch (AiUnavailableException)
        {
            error = "The connection is not usable: the stored key cannot be read (enter the key again) or the endpoint is not allowed.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            error = AiProviderErrors.Describe(new TimeoutException());
        }
        catch (Exception ex)
        {
            error = AiProviderErrors.Describe(ex);
        }
        watch.Stop();
        var latency = (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue);

        var now = clock.GetUtcNow();
        var testResult = error is null ? "Success" : "Failed";
        var lastError = error is null ? null : AiProviderErrors.Sanitize(error);
        DateTimeOffset? lastErrorAt = error is null ? null : now;
        if (db.Database.IsRelational())
        {
            // ExecuteUpdate: the test result is a status write, not a configuration edit, and must not depend on (or advance) the tracked Version.
            await db.AiProviderConnections.Where(c => c.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.LastTestedAt, now).SetProperty(c => c.LastTestResult, testResult).SetProperty(c => c.LastLatencyMs, latency)
                .SetProperty(c => c.LastError, lastError).SetProperty(c => c.LastErrorAt, lastErrorAt), ct);
        }
        else
        {
            entity.LastTestedAt = now; entity.LastTestResult = testResult; entity.LastLatencyMs = latency;
            entity.LastError = lastError; entity.LastErrorAt = lastErrorAt;
        }
        PlatformAuditLog.Append(db, PlatformAuditActions.AiConnectionTested, PlatformAuditTargets.AiProviderConnection, id, actorUserId, null,
            null, null, new { ok = error is null, latencyMs = latency }, correlationId);
        await db.SaveChangesAsync(ct);
        return new AiConnectionTestResult(error is null, latency, lastError);
    }

    private sealed record Validated(string Name, string Model, string? Endpoint);

    private async Task<Validated> ValidateAsync(UpsertAiConnectionInput input, Guid? selfId, CancellationToken ct)
    {
        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length == 0) throw new DomainValidationException("name", "Enter a name.");
        if (name.Length > 100) throw new DomainValidationException("name", "The name must be at most 100 characters.");
        var lowered = name.ToLowerInvariant();
        if (await db.AiProviderConnections.AnyAsync(c => c.Id != selfId && c.Name.ToLower() == lowered, ct))
            throw new DomainValidationException("name", "A connection with this name already exists.");

        if (!Enum.IsDefined(input.ProviderType)) throw new DomainValidationException("providerType", "Choose a valid provider.");
        if (!Enum.IsDefined(input.Capability)) throw new DomainValidationException("capability", "Choose a valid capability.");
        if (input.Capability == AiCapability.Speech)
            throw new DomainValidationException("capability", input.ProviderType == AiProviderType.Anthropic
                ? "Anthropic has no speech-to-text API; speech connections are not available yet."
                : "Speech connections are not available yet.");

        var model = (input.ModelName ?? string.Empty).Trim();
        if (model.Length == 0) throw new DomainValidationException("modelName", "Enter the model (for Azure OpenAI: the deployment name).");
        if (model.Length > 100) throw new DomainValidationException("modelName", "The model name must be at most 100 characters.");
        if (input.TimeoutSeconds is < 5 or > 60) throw new DomainValidationException("timeoutSeconds", "The timeout must be between 5 and 60 seconds.");
        if (input.MaxConcurrentRequests is < 1 or > 50) throw new DomainValidationException("maxConcurrentRequests", "The concurrent request limit must be between 1 and 50.");
        if (input.IsDefault && !input.IsEnabled) throw new DomainValidationException("isDefault", "Only an enabled connection can be the default.");
        if (input.ApiKey is { Length: > 500 }) throw new DomainValidationException("apiKey", "The API key is too long.");

        var endpoint = guard.ResolveEndpoint(input.ProviderType, input.EndpointUrl, out var problem);
        if (endpoint is null) throw new DomainValidationException("endpointUrl", problem ?? "The endpoint is not allowed.");
        var stored = input.ProviderType is AiProviderType.AzureOpenAi or AiProviderType.OpenAiCompatible ? endpoint.ToString() : null;
        if (stored is { Length: > 500 }) throw new DomainValidationException("endpointUrl", "The endpoint URL must be at most 500 characters.");
        return new Validated(name, model, stored);
    }

    private static void Apply(AiProviderConnection e, UpsertAiConnectionInput input, Validated v)
    {
        e.Name = v.Name;
        e.ProviderType = input.ProviderType;
        e.Capability = input.Capability;
        e.EndpointUrl = v.Endpoint;
        e.ModelName = v.Model;
        e.TimeoutSeconds = input.TimeoutSeconds;
        e.MaxConcurrentRequests = input.MaxConcurrentRequests;
        e.IsEnabled = input.IsEnabled;
        e.IsDefault = input.IsDefault && input.IsEnabled;
    }

    private void SetKey(AiProviderConnection e, string key)
    {
        e.ApiKeyProtected = protector.Protect(key);
        e.ApiKeyHint = key.Length >= 8 ? key[^4..] : null;
    }

    /// <summary>Clears the old default of the capability and saves it before the new default is written.</summary>
    private async Task ClearOtherDefaultsAsync(AiCapability capability, Guid keepId, CancellationToken ct)
    {
        var others = await db.AiProviderConnections.Where(c => c.Capability == capability && c.IsDefault && c.Id != keepId).ToListAsync(ct);
        if (others.Count == 0) return;
        foreach (var other in others) { other.IsDefault = false; other.UpdatedAt = clock.GetUtcNow(); }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Audit/log snapshot: never the key, only <c>apiKeyChanged</c>.</summary>
    private static object Snapshot(AiProviderConnection e, bool apiKeyChanged) => new
    {
        name = e.Name, providerType = e.ProviderType.ToString(), capability = e.Capability.ToString(), endpointUrl = e.EndpointUrl, modelName = e.ModelName,
        timeoutSeconds = e.TimeoutSeconds, maxConcurrentRequests = e.MaxConcurrentRequests, isEnabled = e.IsEnabled, isDefault = e.IsDefault, apiKeyChanged,
    };
}
