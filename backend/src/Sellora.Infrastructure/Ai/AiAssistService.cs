using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Ai;

/// <summary>Per-connection, per-instance concurrency gate (<c>MaxConcurrentRequests</c>). Singleton; re-created when the limit changes.</summary>
public sealed class AiConcurrencyGate
{
    private readonly ConcurrentDictionary<Guid, (int Limit, SemaphoreSlim Gate)> _gates = new();

    public SemaphoreSlim For(Guid connectionId, int limit)
    {
        while (true)
        {
            if (_gates.TryGetValue(connectionId, out var cur))
            {
                if (cur.Limit == limit) return cur.Gate;
                if (_gates.TryUpdate(connectionId, (limit, new SemaphoreSlim(limit, limit)), cur)) return _gates[connectionId].Gate;
                continue;
            }
            if (_gates.TryAdd(connectionId, (limit, new SemaphoreSlim(limit, limit)))) return _gates[connectionId].Gate;
        }
    }
}

/// <summary>
/// AI text assist. Order (spec): validate, kill switch, company switch, connection + key, cap reservation, concurrency gate (2 s), call under the
/// connection timeout, post-process, add tokens. BR4: the prompt, input, output and the provider's exception message are never logged; one structured
/// log line per request carries provider, model, mode, lengths, tokens, duration and outcome.
/// </summary>
public sealed class AiAssistService(
    SelloraDbContext db, IMemoryCache cache, IOptionsMonitor<AiOptions> options, IAiClientFactory clients, ISecretProtector protector, AiUsageMeter meter,
    AiConcurrencyGate gates, TimeProvider clock, ILogger<AiAssistService> logger) : IAiAssistService
{
    private static readonly string[] Languages = ["en", "ml"];
    private static readonly string[] SourceLanguages = ["en", "ml", "ml-Latn"];
    private static readonly TimeSpan GateWait = TimeSpan.FromSeconds(2);

    public async Task<AiCapabilities> GetCapabilitiesAsync(bool userHasAssistPermission, CancellationToken ct = default)
    {
        var opts = options.CurrentValue;
        var modes = Enum.GetValues<AiAssistMode>();
        AiCapabilities Off(string reason, AiVoiceMode voice = AiVoiceMode.Off) => new(false, voice, Languages, modes, opts.MaxInputLength, reason);

        try
        {
            if (!opts.Enabled) return Off(AiUnavailableReasons.DeploymentDisabled);
            var companyId = db.CompanyContext.CompanyId;
            if (companyId is not { } company) return Off(AiUnavailableReasons.CompanyDisabled);

            var sw = await AiCompanySwitch.ReadAsync(db, cache, company, ct);
            if (!sw.IsEnabled) return Off(AiUnavailableReasons.CompanyDisabled);

            var connection = await AiConnectionLookup.DefaultTextAsync(db, ct);
            if (connection is null || !HasDecryptableKey(connection)) return Off(AiUnavailableReasons.NotConfigured, sw.VoiceMode);
            if (!userHasAssistPermission) return Off(AiUnavailableReasons.NoPermission, sw.VoiceMode);

            if (sw.MonthlyRequestCap is not null || sw.MonthlyTokenCap is not null)
            {
                var (requests, tokens) = await meter.GetMonthAsync(company, ct);
                if ((sw.MonthlyRequestCap is { } rc && requests >= rc) || (sw.MonthlyTokenCap is { } tc && tokens >= tc))
                    return Off(AiUnavailableReasons.MonthlyCapReached, sw.VoiceMode);
            }
            return new AiCapabilities(true, sw.VoiceMode, Languages, modes, opts.MaxInputLength, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fails closed (BR3, D6): a database or key problem never breaks the form.
            logger.LogWarning(ex, "AI capabilities check failed; reporting AI as unavailable.");
            return Off(AiUnavailableReasons.NotConfigured);
        }
    }

    public async Task<AiImproveResult> ImproveAsync(AiImproveInput input, CancellationToken ct = default)
    {
        var opts = options.CurrentValue;
        var text = Validate(input, opts);

        // 2. kill switch, 3. company switch
        if (!opts.Enabled) throw new AiUnavailableException(AiErrorCodes.Disabled, "AI assist is switched off on this deployment.");
        var companyId = db.CompanyContext.RequireCompanyId();
        var row = await db.CompanyAiSettings.AsNoTracking().Where(s => s.CompanyId == companyId)
            .Select(s => new AiCompanySwitch(s.IsEnabled, s.VoiceMode, s.MonthlyRequestCap, s.MonthlyTokenCap)).SingleOrDefaultAsync(ct) ?? AiCompanySwitch.Off;
        if (!row.IsEnabled) throw new AiUnavailableException(AiErrorCodes.Disabled, "AI assist is switched off for this company.");

        // 4. connection + key
        var connection = await AiConnectionLookup.DefaultTextAsync(db, ct)
            ?? throw new AiUnavailableException(AiErrorCodes.NotConfigured, "AI assist is not configured.");
        var client = clients.GetClient(connection);

        // 5. atomic cap reservation (counts even when the provider then fails)
        var month = meter.CurrentMonth(); // the reserved month: later add/release calls use it even when the call crosses midnight UTC
        if (!await meter.TryReserveAsync(companyId, row.MonthlyRequestCap, row.MonthlyTokenCap, ct, month))
        {
            LogOutcome(connection, input.Mode, text.Length, 0, 0, 0, TimeSpan.Zero, AiErrorCodes.MonthlyCapReached);
            throw new AiQuotaExceededException();
        }

        // 6. concurrency gate
        var gate = gates.For(connection.Id, connection.MaxConcurrentRequests);
        bool entered;
        try
        {
            entered = await gate.WaitAsync(GateWait, ct);
        }
        catch (OperationCanceledException)
        {
            await ReleaseQuietlyAsync(companyId, month); // the user aborted while waiting: the call never reached the provider
            LogOutcome(connection, input.Mode, text.Length, 0, 0, 0, TimeSpan.Zero, "cancelled");
            throw;
        }
        if (!entered)
        {
            await ReleaseQuietlyAsync(companyId, month); // never reached the provider: give the reservation back
            LogOutcome(connection, input.Mode, text.Length, 0, 0, 0, TimeSpan.Zero, AiErrorCodes.Busy);
            throw new AiUnavailableException(AiErrorCodes.Busy, "AI assist is busy. Try again shortly.");
        }

        var watch = Stopwatch.StartNew();
        string outcome = "error";
        long inTokens = 0, outTokens = 0;
        int outLength = 0;
        try
        {
            // 7. call under the connection timeout
            ChatResponse response;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 1, 120)));
            try
            {
                response = await client.GetResponseAsync(
                    [
                        new ChatMessage(ChatRole.System, AiPrompts.System(input.Mode, input.MaxLength)),
                        new ChatMessage(ChatRole.User, AiPrompts.User(text)),
                    ],
                    new ChatOptions { Temperature = AiPrompts.Temperature, MaxOutputTokens = MaxOutputTokens(text.Length, input.MaxLength) },
                    timeout.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                outcome = "cancelled";
                throw;
            }
            catch (OperationCanceledException)
            {
                outcome = AiErrorCodes.Timeout;
                await FailAsync(connection, companyId, month, "The provider did not answer in time.");
                throw new AiUnavailableException(AiErrorCodes.Timeout, "AI assist did not answer in time.");
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                // The user aborted and the SDK surfaced it as a non-cancellation exception: not a provider fault, so no failure and no LastError.
                outcome = "cancelled";
                throw new OperationCanceledException(ct);
            }
            catch (Exception ex)
            {
                outcome = AiErrorCodes.ProviderError;
                await FailAsync(connection, companyId, month, AiProviderErrors.Describe(ex));
                throw new AiUnavailableException(AiErrorCodes.ProviderError, "AI assist is currently unavailable.");
            }

            inTokens = response.Usage?.InputTokenCount ?? 0;
            outTokens = response.Usage?.OutputTokenCount ?? 0;

            // 8. post-process
            var suggestion = Clean(response.Text);
            outLength = suggestion.Length;
            if (suggestion.Length == 0)
            {
                outcome = AiErrorCodes.ProviderError;
                await FailAsync(connection, companyId, month, "The provider returned an empty answer.", inTokens, outTokens);
                throw new AiUnavailableException(AiErrorCodes.ProviderError, "AI assist is currently unavailable.");
            }

            var warnings = new List<string>();
            if (!NumberPreservation.Matches(text, suggestion)) warnings.Add(AiWarnings.NumbersChanged);
            if (input.MaxLength is > 0 && suggestion.Length > input.MaxLength) warnings.Add(AiWarnings.ExceedsMaxLength);

            // 9. add tokens
            try
            {
                await meter.AddResultAsync(companyId, inTokens, outTokens, failed: false, CancellationToken.None, month);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Usage accounting must not cost the user a suggestion the provider already produced (D6).
                logger.LogWarning("Could not record AI usage ({ExceptionType}).", ex.GetType().Name);
            }
            outcome = "ok";
            return new AiImproveResult(suggestion, !string.Equals(suggestion, text, StringComparison.Ordinal), warnings, DetectLanguage(input, text));
        }
        finally
        {
            gate.Release();
            watch.Stop();
            LogOutcome(connection, input.Mode, text.Length, outLength, inTokens, outTokens, watch.Elapsed, outcome);
        }
    }

    private bool HasDecryptableKey(AiProviderConnection c) =>
        !string.IsNullOrEmpty(c.ApiKeyProtected) && protector.TryUnprotect(c.ApiKeyProtected, out var key) && key.Length > 0;

    private async Task ReleaseQuietlyAsync(Guid companyId, DateOnly month)
    {
        try { await meter.ReleaseAsync(companyId, CancellationToken.None, month); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not release an AI reservation ({ExceptionType}).", ex.GetType().Name);
        }
    }

    private async Task FailAsync(AiProviderConnection connection, Guid companyId, DateOnly month, string error, long inTokens = 0, long outTokens = 0)
    {
        try
        {
            await meter.AddResultAsync(companyId, inTokens, outTokens, failed: true, CancellationToken.None, month);
            await RecordLastErrorAsync(connection.Id, error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not record an AI failure ({ExceptionType}).", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Stores the sanitised last error on the connection (throttled: a repeat of the same error within 5 minutes is not written). Relational providers write
    /// with ExecuteUpdate and no tracked entity, so a stale in-memory Version can never make this write fail; the client cache is keyed on the config
    /// fields, not on Version, so the xmin bump of this UPDATE does not rebuild the client.
    /// </summary>
    private async Task RecordLastErrorAsync(Guid connectionId, string error)
    {
        var now = clock.GetUtcNow();
        var sanitized = AiProviderErrors.Sanitize(error);
        var current = await db.AiProviderConnections.AsNoTracking().Where(c => c.Id == connectionId)
            .Select(c => new { c.LastError, c.LastErrorAt }).SingleOrDefaultAsync();
        if (current is null) return;
        if (current.LastError == sanitized && current.LastErrorAt is { } at && now - at < TimeSpan.FromMinutes(5)) return;

        if (db.Database.IsRelational())
        {
            await db.AiProviderConnections.Where(c => c.Id == connectionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastError, sanitized).SetProperty(c => c.LastErrorAt, now));
            return;
        }
        var tracked = await db.AiProviderConnections.SingleOrDefaultAsync(c => c.Id == connectionId);
        if (tracked is null) return;
        tracked.LastError = sanitized;
        tracked.LastErrorAt = now;
        await db.SaveChangesAsync();
    }

    private static string Validate(AiImproveInput input, AiOptions opts)
    {
        var text = (input.Text ?? string.Empty).Trim();
        if (text.Length == 0) throw new DomainValidationException("text", "Enter some text first.");
        var max = opts.MaxInputLength;
        if (text.Length > max) throw new DomainValidationException("text", $"The text must be at most {max} characters for AI assist.");
        if (!Enum.IsDefined(input.Mode)) throw new DomainValidationException("mode", "Choose a valid AI assist mode.");
        if (input.SourceLanguage is { Length: > 0 } lang && !SourceLanguages.Contains(lang, StringComparer.Ordinal))
            throw new DomainValidationException("sourceLanguage", "The source language must be en, ml or ml-Latn.");
        if (input.MaxLength is <= 0) throw new DomainValidationException("maxLength", "The maximum length must be greater than zero.");
        return text;
    }

    private static int MaxOutputTokens(int inputLength, int? maxLength) =>
        Math.Clamp(Math.Max(inputLength, maxLength ?? 0) * 2 + 64, 128, 2048);

    /// <summary>Trims and removes a <c>&lt;text&gt;</c> wrapper the model may echo.</summary>
    private static string Clean(string? raw)
    {
        var s = (raw ?? string.Empty).Trim();
        if (s.StartsWith("<text>", StringComparison.OrdinalIgnoreCase) && s.EndsWith("</text>", StringComparison.OrdinalIgnoreCase))
            s = s[6..^7].Trim();
        return s;
    }

    private static string? DetectLanguage(AiImproveInput input, string text)
    {
        if (input.SourceLanguage is { Length: > 0 } given) return given;
        if (text.Any(ch => ch is >= 'ഀ' and <= 'ൿ')) return "ml";
        return input.Mode == AiAssistMode.CorrectEnglish ? "en" : null;
    }

    private void LogOutcome(AiProviderConnection c, AiAssistMode mode, int inLength, int outLength, long inTokens, long outTokens, TimeSpan duration, string outcome) =>
        logger.LogInformation(
            "AI improve {Outcome}: provider {Provider}, model {Model}, mode {Mode}, input {InputLength} chars, output {OutputLength} chars, tokens {InputTokens}/{OutputTokens}, {DurationMs} ms",
            outcome, c.ProviderType, c.ModelName, mode, inLength, outLength, inTokens, outTokens, (long)duration.TotalMilliseconds);
}
