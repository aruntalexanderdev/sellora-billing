using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Ai;

/// <summary>AI assist through the real pipeline (JWT, policies, rate limiter, ProblemDetails) on PostgreSQL. The provider is a scripted fake: CI never calls a real one.</summary>
[Collection(PostgresCollection.Name)]
public class AiApiTests(PostgresFixture postgres)
{
    private const string Key = "sk-api-test-APIKEY-9999";

    private sealed class Env(ApiHost host, WebApplicationFactory<Program> factory, ScriptedChatClient chat, HttpClient admin, Guid adminId) : IAsyncDisposable
    {
        public ApiHost Host { get; } = host;
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public ScriptedChatClient Chat { get; } = chat;
        public HttpClient Admin { get; } = admin;
        public Guid AdminId { get; } = adminId;

        /// <summary>A client of the fake-provider host signed in as <paramref name="token"/>.</summary>
        public HttpClient As(string token)
        {
            var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public async Task<HttpClient> LimitedAsync(params string[] permissions)
        {
            using var limited = await Host.LimitedClientAsync(Admin, permissions);   // created through the API; same JWT settings on every factory of this host
            return As(limited.DefaultRequestHeaders.Authorization!.Parameter!);
        }

        public async Task AddConnectionAsync(string name = "Primary", bool isDefault = true)
        {
            using var scope = Factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IAiConnectionService>().CreateAsync(
                new UpsertAiConnectionInput(name, AiProviderType.OpenAi, AiCapability.Text, null, "gpt-test", Key, 15, 4, true, isDefault), AdminId, null);
        }

        public async Task<HttpResponseMessage> EnableAsync(int? requestCap = null) =>
            await Admin.PutAsJsonAsync("/api/v1/settings/ai", new UpdateAiSettingsRequest(true, AiVoiceMode.Off, requestCap, null, true), ApiHost.Json);

        public Task<HttpResponseMessage> ImproveAsync(HttpClient client, string text = "pls fix 500", string mode = "CorrectEnglish") =>
            client.PostAsJsonAsync("/api/v1/ai/text/improve", new { text, mode }, ApiHost.Json);

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<Env> StartAsync(IReadOnlyDictionary<string, string>? settings = null)
    {
        var host = await ApiHost.StartAsync(postgres, settings ?? new Dictionary<string, string> { ["Ai:RateLimit:PermitLimit"] = "1000" });
        var chat = new ScriptedChatClient();
        var factory = host.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IAiClientFactory>();
            s.AddSingleton<IAiClientFactory>(new ScriptedClientFactory(chat));
        }));
        var auth = await host.LoginAsync();
        var env = new Env(host, factory, chat, null!, Guid.Parse(ApiHost.ClaimOf(auth.AccessToken, "sub")!));
        return new Env(host, factory, chat, env.As(auth.AccessToken), env.AdminId);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    // ---- capabilities matrix ----

    [Fact]
    public async Task Capabilities_ThroughTheMatrixOfReasons_ReportsTheRightReasonAndFailsClosed()
    {
        await using var env = await StartAsync();
        using var anonymous = env.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/ai/capabilities")).StatusCode);

        var off = await BodyAsync(await env.Admin.GetAsync("/api/v1/ai/capabilities"));
        Assert.False(off.GetProperty("textAssist").GetBoolean());
        Assert.Equal("company_disabled", off.GetProperty("unavailableReason").GetString());

        Assert.Equal(HttpStatusCode.OK, (await env.EnableAsync()).StatusCode);
        var notConfigured = await BodyAsync(await env.Admin.GetAsync("/api/v1/ai/capabilities"));
        Assert.Equal("not_configured", notConfigured.GetProperty("unavailableReason").GetString());

        await env.AddConnectionAsync();
        var ready = await BodyAsync(await env.Admin.GetAsync("/api/v1/ai/capabilities"));
        Assert.True(ready.GetProperty("textAssist").GetBoolean());
        Assert.Equal(JsonValueKind.Null, ready.GetProperty("unavailableReason").ValueKind);
        Assert.Equal(["en", "ml"], ready.GetProperty("languages").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal(["CorrectEnglish", "TranslateToEnglish", "Shorter"], ready.GetProperty("modes").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal(1000, ready.GetProperty("maxInputLength").GetInt32());
        Assert.Equal("Off", ready.GetProperty("voiceMode").GetString());

        using var noPermission = await env.LimitedAsync("Masters.View");   // signed in, no Ai.Assist: 200 with no_permission, never 403
        var denied = await noPermission.GetAsync("/api/v1/ai/capabilities");
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Equal("no_permission", (await BodyAsync(denied)).GetProperty("unavailableReason").GetString());

        using var withPermission = await env.LimitedAsync("Ai.Assist");
        Assert.True((await BodyAsync(await withPermission.GetAsync("/api/v1/ai/capabilities"))).GetProperty("textAssist").GetBoolean());

        Assert.Equal(0, env.Chat.Calls);   // capabilities never touch the provider
    }

    [Fact]
    public async Task Capabilities_KillSwitchOff_ReportsDeploymentDisabledWithoutARestart()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();
        await env.AddConnectionAsync();
        var killed = env.Factory.WithWebHostBuilder(b => b.UseSetting("Ai:Enabled", "false"));
        using var client = killed.CreateClient();
        client.DefaultRequestHeaders.Authorization = env.Admin.DefaultRequestHeaders.Authorization;

        var body = await BodyAsync(await client.GetAsync("/api/v1/ai/capabilities"));

        Assert.False(body.GetProperty("textAssist").GetBoolean());
        Assert.Equal("deployment_disabled", body.GetProperty("unavailableReason").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await env.ImproveAsync(client)).StatusCode);
    }

