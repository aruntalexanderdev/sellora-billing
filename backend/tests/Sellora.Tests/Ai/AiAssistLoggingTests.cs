using System.Net;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;

namespace Sellora.Tests.Ai;

/// <summary>BR4: prompts and outputs are never logged or stored. A capturing logger sees every message and structured state of every outcome.</summary>
public class AiAssistLoggingTests
{
    private const string InputMarker = "ZQXINPUTMARKER";
    private const string OutputMarker = "ZQXOUTPUTMARKER";

    private static void AssertNothingSensitiveLogged(AiWorld w, params string[] forbidden)
    {
        Assert.NotEmpty(w.Log.Entries);   // the one structured outcome line exists
        foreach (var entry in w.Log.Entries)
            foreach (var secret in forbidden)
            {
                Assert.DoesNotContain(secret, entry.Message);
                Assert.DoesNotContain(secret, entry.State);
                Assert.DoesNotContain(secret, entry.Exception);
            }
    }

    [Fact]
    public async Task Improve_Success_LogsNeitherInputNorOutputText()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script($"Cleaned {OutputMarker} 77", 10, 5);

        await w.Assist().ImproveAsync(new AiImproveInput($"messy {InputMarker} 77", AiAssistMode.CorrectEnglish));

        AssertNothingSensitiveLogged(w, InputMarker, OutputMarker, "messy", "Cleaned", AiWorld.ApiKey);
    }

    [Fact]
    public async Task Improve_Success_LogsOnlyProviderModelModeLengthsTokensDurationAndOutcome()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Fine.", 10, 5);

        await w.Assist().ImproveAsync(new AiImproveInput("fine", AiAssistMode.Shorter));

        var line = Assert.Single(w.Log.Entries);
        Assert.Contains("ok", line.Message);
        Assert.Contains("OpenAi", line.Message);
        Assert.Contains("gpt-test", line.Message);
        Assert.Contains("Shorter", line.Message);
        Assert.Contains("4 chars", line.Message);   // input length only
        Assert.Contains("10/5", line.Message);      // tokens
    }

    [Fact]
    public async Task Improve_ProviderErrorEchoingTheInput_LogsNoProviderMessageAndNoText()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.ScriptThrow(new HttpRequestException($"bad request, prompt was {InputMarker} key {AiWorld.ApiKey}", null, HttpStatusCode.BadRequest));

        await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(new AiImproveInput($"messy {InputMarker}", AiAssistMode.CorrectEnglish)));

        AssertNothingSensitiveLogged(w, InputMarker, "messy", AiWorld.ApiKey, "SECRETKEY", "bad request");
        Assert.All(w.Log.Entries, e => Assert.Equal("", e.Exception));   // the provider exception object is not attached to a log entry either
    }

    [Fact]
    public async Task Improve_Timeout_LogsNoText()
    {
        using var w = new AiWorld();
        var conn = await w.ReadyAsync();
        conn.TimeoutSeconds = 1;
        await w.Db.SaveChangesAsync();
        w.Chat.ScriptDelay(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAsync<AiUnavailableException>(() => w.Assist().ImproveAsync(new AiImproveInput($"slow {InputMarker}", AiAssistMode.CorrectEnglish)));

        AssertNothingSensitiveLogged(w, InputMarker, "slow");
    }

    [Fact]
    public async Task Improve_CapReached_LogsNoText()
    {
        using var w = new AiWorld();
        await w.ReadyAsync(requestCap: 1);
        await w.SeedUsageAsync(1);

        await Assert.ThrowsAsync<AiQuotaExceededException>(() => w.Assist().ImproveAsync(new AiImproveInput($"x {InputMarker}", AiAssistMode.CorrectEnglish)));

        AssertNothingSensitiveLogged(w, InputMarker);
    }

    [Fact]
    public async Task Improve_NumbersWarning_LogsNoText()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script($"{OutputMarker} 99");

        await w.Assist().ImproveAsync(new AiImproveInput($"{InputMarker} 11", AiAssistMode.CorrectEnglish));

        AssertNothingSensitiveLogged(w, InputMarker, OutputMarker);
    }

    [Fact]
    public async Task GetCapabilities_DatabaseFails_LogsNoKeyOrText()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var service = w.Assist();
        w.Db.Dispose();

        await service.GetCapabilitiesAsync(true);

        AssertNothingSensitiveLogged(w, AiWorld.ApiKey, "SECRETKEY");
    }
}
