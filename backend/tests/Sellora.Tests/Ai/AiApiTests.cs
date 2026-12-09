using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Api.Ai;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Api.ErrorHandling;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Infrastructure.Ai;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Ai;

/// <summary>Controller, ProblemDetails and rate-limit level checks that need no HTTP host. The full HTTP path is covered by Sellora.IntegrationTests (AiApiTests).</summary>
public class AiApiTests
{
    private sealed class CapturingPermissions(EffectivePermissionSet set) : IEffectivePermissionService
    {
        public Task<EffectivePermissionSet> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default) => Task.FromResult(set);
        public Task<EffectivePermissionSet> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(set);
    }

    private static EffectivePermissionSet Perms(bool admin = false, string[]? company = null, Dictionary<Guid, IReadOnlySet<string>>? branch = null) =>
        new(admin, (company ?? []).ToHashSet(StringComparer.Ordinal), branch ?? new Dictionary<Guid, IReadOnlySet<string>>());

    private static async Task<AiCapabilitiesDto> CapabilitiesAsync(AiWorld w, EffectivePermissionSet set)
    {
        var controller = new AiController(w.Assist(), new CapturingPermissions(set));
        return Assert.IsType<AiCapabilitiesDto>(Assert.IsType<OkObjectResult>((await controller.Capabilities(default)).Result).Value);
    }

    // ---- capabilities matrix ----

    [Fact]
    public async Task Capabilities_CompanyLevelAssistPermission_TextAssistTrue()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        var dto = await CapabilitiesAsync(w, Perms(company: ["Ai.Assist"]));

        Assert.True(dto.TextAssist);
        Assert.Null(dto.UnavailableReason);
        Assert.Equal(["en", "ml"], dto.Languages);
        Assert.Equal(AiVoiceMode.Off, dto.VoiceMode);
    }

    [Fact]
    public async Task Capabilities_AdministratorWithoutExplicitCode_TextAssistTrue()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();

        Assert.True((await CapabilitiesAsync(w, Perms(admin: true))).TextAssist);
    }

    [Fact]
    public async Task Capabilities_BranchLevelAssistPermission_TextAssistTrue()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var set = Perms(branch: new() { [Guid.NewGuid()] = new HashSet<string> { "Ai.Assist" } });

        Assert.True((await CapabilitiesAsync(w, set)).TextAssist);
    }

    [Fact]
    public async Task Capabilities_OtherBranchPermissionOnly_NoPermission()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var set = Perms(company: ["Sales.View"], branch: new() { [Guid.NewGuid()] = new HashSet<string> { "Sales.Create" } });

        var dto = await CapabilitiesAsync(w, set);

        Assert.False(dto.TextAssist);
        Assert.Equal(AiUnavailableReasons.NoPermission, dto.UnavailableReason);
    }

    [Theory]
    [InlineData("deployment_disabled")]
    [InlineData("company_disabled")]
    [InlineData("not_configured")]
    [InlineData("monthly_cap_reached")]
    public async Task Capabilities_EachUnavailableReason_IsReturnedForAPermittedUser(string reason)
    {
        using var w = new AiWorld();
        switch (reason)
        {
            case "deployment_disabled": await w.ReadyAsync(); w.Options.CurrentValue.Enabled = false; break;
            case "company_disabled": await w.AddConnectionAsync(); break;
            case "not_configured": await w.EnableCompanyAsync(); break;
            case "monthly_cap_reached": await w.ReadyAsync(requestCap: 1); await w.SeedUsageAsync(1); break;
        }

        var dto = await CapabilitiesAsync(w, Perms(company: ["Ai.Assist"]));

        Assert.False(dto.TextAssist);
        Assert.Equal(reason, dto.UnavailableReason);
    }

    [Fact]
    public async Task Capabilities_SerialisesAsCamelCaseWithStringEnums()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        var dto = await CapabilitiesAsync(w, Perms(admin: true));

        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });

        Assert.Contains("\"textAssist\":true", json);
        Assert.Contains("\"voiceMode\":\"Off\"", json);
        Assert.Contains("\"modes\":[\"CorrectEnglish\",\"TranslateToEnglish\",\"Shorter\"]", json);
        Assert.Contains("\"maxInputLength\":1000", json);
    }

    // ---- Improve action ----

    [Fact]
    public void Improve_RequiresAiAssistPolicyAndTheAiAssistRateLimit()
    {
        var method = typeof(AiController).GetMethod(nameof(AiController.Improve))!;

        Assert.Equal("Ai.Assist", method.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.Equal(AiRateLimit.PolicyName, method.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
        Assert.Equal("ai-assist", AiRateLimit.PolicyName);
    }

    [Fact]
    public void Capabilities_IsSignedInOnly_AndFailsClosedInsteadOfRequiringAPolicy()
    {
        var method = typeof(AiController).GetMethod(nameof(AiController.Capabilities))!;

        Assert.Null(method.GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(typeof(AiController).GetCustomAttribute<AuthorizeAttribute>());
    }

    [Fact]
    public async Task Improve_MissingMode_Throws400OnMode()
    {
        using var w = new AiWorld();
        var controller = new AiController(w.Assist(), new CapturingPermissions(Perms(admin: true)));

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => controller.Improve(new ImproveTextRequest("hello", null, null, null), default));

        Assert.Equal("mode", ex.Field);
    }

    [Fact]
    public async Task Improve_Success_MapsTheResultAndSavesNothing()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.Script("Goods damaged 5", 3, 2);
        var controller = new AiController(w.Assist(), new CapturingPermissions(Perms(admin: true)));

        var ok = Assert.IsType<OkObjectResult>((await controller.Improve(new ImproveTextRequest("saadhanam damaged 5", AiAssistMode.CorrectEnglish, null, null), default)).Result);

        var body = Assert.IsType<ImproveTextResponse>(ok.Value);
        Assert.Equal("Goods damaged 5", body.Suggestion);
        Assert.True(body.Changed);
        Assert.Empty(body.Warnings);
        Assert.Empty(w.Db.StockAdjustments);   // BR1: the endpoint never writes business data
    }

    // ---- GlobalExceptionHandler ----

    private static async Task<(int Status, JsonElement Body)> RunAsync(Exception ex)
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance).TryHandleAsync(context, ex, default));
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, (await JsonDocument.ParseAsync(context.Response.Body)).RootElement);
    }

    [Theory]
    [InlineData(AiErrorCodes.Disabled)]
    [InlineData(AiErrorCodes.NotConfigured)]
    [InlineData(AiErrorCodes.Busy)]
    [InlineData(AiErrorCodes.Timeout)]
    [InlineData(AiErrorCodes.ProviderError)]
    public async Task Handler_AiUnavailable_Is503WithTheCodeExtension(string code)
    {
        var (status, body) = await RunAsync(new AiUnavailableException(code, "AI assist is currently unavailable."));

        Assert.Equal(503, status);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal(503, body.GetProperty("status").GetInt32());
        Assert.Equal("AI assist is currently unavailable.", body.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Handler_AiQuotaExceeded_Is429WithMonthlyCapCode()
    {
        var (status, body) = await RunAsync(new AiQuotaExceededException());

        Assert.Equal(429, status);
        Assert.Equal("ai_monthly_cap_reached", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Handler_ProviderErrorThrownByTheService_BodyHasNoProviderTextOrKey()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        w.Chat.ScriptThrow(new HttpRequestException("echo of prompt PROMPTTEXT and " + AiWorld.ApiKey, null, System.Net.HttpStatusCode.Unauthorized));
        AiUnavailableException? thrown = null;
        try { await w.Assist().ImproveAsync(new AiImproveInput("PROMPTTEXT", AiAssistMode.CorrectEnglish)); }
        catch (AiUnavailableException ex) { thrown = ex; }

        var (status, body) = await RunAsync(thrown!);

        Assert.Equal(503, status);
        Assert.Equal("ai_provider_error", body.GetProperty("code").GetString());
        Assert.DoesNotContain("PROMPTTEXT", body.GetRawText());
        Assert.DoesNotContain("SECRETKEY", body.GetRawText());
    }

    [Fact]
    public async Task Handler_ServiceValidationOnText_Is400WithTextFieldError()
    {
        using var w = new AiWorld();
        await w.ReadyAsync();
        DomainValidationException? thrown = null;
        try { await w.Assist().ImproveAsync(new AiImproveInput(new string('x', 1001), AiAssistMode.CorrectEnglish)); }
        catch (DomainValidationException ex) { thrown = ex; }

        var (status, body) = await RunAsync(thrown!);

        Assert.Equal(400, status);
        Assert.True(body.GetProperty("errors").TryGetProperty("text", out _));
    }

    // ---- rate limit policy ----

    private static HttpContext Http(AiOptions options, Guid? membership = null, string user = "u1")
    {
        var services = new ServiceCollection();
        services.AddSingleton<Microsoft.Extensions.Options.IOptionsMonitor<AiOptions>>(new TestOptionsMonitor<AiOptions>(options));
        if (membership is { } m) services.AddSingleton<IMembershipContext>(new FixedMembership(m));
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "test"));
        return context;
    }

    private sealed class FixedMembership(Guid id) : IMembershipContext
    {
        public Guid? MembershipId => id;
        public long AccessVersion => 1;
        public Guid RequireMembershipId() => id;
        public void Set(Guid membershipId, long accessVersion) { }
    }

    [Fact]
    public void RateLimitPartition_SameMembership_SharesOnePartitionAcrossUsers()
    {
        var m = Guid.NewGuid();
        var a = AiRateLimit.Partition(Http(new AiOptions(), m, "u1"));
        var b = AiRateLimit.Partition(Http(new AiOptions(), m, "u2"));
        var c = AiRateLimit.Partition(Http(new AiOptions(), Guid.NewGuid()));

        Assert.Equal(a.PartitionKey, b.PartitionKey);
        Assert.NotEqual(a.PartitionKey, c.PartitionKey);
        Assert.StartsWith("m:", a.PartitionKey);
    }

    [Fact]
    public void RateLimitPartition_NoMembership_FallsBackToTheUser()
    {
        var a = AiRateLimit.Partition(Http(new AiOptions(), null, "user-a"));
        var b = AiRateLimit.Partition(Http(new AiOptions(), null, "user-b"));

        Assert.Equal("u:user-a", a.PartitionKey);
        Assert.NotEqual(a.PartitionKey, b.PartitionKey);
    }

    [Fact]
    public void RateLimitDefaults_AreTenRequestsPerSixtySeconds()
    {
        var o = new AiOptions().RateLimit;

        Assert.Equal((10, 60), (o.PermitLimit, o.WindowSeconds));
    }
}
