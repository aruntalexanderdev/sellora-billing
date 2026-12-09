using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Ai;

/// <summary>GET /governance/events?action= (D13): absent = the governance.* list as before; the two AI codes select exactly their events; anything else is a 400.</summary>
public class GovernanceAiFilterTests
{
    private static AuditEvent Event(string action, string target, DateTimeOffset at, Guid? company = null) => new()
    {
        Id = Guid.NewGuid(), CompanyId = company ?? TestCompany.DefaultId, OccurredAt = at, Action = action, TargetType = target, TargetId = Guid.NewGuid(),
    };

    private static async Task<SelloraDbContext> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = TestCompany.NewDb(options);
        var t = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        db.AuditEvents.AddRange(
            Event(AuditActions.GovernanceMemberAdded, "GovernanceMember", t),
            Event(AuditActions.GovernanceAdministratorGranted, "GovernanceMember", t.AddMinutes(1)),
            Event(AuditActions.AiAssistAccepted, "StockAdjustment", t.AddMinutes(2)),
            Event(AuditActions.AiAssistAccepted, "Expense", t.AddMinutes(3)),
            Event(AuditActions.AiSettingsChanged, AuditTargets.CompanyAiSettings, t.AddMinutes(4)),
            Event(AuditActions.MembershipCreated, "Membership", t.AddMinutes(5)));   // not governance.*, not AI
        await db.SaveChangesAsync();
        await using (var other = new SelloraDbContext(options, TestCompany.For(TestCompany.OtherId), TestCompany.Branch))   // another company's event must never show
        {
            other.AuditEvents.Add(Event(AuditActions.AiAssistAccepted, "Expense", t.AddMinutes(6), TestCompany.OtherId));
            await other.SaveChangesAsync();
        }
        return db;
    }

    private static async Task<PagedResult<AuditEventDto>> EventsAsync(SelloraDbContext db, string? action)
    {
        var controller = new GovernanceController(db, null!);
        var result = await controller.Events(1, 50, action);
        return Assert.IsType<PagedResult<AuditEventDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    [Fact]
    public async Task Events_NoAction_ReturnsTheGovernanceListUnchanged()
    {
        await using var db = await SeedAsync();

        var page = await EventsAsync(db, null);

        Assert.Equal(2, page.Total);
        Assert.All(page.Items, e => Assert.StartsWith("governance.", e.Action));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Events_BlankAction_BehavesLikeNoAction(string action)
    {
        await using var db = await SeedAsync();

        Assert.Equal(2, (await EventsAsync(db, action)).Total);
    }

    [Fact]
    public async Task Events_AiAssistAccepted_ReturnsOnlyThoseEventsOfTheCompany()
    {
        await using var db = await SeedAsync();

        var page = await EventsAsync(db, AuditActions.AiAssistAccepted);

        Assert.Equal(2, page.Total);
        Assert.All(page.Items, e => Assert.Equal("ai.assist_accepted", e.Action));
        Assert.Equal(["Expense", "StockAdjustment"], page.Items.Select(e => e.TargetType));   // newest first
    }

    [Fact]
    public async Task Events_AiSettingsChanged_ReturnsOnlyThoseEvents()
    {
        await using var db = await SeedAsync();

        var page = await EventsAsync(db, AuditActions.AiSettingsChanged);

        var only = Assert.Single(page.Items);
        Assert.Equal("ai.settings_changed", only.Action);
        Assert.Equal(1, page.Total);
    }

    [Theory]
    [InlineData("governance.member_added")]
    [InlineData("governance.")]
    [InlineData("membership.created")]
    [InlineData("ai.")]
    [InlineData("AI.ASSIST_ACCEPTED")]
    [InlineData("ai.assist_accepted,ai.settings_changed")]
    [InlineData("unknown")]
    public async Task Events_UnknownAction_Throws400OnAction(string action)
    {
        await using var db = await SeedAsync();
        var controller = new GovernanceController(db, null!);

        var ex = await Assert.ThrowsAsync<DomainValidationException>(() => controller.Events(1, 50, action));

        Assert.Equal("action", ex.Field);
    }

    [Fact]
    public async Task Events_AiFilter_RespectsPaging()
    {
        await using var db = await SeedAsync();
        var controller = new GovernanceController(db, null!);

        var result = await controller.Events(2, 1, AuditActions.AiAssistAccepted);

        var page = Assert.IsType<PagedResult<AuditEventDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(2, page.Total);
        Assert.Equal("StockAdjustment", Assert.Single(page.Items).TargetType);
    }
}
