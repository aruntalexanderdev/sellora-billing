using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

public class AiAssistServiceTests
{
    private static AiImproveInput Input(string text = "pls fix this 500 rupees", AiAssistMode mode = AiAssistMode.CorrectEnglish, int? maxLength = null) => new(text, mode, null, maxLength);

    // ---- capabilities: every unavailableReason ----

    [Fact]
    public async Task GetCapabilities_FullyConfigured_TextAssistIsTrueWithNoReason()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var c = await w.Assist().GetCapabilitiesAsync(true);

        Assert.True(c.TextAssist);
        Assert.Null(c.UnavailableReason);
        Assert.Equal(["en", "ml"], c.Languages);
        Assert.Equal(1000, c.MaxInputLength);
        Assert.Equal(Enum.GetValues<AiAssistMode>(), c.Modes);
    }

    [Fact]
    public async Task GetCapabilities_KillSwitchOff_ReportsDeploymentDisabled()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Options.CurrentValue.Enabled = false;

        var c = await w.Assist().GetCapabilitiesAsync(true);

        Assert.False(c.TextAssist);
        Assert.Equal(AiUnavailableReasons.DeploymentDisabled, c.UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_CompanyHasNoSettingsRow_ReportsCompanyDisabled()
    {
        using var w = new AiWorld();
        await w.AddConnectionAsync();

        var c = await w.Assist().GetCapabilitiesAsync(true);

        Assert.False(c.TextAssist);
        Assert.Equal(AiUnavailableReasons.CompanyDisabled, c.UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_CompanySwitchedOff_ReportsCompanyDisabled()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync(enabled: false);
        await w.AddConnectionAsync();

        Assert.Equal(AiUnavailableReasons.CompanyDisabled, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_NoDefaultTextConnection_ReportsNotConfigured()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync();

        Assert.Equal(AiUnavailableReasons.NotConfigured, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_DefaultConnectionDisabled_ReportsNotConfigured()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync();
        await w.AddConnectionAsync(enabled: false, isDefault: false);

        Assert.Equal(AiUnavailableReasons.NotConfigured, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_KeyCannotBeDecrypted_ReportsNotConfigured()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync();
        var foreignKey = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()).Protect("sk-from-a-lost-key-ring");
        await w.AddConnectionAsync(protectedKey: foreignKey);

        Assert.Equal(AiUnavailableReasons.NotConfigured, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_ConnectionWithoutKey_ReportsNotConfigured()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync();
        await w.AddConnectionAsync(key: null);

        Assert.Equal(AiUnavailableReasons.NotConfigured, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_UserWithoutAssistPermission_ReportsNoPermission()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var c = await w.Assist().GetCapabilitiesAsync(false);

        Assert.False(c.TextAssist);
        Assert.Equal(AiUnavailableReasons.NoPermission, c.UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_RequestCapReached_ReportsMonthlyCapReached()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 5);
        await w.SeedUsageAsync(requests: 5);

        var c = await w.Assist().GetCapabilitiesAsync(true);

        Assert.False(c.TextAssist);
        Assert.Equal(AiUnavailableReasons.MonthlyCapReached, c.UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_TokenCapReached_ReportsMonthlyCapReached()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(tokenCap: 1000);
        await w.SeedUsageAsync(requests: 2, inputTokens: 600, outputTokens: 400);

        Assert.Equal(AiUnavailableReasons.MonthlyCapReached, (await w.Assist().GetCapabilitiesAsync(true)).UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_BelowCap_TextAssistIsTrue()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 5, tokenCap: 1000);
        await w.SeedUsageAsync(requests: 4, inputTokens: 100, outputTokens: 100);

        Assert.True((await w.Assist().GetCapabilitiesAsync(true)).TextAssist);
    }

    [Fact]
    public async Task GetCapabilities_UsageOfAnEarlierMonth_DoesNotCountTowardsTheCap()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 5);
        await w.SeedUsageAsync(requests: 5);
        w.Clock.Now = AiWorld.Now.AddMonths(1);   // 2027-01 (UTC): a fresh month row

        Assert.True((await w.Assist().GetCapabilitiesAsync(true)).TextAssist);
    }

    [Fact]
    public async Task GetCapabilities_DatabaseFails_FailsClosedWithoutThrowing()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var service = w.Assist();
        w.Db.Dispose();

        var c = await service.GetCapabilitiesAsync(true);

        Assert.False(c.TextAssist);
        Assert.NotNull(c.UnavailableReason);
    }

    [Fact]
    public async Task GetCapabilities_NeverCallsTheProvider()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        await w.Assist().GetCapabilitiesAsync(true);

        Assert.Equal(0, w.Chat.Calls);
    }

    // ---- improve: validation ----

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Improve_EmptyText_Throws400OnText(string text)
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Assist().ImproveAsync(Input(text)));

        Assert.Equal("text", ex.Field);
        Assert.Equal(0, w.Chat.Calls);
    }

    [Fact]
    public async Task Improve_TextLongerThanTheLimit_Throws400OnTextAndNeverCallsTheProvider()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Assist().ImproveAsync(Input(new string('a', 1001))));

        Assert.Equal("text", ex.Field);
        Assert.Equal(0, w.Chat.Calls);
        Assert.Null(await w.UsageAsync());   // validation happens before the cap reservation
    }

    [Fact]
    public async Task Improve_TextExactlyAtTheLimit_IsAccepted()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("fine");

        var result = await w.Assist().ImproveAsync(Input(new string('a', 1000)));

        Assert.Equal("fine", result.Suggestion);
    }

    [Fact]
    public async Task Improve_LimitComesFromOptions_NotFromAConstant()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Options.CurrentValue.MaxInputLength = 10;

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Assist().ImproveAsync(Input("12345678901")));

        Assert.Equal("text", ex.Field);
    }

    [Fact]
    public async Task Improve_UnknownMode_Throws400OnMode()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Assist().ImproveAsync(Input(mode: (AiAssistMode)99)));

        Assert.Equal("mode", ex.Field);
    }

    [Fact]
    public async Task Improve_UnknownSourceLanguage_Throws400OnSourceLanguage()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => w.Assist().ImproveAsync(Input() with { SourceLanguage = "fr" }));

        Assert.Equal("sourceLanguage", ex.Field);
    }

    // ---- improve: unavailable ----

    [Fact]
    public async Task Improve_KillSwitchOff_Throws503AiDisabled()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Options.CurrentValue.Enabled = false;

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.Disabled, ex.Code);
        Assert.Equal(0, w.Chat.Calls);
    }

    [Fact]
    public async Task Improve_CompanyDisabled_Throws503AiDisabled()
    {
        using var w = new AiWorld();
        await w.AddConnectionAsync();

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.Disabled, ex.Code);
        Assert.Equal(0, w.Chat.Calls);
        Assert.Null(await w.UsageAsync());
    }

    [Fact]
    public async Task Improve_NoConnection_Throws503AiNotConfigured()
    {
        using var w = new AiWorld();
        await w.EnableCompanyAsync();

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.NotConfigured, ex.Code);
    }

    // ---- improve: cap ----

    [Fact]
    public async Task Improve_RequestCapReached_ThrowsQuotaExceededWithoutCallingTheProvider()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 3);
        await w.SeedUsageAsync(requests: 3);

        var ex = await Assert.ThrowsAsync<AiQuotaExceededException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.MonthlyCapReached, ex.Code);
        Assert.Equal(0, w.Chat.Calls);
        Assert.Equal(3, (await w.UsageAsync())!.Requests);   // a refused request is not counted
    }

    [Fact]
    public async Task Improve_TokenCapReached_ThrowsQuotaExceededWithoutCallingTheProvider()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(tokenCap: 100);
        await w.SeedUsageAsync(requests: 1, inputTokens: 60, outputTokens: 40);

        await Assert.ThrowsAsync<AiQuotaExceededException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(0, w.Chat.Calls);
    }

    [Fact]
    public async Task Improve_LastRequestUnderTheCap_SucceedsAndTheNextOneIsRefused()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 2);
        w.Chat.Script("one").Script("two");
        var service = w.Assist();

        await service.ImproveAsync(Input("a"));
        await service.ImproveAsync(Input("b"));
        await Assert.ThrowsAsync<AiQuotaExceededException>(() => service.ImproveAsync(Input("c")));

        Assert.Equal(2, w.Chat.Calls);
        Assert.Equal(2, (await w.UsageAsync())!.Requests);
    }

    // ---- improve: provider outcomes ----

    [Fact]
    public async Task Improve_Success_ReturnsTheSuggestionAndAddsTheTokens()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Please fix this 500 rupees.", inputTokens: 40, outputTokens: 12);

        var result = await w.Assist().ImproveAsync(Input());

        Assert.Equal("Please fix this 500 rupees.", result.Suggestion);
        Assert.True(result.Changed);
        Assert.Empty(result.Warnings);
        var usage = (await w.UsageAsync())!;
        Assert.Equal((1, 0, 40L, 12L), (usage.Requests, usage.FailedRequests, usage.InputTokens, usage.OutputTokens));
    }

    [Fact]
    public async Task Improve_SendsOnlyTheFieldTextWrappedInTextTags_AtLowTemperature()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("ok 1");

        await w.Assist().ImproveAsync(Input("hello 1"));

        var user = w.Chat.Requests.Single().Last();
        Assert.Contains("<text>", user.Text);
        Assert.Contains("hello 1", user.Text);
        Assert.Equal(0.2f, w.Chat.Options.Single()!.Temperature);
    }

    [Fact]
    public async Task Improve_SuggestionEqualsTheInput_ChangedIsFalse()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("  Stock count matched.  ");

        var result = await w.Assist().ImproveAsync(Input("Stock count matched."));

        Assert.False(result.Changed);
        Assert.Equal("Stock count matched.", result.Suggestion);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task Improve_ModelEchoesTextTags_TheyAreStripped()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("<text>Damaged in transit.</text>");

        var result = await w.Assist().ImproveAsync(Input("damaged in transit"));

        Assert.Equal("Damaged in transit.", result.Suggestion);
    }

    [Fact]
    public async Task Improve_NumbersDifferFromTheInput_AddsNumbersChangedWarningButKeepsTheSuggestion()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Please fix this 5000 rupees");

        var result = await w.Assist().ImproveAsync(Input("pls fix this 500 rupees"));

        Assert.Contains(AiWarnings.NumbersChanged, result.Warnings);
        Assert.Equal("Please fix this 5000 rupees", result.Suggestion);   // never auto-fixed
    }

    [Fact]
    public async Task Improve_SuggestionLongerThanMaxLength_AddsExceedsMaxLengthWarning()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("A much longer suggestion than allowed");

        var result = await w.Assist().ImproveAsync(Input("short", maxLength: 10));

        Assert.Contains(AiWarnings.ExceedsMaxLength, result.Warnings);
        Assert.DoesNotContain(AiWarnings.NumbersChanged, result.Warnings);
    }

    [Fact]
    public async Task Improve_SuggestionWithinMaxLength_HasNoExceedsWarning()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Short.");

        Assert.Empty((await w.Assist().ImproveAsync(Input("short", maxLength: 10))).Warnings);
    }

    [Fact]
    public async Task Improve_MalayalamInput_DetectsMalayalam()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Goods damaged");

        var result = await w.Assist().ImproveAsync(Input("സാധനം കേടായി", AiAssistMode.TranslateToEnglish));

        Assert.Equal("ml", result.DetectedLanguage);
    }

    [Fact]
    public async Task Improve_ProviderTimeout_Throws503AiTimeoutAndRecordsAFailure()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var conn = await w.Db.AiProviderConnections.SingleAsync();
        conn.TimeoutSeconds = 1;                               // the smallest timeout the service accepts
        await w.Db.SaveChangesAsync();
        w.Chat.ScriptDelay(TimeSpan.FromSeconds(30));

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.Timeout, ex.Code);
        var usage = (await w.UsageAsync())!;
        Assert.Equal((1, 1), (usage.Requests, usage.FailedRequests));
        Assert.Equal(1, w.Chat.Calls);
    }

    [Fact]
    public async Task Improve_CallerCancels_PropagatesCancellationNotATimeout()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.ScriptDelay(TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.Assist().ImproveAsync(Input(), cts.Token));
    }

    [Fact]
    public async Task Improve_ProviderThrows_Throws503ProviderErrorWithASanitisedLastErrorAndNoKey()
    {
        using var w = new AiWorld();
        var conn = await w.ReadyAsync();
        // Provider messages can echo the key and the prompt: neither may reach LastError or the client.
        w.Chat.ScriptThrow(new HttpRequestException($"Incorrect API key provided: {AiWorld.ApiKey}. Input was: pls fix this 500 rupees", null, HttpStatusCode.Unauthorized));

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.ProviderError, ex.Code);
        Assert.DoesNotContain(AiWorld.ApiKey, ex.Message);
        w.Db.ChangeTracker.Clear();
        var stored = await w.Db.AiProviderConnections.AsNoTracking().SingleAsync(c => c.Id == conn.Id);
        Assert.StartsWith("HTTP 401", stored.LastError);
        Assert.DoesNotContain(AiWorld.ApiKey, stored.LastError!);
        Assert.DoesNotContain("SECRETKEY", stored.LastError!);
        Assert.DoesNotContain("500 rupees", stored.LastError!);
        Assert.NotNull(stored.LastErrorAt);
        Assert.Equal(1, (await w.UsageAsync())!.FailedRequests);
    }

    [Fact]
    public async Task Improve_ProviderExceptionWithoutStatus_LastErrorNamesOnlyTheCategory()
    {
        using var w = new AiWorld();
        var conn = await w.ReadyAsync();
        w.Chat.ScriptThrow(new InvalidOperationException("boom " + AiWorld.ApiKey));

        await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        w.Db.ChangeTracker.Clear();
        var stored = await w.Db.AiProviderConnections.AsNoTracking().SingleAsync(c => c.Id == conn.Id);
        Assert.DoesNotContain("boom", stored.LastError!);
        Assert.DoesNotContain("SECRETKEY", stored.LastError!);
    }

    [Fact]
    public async Task Improve_EmptyProviderAnswer_Throws503ProviderError()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("   ", inputTokens: 5, outputTokens: 0);

        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input()));

        Assert.Equal(AiErrorCodes.ProviderError, ex.Code);
        Assert.Equal(1, (await w.UsageAsync())!.FailedRequests);
    }

    [Fact]
    public async Task Improve_GateFull_Throws503BusyAndGivesTheReservationBack()
    {
        using var w = new AiWorld();
        var conn = await w.AddConnectionAsync(maxConcurrent: 1);
        await w.EnableCompanyAsync();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        w.Chat.ScriptHold(releaseFirst.Task, "slow").Script("never used");
        var gate = w.Gates.For(conn.Id, 1); // before the first call starts: the test must not share w.Db with it
        var first = Task.Run(() => w.Assist().ImproveAsync(Input("first")));
        for (var i = 0; i < 500 && gate.CurrentCount != 0; i++) await Task.Delay(20); // up to 10 s on a slow runner
        Assert.Equal(0, gate.CurrentCount);   // the first request holds the only slot

        // a separate context: one DbContext must not be used by two requests at once
        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(Input("second")));

        Assert.Equal(AiErrorCodes.Busy, ex.Code);
        releaseFirst.SetResult();
        Assert.Equal("slow", (await first).Suggestion);
        Assert.Equal(1, w.Chat.Calls);
    }

    [Fact]
    public async Task Improve_SuccessfulCall_ReleasesTheConcurrencySlot()
    {
        using var w = new AiWorld();
        var conn = await w.ReadyAsync();
        w.Chat.Script("one").Script("two");
        var service = w.Assist();

        await service.ImproveAsync(Input("a"));
        await service.ImproveAsync(Input("b"));

        Assert.Equal(conn.MaxConcurrentRequests, w.Gates.For(conn.Id, conn.MaxConcurrentRequests).CurrentCount);
    }
}
