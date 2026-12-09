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
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Ai;

/// <summary>
/// Company isolation of the company-scoped AI endpoints (AiController.Capabilities / Improve, AiSettingsController.Get / Update) on the two-company
/// <see cref="IsolationWorld"/>: settings, usage counters, caps and the AI audit events of one company never show in, count against or change the other.
/// The provider is the scripted fake; CI never calls a real one.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AiIsolationApiTests(PostgresFixture postgres)
{
    private const string Settings = "/api/v1/settings/ai";
    private const string Capabilities = "/api/v1/ai/capabilities";

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<HttpResponseMessage> PutAsync(HttpClient c, bool enabled, int? requestCap) =>
        c.PutAsJsonAsync(Settings, new UpdateAiSettingsRequest(enabled, AiVoiceMode.Off, requestCap, null, true), ApiHost.Json);

    private static Task<HttpResponseMessage> ImproveAsync(HttpClient c, string text) =>
        c.PostAsJsonAsync("/api/v1/ai/text/improve", new { text, mode = "CorrectEnglish" }, ApiHost.Json);

    private static async Task<int> EventsAsync(HttpClient c, string action) =>
        (await BodyAsync(await c.GetAsync("/api/v1/governance/events?action=" + action))).GetProperty("total").GetInt32();

    private static Task<int> RequestsOfAsync(ApiHost host, Guid company) =>
        ScalarAsync<int>(host.Database, $"""SELECT COALESCE(SUM("Requests"), 0)::int FROM "AiUsageCounters" WHERE "CompanyId" = '{company}'""");

    [Fact]
    public async Task AiSettingsCapabilitiesImproveAndAuditEvents_OfCompanyA_NeverReachCompanyB()
    {
        var world = await IsolationWorld.BuildAsync(postgres);
        await using var _ = world.Host;
        var chat = new ScriptedChatClient();
        var factory = world.Host.Factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IAiClientFactory>();
            s.AddSingleton<IAiClientFactory>(new ScriptedClientFactory(chat));
        }));
        HttpClient As(string token)
        {
            var c = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return c;
        }
        using var a = As(world.A.Token);
        using var b = As(world.B.Token);

        using (var scope = factory.Services.CreateScope())   // the connection is a platform row: one for both companies
            await scope.ServiceProvider.GetRequiredService<IAiConnectionService>().CreateAsync(
                new UpsertAiConnectionInput("Primary", AiProviderType.OpenAi, AiCapability.Text, null, "gpt-test", "sk-iso-test-KEY-1234", 15, 4, true, true), world.A.UserId, null);

        // A switches AI on with a cap of 1; B is untouched: off, own defaults, company_disabled.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(a, true, 1)).StatusCode);
        var aSettings = await BodyAsync(await a.GetAsync(Settings));
        Assert.True(aSettings.GetProperty("isEnabled").GetBoolean());
        Assert.Equal(1, aSettings.GetProperty("monthlyRequestCap").GetInt32());
        var bSettings = await BodyAsync(await b.GetAsync(Settings));
        Assert.False(bSettings.GetProperty("isEnabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, bSettings.GetProperty("monthlyRequestCap").ValueKind);
        Assert.Equal(JsonValueKind.Null, bSettings.GetProperty("enabledAt").ValueKind);
        Assert.Equal(0, bSettings.GetProperty("requestsThisMonth").GetInt32());
        var bCaps = await BodyAsync(await b.GetAsync(Capabilities));
        Assert.False(bCaps.GetProperty("textAssist").GetBoolean());
        Assert.Equal("company_disabled", bCaps.GetProperty("unavailableReason").GetString());
        Assert.True((await BodyAsync(await a.GetAsync(Capabilities))).GetProperty("textAssist").GetBoolean());

        // A's audit events: settings change plus an accepted suggestion (a stock adjustment carrying the marker). B sees none of them.
        var adjustment = await a.PostAsJsonAsync("/api/v1/stock-adjustments", new CreateStockAdjustmentRequest(
            world.A.ProductId, world.A.ProductUnitId, AdjustmentType.Correction, AdjustmentDirection.Increase, 1m, 5m, "recount",
            AiAssistedFields: [new AiAssistedFieldRequest("reason", AiAssistMode.CorrectEnglish, "en")]), ApiHost.Json);
        Assert.True(adjustment.IsSuccessStatusCode, await adjustment.Content.ReadAsStringAsync());
        Assert.True(await EventsAsync(a, "ai.settings_changed") >= 1);
        Assert.True(await EventsAsync(a, "ai.assist_accepted") >= 1);
        Assert.Equal(0, await EventsAsync(b, "ai.settings_changed"));
        Assert.Equal(0, await EventsAsync(b, "ai.assist_accepted"));

        // A uses improve: only A's counter moves.
        chat.Script("Please fix 500", 10, 5);
        Assert.Equal(HttpStatusCode.OK, (await ImproveAsync(a, "pls fix 500")).StatusCode);
        Assert.Equal(1, await RequestsOfAsync(world.Host, world.A.Company));
        Assert.Equal(0, await RequestsOfAsync(world.Host, world.B.Company));
        Assert.Equal(1, (await BodyAsync(await a.GetAsync(Settings))).GetProperty("requestsThisMonth").GetInt32());
        Assert.Equal(0, (await BodyAsync(await b.GetAsync(Settings))).GetProperty("requestsThisMonth").GetInt32());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ImproveAsync(b, "pls fix 500")).StatusCode);   // B is still off: refused, nothing metered
        Assert.Equal(0, await RequestsOfAsync(world.Host, world.B.Company));

        // A is now at its cap (429); B, once enabled, is served and metered on its own row.
        var capped = await ImproveAsync(a, "pls fix 500");
        Assert.Equal(HttpStatusCode.TooManyRequests, capped.StatusCode);
        Assert.Equal("ai_monthly_cap_reached", await capped.ProblemCodeAsync());
        var aBefore = await BodyAsync(await a.GetAsync(Settings));
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(b, true, null)).StatusCode);
        chat.Script("Please fix 500", 10, 5);
        Assert.Equal(HttpStatusCode.OK, (await ImproveAsync(b, "pls fix 500")).StatusCode);
        Assert.Equal(1, await RequestsOfAsync(world.Host, world.B.Company));
        Assert.Equal(1, await RequestsOfAsync(world.Host, world.A.Company));

        // B's PUT never changed A's row; each company's own settings_changed events stay its own.
        var aAfter = await BodyAsync(await a.GetAsync(Settings));
        Assert.Equal(aBefore.GetRawText(), aAfter.GetRawText());
        Assert.Equal(1, aAfter.GetProperty("monthlyRequestCap").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await BodyAsync(await b.GetAsync(Settings))).GetProperty("monthlyRequestCap").ValueKind);
        Assert.Equal(1, await EventsAsync(b, "ai.settings_changed"));
        Assert.Equal(0, await EventsAsync(b, "ai.assist_accepted"));
        Assert.Equal(1, await EventsAsync(a, "ai.assist_accepted"));
    }
}
