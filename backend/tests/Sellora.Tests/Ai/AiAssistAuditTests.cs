using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Domain.Stock;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Ai;

/// <summary>Shared builders and assertions for the AI-assist audit marker tests (D7, G-API4/5/6).</summary>
internal static class AiAudit
{
    public static AiAssistedField F(string field, AiAssistMode mode = AiAssistMode.CorrectEnglish, string? language = "en") => new(field, mode, language);

    public static Task<List<AuditEvent>> EventsAsync(SelloraDbContext db) =>
        db.AuditEvents.AsNoTracking().Where(e => e.Action == AuditActions.AiAssistAccepted).OrderBy(e => e.OccurredAt).ToListAsync();

    /// <summary>Exactly this event: action, target, After = {field, mode, language} and no free text anywhere on the row.</summary>
    public static void AssertMarker(AuditEvent e, string targetType, Guid targetId, string field, AiAssistMode mode = AiAssistMode.CorrectEnglish, string? language = "en", params string[] freeText)
    {
        Assert.Equal("ai.assist_accepted", e.Action);
        Assert.Equal(targetType, e.TargetType);
        Assert.Equal(targetId, e.TargetId);
        Assert.NotNull(e.After);
        using var doc = JsonDocument.Parse(e.After!);
        var props = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["field", "language", "mode"], props);
        Assert.Equal(field, doc.RootElement.GetProperty("field").GetString());
        Assert.Equal(mode.ToString(), doc.RootElement.GetProperty("mode").GetString());
        Assert.Equal(language, doc.RootElement.GetProperty("language").GetString());
        foreach (var text in freeText)
        {
            Assert.DoesNotContain(text, e.After!);
            Assert.DoesNotContain(text, e.Before ?? "");
            Assert.DoesNotContain(text, e.Reason ?? "");
        }
    }
}

/// <summary>AiAssistAudit.Validate (before any write), the request-to-domain mapping, the controllers' uniform use of it, and the governance filter.</summary>
public class AiAssistAuditTests
{
    private static string[] Allowed => [AiAssistAudit.Reason, AiAssistAudit.Notes];

    private static void Rejected(IReadOnlyList<AiAssistedField>? fields, params string[] allowed)
    {
        var ex = Assert.Throws<DomainValidationException>(() => AiAssistAudit.Validate(fields, allowed));
        Assert.Equal("aiAssistedFields", ex.Field);
    }

    // ---------------------------------------------------------------- Validate

    [Fact]
    public void Validate_NullOrEmptyList_IsANoOp()
    {
        AiAssistAudit.Validate(null, "reason");
        AiAssistAudit.Validate([], "reason");
    }

    [Fact]
    public void Validate_UnknownField_IsRejectedOnAiAssistedFields() => Rejected([AiAudit.F("summary")], Allowed);

    [Fact]
    public void Validate_FieldCaseDiffers_IsRejected() => Rejected([AiAudit.F("Reason")], Allowed);

    [Fact]
    public void Validate_FieldNotAllowedForTheMethod_IsRejected()
    {
        Rejected([AiAudit.F("notes")], AiAssistAudit.Reason);
        Rejected([AiAudit.F("reason")], AiAssistAudit.Notes);
    }

    [Fact]
    public void Validate_NullEntry_IsRejected() => Rejected([null!], Allowed);

    [Fact]
    public void Validate_DuplicateField_IsRejected() => Rejected([AiAudit.F("reason"), AiAudit.F("reason", AiAssistMode.Shorter)], Allowed);

    [Fact]
    public void Validate_MoreThanTwoEntries_IsRejected() =>
        Rejected([AiAudit.F("reason"), AiAudit.F("notes"), AiAudit.F("reason")], Allowed);

    [Theory]
    [InlineData("fr")]
    [InlineData("EN")]
    [InlineData("ml-latn")]
    [InlineData("")]
    public void Validate_BadLanguage_IsRejected(string language) => Rejected([AiAudit.F("reason", language: language)], Allowed);

    [Theory]
    [InlineData("en")]
    [InlineData("ml")]
    [InlineData("ml-Latn")]
    [InlineData(null)]
    public void Validate_SupportedOrAbsentLanguage_IsAccepted(string? language) =>
        AiAssistAudit.Validate([AiAudit.F("reason", language: language)], Allowed);

    [Fact]
    public void Validate_BothFieldsOnceEachWhereAllowed_IsAccepted() =>
        AiAssistAudit.Validate([AiAudit.F("reason"), AiAudit.F("notes", AiAssistMode.Shorter, "ml")], Allowed);

    // ---------------------------------------------------------------- ToDomain / controllers

    [Fact]
    public void ToDomain_Null_StaysNull() => Assert.Null(((IReadOnlyList<AiAssistedFieldRequest>?)null).ToDomain());

    [Fact]
    public void ToDomain_CopiesFieldModeAndLanguage()
    {
        var mapped = new[] { new AiAssistedFieldRequest("reason", AiAssistMode.TranslateToEnglish, "ml"), new AiAssistedFieldRequest("notes", AiAssistMode.Shorter, null) }.ToDomain()!;

        Assert.Equal([new AiAssistedField("reason", AiAssistMode.TranslateToEnglish, "ml"), new AiAssistedField("notes", AiAssistMode.Shorter, null)], mapped);
    }