    // ---- permission ----

    [Fact]
    public async Task Improve_WithoutAiAssist_Returns403AndNeverCallsTheProvider()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();
        await env.AddConnectionAsync();
        using var noPermission = await env.LimitedAsync("Masters.View", "Masters.Edit");

        var response = await env.ImproveAsync(noPermission);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, env.Chat.Calls);
    }

    [Fact]
    public async Task Improve_WithAiAssist_Returns200AndTheSuggestion()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();
        await env.AddConnectionAsync();
        env.Chat.Script("Please fix 500", 20, 6);
        using var user = await env.LimitedAsync("Ai.Assist");

        var response = await env.ImproveAsync(user, "pls fix 500");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("Please fix 500", body.GetProperty("suggestion").GetString());
        Assert.True(body.GetProperty("changed").GetBoolean());
        Assert.Equal(0, body.GetProperty("warnings").GetArrayLength());
        Assert.Equal(1, await TestData.CompanyMigrations.ScalarAsync<int>(env.Host.Database, """SELECT "Requests" FROM "AiUsageCounters" """));
    }

    [Fact]
    public async Task Improve_NumbersChanged_ReturnsTheWarning()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();
        await env.AddConnectionAsync();
        env.Chat.Script("Please fix 5000");

        var body = await BodyAsync(await env.ImproveAsync(env.Admin, "pls fix 500"));

        Assert.Equal(["numbers_changed"], body.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }

    // ---- ProblemDetails codes ----

    [Fact]
    public async Task Improve_Errors_AreProblemDetailsWithTheirCodes()
    {
        await using var env = await StartAsync();

        await AssertProblemAsync(await env.ImproveAsync(env.Admin), HttpStatusCode.ServiceUnavailable, "ai_disabled");   // company switched off

        await env.EnableAsync(requestCap: 2);
        await AssertProblemAsync(await env.ImproveAsync(env.Admin), HttpStatusCode.ServiceUnavailable, "ai_not_configured");

        await env.AddConnectionAsync();
        env.Chat.ScriptThrow(new HttpRequestException("echo PROMPTTEXT " + Key, null, HttpStatusCode.Unauthorized));
        var provider = await env.ImproveAsync(env.Admin, "PROMPTTEXT");
        await AssertProblemAsync(provider, HttpStatusCode.ServiceUnavailable, "ai_provider_error");
        var raw = await provider.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PROMPTTEXT", raw);
        Assert.DoesNotContain("APIKEY", raw);

        env.Chat.Script("ok 1");
        Assert.Equal(HttpStatusCode.OK, (await env.ImproveAsync(env.Admin, "ok 1")).StatusCode);   // second reservation of the cap of 2
        var callsAtCap = env.Chat.Calls;
        await AssertProblemAsync(await env.ImproveAsync(env.Admin), HttpStatusCode.TooManyRequests, "ai_monthly_cap_reached");
        Assert.Equal(callsAtCap, env.Chat.Calls);   // 429 without a provider call
    }

    [Fact]
    public async Task Improve_InvalidInput_Is400WithFieldErrors()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();
        await env.AddConnectionAsync();

        var empty = await env.ImproveAsync(env.Admin, "  ");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.True((await BodyAsync(empty)).GetProperty("errors").TryGetProperty("text", out _));

        var tooLong = await env.ImproveAsync(env.Admin, new string('a', 1001));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.True((await BodyAsync(tooLong)).GetProperty("errors").TryGetProperty("text", out _));

        var noMode = await env.Admin.PostAsJsonAsync("/api/v1/ai/text/improve", new { text = "hello" }, ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, noMode.StatusCode);
        Assert.True((await BodyAsync(noMode)).GetProperty("errors").TryGetProperty("mode", out _));

        var badMode = await env.Admin.PostAsJsonAsync("/api/v1/ai/text/improve", new { text = "hello", mode = "Poem" }, ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, badMode.StatusCode);

        Assert.Equal(0, env.Chat.Calls);
    }

    [Fact]
    public async Task Improve_OverTheRateLimit_Is429AiRateLimitedWithRetryAfter()
    {
        await using var env = await StartAsync(new Dictionary<string, string> { ["Ai:RateLimit:PermitLimit"] = "2", ["Ai:RateLimit:WindowSeconds"] = "60" });
        await env.EnableAsync();
        await env.AddConnectionAsync();
        env.Chat.Script("ok");

        Assert.Equal(HttpStatusCode.OK, (await env.ImproveAsync(env.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await env.ImproveAsync(env.Admin)).StatusCode);
        var limited = await env.ImproveAsync(env.Admin);

        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "ai_rate_limited");
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retry) && int.Parse(retry.Single()) >= 1);
        Assert.Equal(2, env.Chat.Calls);
    }

    // ---- company settings and governance filter ----

    [Fact]
    public async Task SettingsAi_ConsentVoiceAndPermissions()
    {
        await using var env = await StartAsync();

        var noConsent = await env.Admin.PutAsJsonAsync("/api/v1/settings/ai", new UpdateAiSettingsRequest(true, AiVoiceMode.Off, null, null, false), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
        Assert.True((await BodyAsync(noConsent)).GetProperty("errors").TryGetProperty("consentAccepted", out _));

        var voice = await env.Admin.PutAsJsonAsync("/api/v1/settings/ai", new UpdateAiSettingsRequest(true, AiVoiceMode.Browser, null, null, true), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, voice.StatusCode);
        Assert.True((await BodyAsync(voice)).GetProperty("errors").TryGetProperty("voiceMode", out _));

        var ok = await env.EnableAsync(requestCap: 100);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await BodyAsync(ok);
        Assert.True(body.GetProperty("isEnabled").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("enabledAt").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("enabledByName").GetString()));
        Assert.Equal(100, body.GetProperty("monthlyRequestCap").GetInt32());
        Assert.False(body.GetProperty("providerConfigured").GetBoolean());

        using var viewer = await env.LimitedAsync("Masters.View");
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/v1/settings/ai")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync("/api/v1/settings/ai", new UpdateAiSettingsRequest(false, AiVoiceMode.Off, null, null, false), ApiHost.Json)).StatusCode);
        using var nobody = await env.LimitedAsync("Sales.View");
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync("/api/v1/settings/ai")).StatusCode);
    }

    [Fact]
    public async Task GovernanceEvents_ActionFilter_AiSettingsChangedUnknownAndDefault()
    {
        await using var env = await StartAsync();
        await env.EnableAsync();

        var ai = await BodyAsync(await env.Admin.GetAsync("/api/v1/governance/events?action=ai.settings_changed"));
        Assert.True(ai.GetProperty("total").GetInt32() >= 1);
        Assert.All(ai.GetProperty("items").EnumerateArray(), e => Assert.Equal("ai.settings_changed", e.GetProperty("action").GetString()));

        var accepted = await BodyAsync(await env.Admin.GetAsync("/api/v1/governance/events?action=ai.assist_accepted"));
        Assert.Equal(0, accepted.GetProperty("total").GetInt32());

        var bogus = await env.Admin.GetAsync("/api/v1/governance/events?action=bogus");
        Assert.Equal(HttpStatusCode.BadRequest, bogus.StatusCode);
        Assert.True((await BodyAsync(bogus)).GetProperty("errors").TryGetProperty("action", out _));

        var plain = await BodyAsync(await env.Admin.GetAsync("/api/v1/governance/events"));
        Assert.All(plain.GetProperty("items").EnumerateArray(), e => Assert.StartsWith("governance.", e.GetProperty("action").GetString()));
    }
}