    [Fact]
    public async Task StockAdjustmentsController_Create_ForwardsAiAssistedFieldsToTheInput()
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var kg = TestUnits.Kilogram();
        ProductUnit row = null!;
        var product = new ProductBuilder().WithSku("RICE-AI").WithName("Rice").WithBaseUnit(kg).WithUnits(p => row = TestProductUnits.Base(p)).Build();
        db.AddRange(user.Role, user, kg, product.Tax, product);
        await db.SaveChangesAsync();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test")) };
        var controller = new StockAdjustmentsController(new StockAdjustmentService(db), db) { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = await controller.Create(new CreateStockAdjustmentRequest(product.Id, row.Id, AdjustmentType.OpeningStock, AdjustmentDirection.Increase, 5m, 10m, "Counted twice",
            null, [new AiAssistedFieldRequest("reason", AiAssistMode.Shorter, "en")]), default);

        Assert.IsType<OkObjectResult>(result.Result);
        var adjustment = await db.StockAdjustments.AsNoTracking().SingleAsync();
        var e = Assert.Single(await AiAudit.EventsAsync(db));
        AiAudit.AssertMarker(e, AuditTargets.StockAdjustment, adjustment.Id, "reason", AiAssistMode.Shorter, "en", "Counted twice");
    }

    [Fact]
    public async Task StockAdjustmentsController_Create_WithAFieldNotAllowedHere_Returns400OnAiAssistedFields()
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var kg = TestUnits.Kilogram();
        ProductUnit row = null!;
        var product = new ProductBuilder().WithSku("RICE-AI2").WithName("Rice").WithBaseUnit(kg).WithUnits(p => row = TestProductUnits.Base(p)).Build();
        db.AddRange(user.Role, user, kg, product.Tax, product);
        await db.SaveChangesAsync();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "test")) };
        var controller = new StockAdjustmentsController(new StockAdjustmentService(db), db) { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = await controller.Create(new CreateStockAdjustmentRequest(product.Id, row.Id, AdjustmentType.OpeningStock, AdjustmentDirection.Increase, 5m, 10m, "x",
            null, [new AiAssistedFieldRequest("notes", AiAssistMode.Shorter, null)]), default);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        var details = Assert.IsType<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>(problem.Value);
        Assert.Contains("aiAssistedFields", details.Errors.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(await db.StockAdjustments.ToListAsync());
        Assert.Empty(await AiAudit.EventsAsync(db));
    }

    [Fact]
    public void Controllers_EveryAiAssistedFieldsReference_IsMappedWithToDomain_InSeventeenControllers()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Sellora.Api"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var controllers = Path.Combine(dir!.FullName, "src", "Sellora.Api", "Controllers");

        var perFile = new Dictionary<string, int>();
        foreach (var file in Directory.EnumerateFiles(controllers, "*.cs"))
        {
            var hits = File.ReadAllLines(file).Where(l => l.Contains("AiAssistedFields")).ToList();
            if (hits.Count == 0) continue;
            Assert.All(hits, l => Assert.Matches(@"\b(request\??|r)\.AiAssistedFields\.ToDomain\(\)", l)); // request.X, request?.X or r.X, as a property initialiser or an argument
            perFile[Path.GetFileName(file)] = hits.Count;
        }

        // Release 1: 18 request records (ReversePaymentRequest is shared by the sales and purchases controllers) = 19 mapping sites in 11 controllers.
        // Release 1b (D16): +23 sites (announcements 2, consignments 2, transfers 2, print settings 1, roles 2, governance 6, user access 6, role assignments 2) in 6 more controllers.
        Assert.Equal(17, perFile.Count);
        Assert.Equal(42, perFile.Values.Sum());
    }

    // ---------------------------------------------------------------- governance

    [Fact]
    public async Task GovernanceEvents_ActionAiAssistAccepted_ReturnsTheEventAWriteProduced()
    {
        var db = TestDb.NewInMemory();
        var user = TestUsers.Admin();
        var kg = TestUnits.Kilogram();
        ProductUnit row = null!;
        var product = new ProductBuilder().WithSku("RICE-GOV").WithName("Rice").WithBaseUnit(kg).WithUnits(p => row = TestProductUnits.Base(p)).Build();
        db.AddRange(user.Role, user, kg, product.Tax, product);
        await db.SaveChangesAsync();
        var adjustment = await new StockAdjustmentService(db).CreateAdjustmentAsync(
            new CreateAdjustmentInput(product.Id, row.Id, AdjustmentType.OpeningStock, AdjustmentDirection.Increase, 5m, 10m, "Counted twice") { AiAssistedFields = [AiAudit.F("reason")] }, user.Id);

        var result = await new GovernanceController(db, null!).Events(1, 50, AuditActions.AiAssistAccepted);

        var page = Assert.IsType<PagedResult<AuditEventDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var item = Assert.Single(page.Items);
        Assert.Equal("ai.assist_accepted", item.Action);
        Assert.Equal(AuditTargets.StockAdjustment, item.TargetType);
        Assert.Equal(adjustment.Id, item.TargetId);
        Assert.Equal(user.Id, item.ActorUserId);
        Assert.DoesNotContain("Counted twice", JsonSerializer.Serialize(item.After));
        // and the default (no action) governance list is unchanged: the AI event does not leak into it.
        var plain = Assert.IsType<PagedResult<AuditEventDto>>(Assert.IsType<OkObjectResult>((await new GovernanceController(db, null!).Events(1, 50, null)).Result).Value);
        Assert.DoesNotContain(plain.Items, e => e.Action == "ai.assist_accepted");
    }
}
