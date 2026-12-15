using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Payments;

/// <summary>Webhook security and idempotency (AC14, AC15, PG-D13, PG-D28, PG-D35), connection setup (AC5-AC10, PG-D30), feature gating (AC4, PG-D16) and that no secret leaks (AC6, AC35).</summary>
public class GatewayWebhookAndSetupTests
{
    // ---------------------------------------------------------------- webhook

    [Fact]
    public async Task InvalidSignature_IsRejected_AuditedWithoutTheBody_StoresNothing_AndMarksTheConnectionFailed()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        var body = RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m);

        await Assert.ThrowsAsync<WebhookSignatureException>(() => w.Webhooks.HandleAsync("razorpay", w.Conn.Id, Encoding.UTF8.GetBytes(body), "deadbeef", "evt_bad"));
        await Assert.ThrowsAsync<WebhookSignatureException>(() => w.Webhooks.HandleAsync("razorpay", w.Conn.Id, Encoding.UTF8.GetBytes(body), null, "evt_none"));
        await Assert.ThrowsAsync<WebhookSignatureException>(() => w.DeliverAsync(body, "evt_old", "an-old-rotated-secret")); // secret rotated at the gateway first

        Assert.Equal(0, await w.Db.GatewayWebhookEvents.CountAsync()); // an invalid delivery never takes an event id
        Assert.Equal(0, await w.Db.SalesPayments.CountAsync());
        var audit = (await w.Db.AuditEvents.AsNoTracking().Where(e => e.Action == AuditActions.GatewayWebhookRejected).ToListAsync());
        Assert.NotEmpty(audit);
        Assert.All(audit, e => { Assert.DoesNotContain(payment.ProviderPaymentId, e.After ?? ""); Assert.DoesNotContain("qr_code", e.After ?? ""); });
        var conn = await w.Db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.NotNull(conn.LastWebhookFailedAt);
        Assert.NotNull(conn.LastWebhookError);
        Assert.Equal(UpiPaymentAttemptStatus.Pending, (await w.AttemptAsync(attempt.Id)).Status);
    }

    [Fact]
    public async Task UnknownConnectionOrProvider_IsNotFound()
    {
        var w = await GatewayWorld.CreateAsync();
        var body = Encoding.UTF8.GetBytes("{}");

        await Assert.ThrowsAsync<WebhookTargetNotFoundException>(() => w.Webhooks.HandleAsync("razorpay", Guid.NewGuid(), body, "x", "e"));
        await Assert.ThrowsAsync<WebhookTargetNotFoundException>(() => w.Webhooks.HandleAsync("stripe", w.Conn.Id, body, "x", "e"));
        await Assert.ThrowsAsync<WebhookTargetNotFoundException>(() => w.Webhooks.HandleAsync("cashfree", w.Conn.Id, body, "x", "e")); // planned: no adapter
    }

    [Fact]
    public async Task StoredEvent_KeepsTheHashAndTheRawBody_AndThePurgeFieldsExist_PgD28()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        var body = RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m);

        await w.DeliverAsync(body, "evt_1");

        var row = await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body))), row.PayloadSha256);
        Assert.Equal(body, row.PayloadRaw);
        Assert.Equal(GatewayWebhookOutcome.Applied, row.Outcome);
        Assert.Equal("qr_code.credited", row.EventType);
        Assert.NotNull(row.GatewayPaymentId);
        Assert.NotNull((await w.Db.PaymentGatewayConnections.AsNoTracking().SingleAsync()).LastWebhookAt);
    }

    [Fact]
    public async Task EventForAnUnknownQr_IsKeptForAWhile_ThenStoredAsUnmatched_NoMoneyRecorded_PgD35()
    {
        var w = await GatewayWorld.CreateAsync();
        var body = RazorpayPayloads.QrCredited("qr_unknown", "pay_stranger", 250m);

        var first = await w.DeliverAsync(body, "evt_u");

        Assert.Equal(WebhookResultKind.Unmatched, first.Kind);
        var row = await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayWebhookOutcome.Received, row.Outcome); // the QR id may simply not be stored yet: re-processed by the job

        w.Time.Advance(TimeSpan.FromMinutes(6));
        await w.Webhooks.ReprocessAsync(row.Id);

        Assert.Equal(GatewayWebhookOutcome.Unmatched, (await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync()).Outcome);
        Assert.Contains(w.Db.AuditEvents.AsNoTracking().ToList(), e => e.Action == AuditActions.GatewayWebhookUnmatched);
        Assert.Equal(0, await w.Db.GatewayPayments.CountAsync());
        Assert.Equal(0, await w.Db.SalesPayments.CountAsync());
    }

    [Fact]
    public async Task EventArrivingBeforeTheQrIdIsStored_IsPickedUpByTheJobLater()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        var stored = attempt.ProviderQrId!;
        var row = await w.Db.UpiPaymentAttempts.SingleAsync(a => a.Id == attempt.Id);
        row.ProviderQrId = null; // the create call has not answered yet
        await w.Db.SaveChangesAsync();

        await w.DeliverAsync(RazorpayPayloads.QrCredited(stored, payment.ProviderPaymentId, 1365m), "evt_early");
        row.ProviderQrId = stored;
        await w.Db.SaveChangesAsync();
        var received = await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayWebhookOutcome.Received, received.Outcome);

        Assert.True(await w.Webhooks.ReprocessAsync(received.Id));

        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await w.AttemptAsync(attempt.Id)).Status);
        Assert.Equal(GatewayWebhookOutcome.Applied, (await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync()).Outcome);
    }

    [Fact]
    public async Task EventsOfAnUnrelatedKind_AreStoredAndIgnored()
    {
        var w = await GatewayWorld.CreateAsync();

        var result = await w.DeliverAsync("{\"entity\":\"event\",\"event\":\"order.paid\",\"payload\":{}}", "evt_o");

        Assert.Equal(WebhookResultKind.Ignored, result.Kind);
        Assert.Equal(GatewayWebhookOutcome.Ignored, (await w.Db.GatewayWebhookEvents.AsNoTracking().SingleAsync()).Outcome);
    }

    [Fact]
    public async Task WebhookStillProcesses_WhenTheFeatureIsSwitchedOff_PgD16()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        var payment = w.Gateway.PayQr(attempt.ProviderQrId!, 1365m);
        w.Feature.On = false;

        var result = await w.DeliverAsync(RazorpayPayloads.QrCredited(attempt.ProviderQrId!, payment.ProviderPaymentId, 1365m), "evt_1");

        Assert.Equal(WebhookResultKind.Applied, result.Kind);
        Assert.Equal(UpiPaymentAttemptStatus.Confirmed, (await w.AttemptAsync(attempt.Id)).Status);
    }

    // ---------------------------------------------------------------- feature gating

    [Fact]
    public async Task NewQrAndLinks_AreRefusedWithTheFeatureOff_403_AndAvailabilityFailsClosed()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        w.Feature.On = false;

        await GatewayWorld.ProblemAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), 403, "feature_disabled");
        await GatewayWorld.ProblemAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(100m, null, null), w.User.Id), 403, "feature_disabled");

        var availability = await w.Service.GetAvailabilityAsync();
        Assert.False(availability.Available);
        Assert.Equal("feature_off", availability.UnavailableReason);
        Assert.Equal(0, w.Gateway.CallCount("CreateQr"));
    }

    [Fact]
    public async Task NewQr_IsRefused_400GatewayUnavailable_WhenTheConnectionIsNotEnabledOrTheGatewayNotOffered()
    {
        var w = await GatewayWorld.CreateAsync(connectionEnabled: false);
        var sale = await w.SaleAsync();

        await GatewayWorld.ProblemAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), 400, GatewayCodes.Unavailable);

        w.Conn.Status = GatewayConnectionStatus.Enabled;
        (await w.Db.PaymentGatewayCatalogItems.SingleAsync()).IsOffered = false;
        await w.Db.SaveChangesAsync();
        await GatewayWorld.ProblemAsync(() => w.Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, null), w.User.Id), 400, GatewayCodes.Unavailable);
        Assert.False((await w.Service.GetAvailabilityAsync()).Available);

        (await w.Db.PaymentGatewayCatalogItems.SingleAsync()).IsOffered = true;
        w.Options.Enabled = false; // server kill switch
        await w.Db.SaveChangesAsync();
        Assert.Equal("switched_off", (await w.Service.GetAvailabilityAsync()).UnavailableReason);

        w.Options.Enabled = true;
        var ok = await w.Service.GetAvailabilityAsync();
        Assert.True(ok.Available);
        Assert.Equal(1.00m, ok.MinAmount);
        Assert.True(ok.UpiAtPos);
    }

    // ---------------------------------------------------------------- connection settings

    private static SaveGatewayConnectionInput Save(GatewayWorld w, string? keyId = null, string? secret = null, string? webhook = null, GatewayConnectionMode mode = GatewayConnectionMode.Live,
        int qrMinutes = 15, Guid? account = null, uint? version = null) =>
        new(PaymentProvider.Razorpay, mode, keyId, secret, webhook, account ?? w.Settlement.Id, qrMinutes, false, true, true, version);

    private static async Task<(GatewayWorld W, SelloraDbContext Fresh)> EmptyWorldAsync()
    {
        var w = await GatewayWorld.CreateAsync();
        w.Db.PaymentGatewayConnections.Remove(w.Conn);
        await w.Db.SaveChangesAsync();
        return (w, w.Db);
    }

    [Fact]
    public async Task Save_StoresTheSecretsEncrypted_ReturnsOnlyHints_AndNoViewAuditOrColumnHoldsAPlaintextSecret()
    {
        var (w, db) = await EmptyWorldAsync();

        var view = await w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, GatewayWorld.WebhookSecret), w.User.Id, "corr-1");

        Assert.Equal("7890", view.KeyIdHint);
        Assert.Equal("3210", view.KeySecretHint);
        Assert.Equal("6789", view.WebhookSecretHint);
        Assert.True(view.HasKeys);
        Assert.Equal(GatewayConnectionStatus.Draft, view.Status);
        Assert.Equal($"https://api.example.com/api/payments/webhooks/razorpay/{view.Id}", view.WebhookUrl);
        var everything = JsonSerializer.Serialize(view) + JsonSerializer.Serialize(await db.AuditEvents.AsNoTracking().ToListAsync());
        foreach (var secret in new[] { GatewayWorld.KeyId, GatewayWorld.KeySecret, GatewayWorld.WebhookSecret })
        {
            Assert.DoesNotContain(secret, everything);
        }
        var row = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.NotEqual(GatewayWorld.KeySecret, row.KeySecretProtected);
        Assert.NotEqual(GatewayWorld.KeyId, row.KeyIdProtected);
        Assert.True(w.Protector.TryUnprotect(row.KeySecretProtected!, out var plain) && plain == GatewayWorld.KeySecret);
        Assert.DoesNotContain(GatewayWorld.KeySecret, new GatewayCredentials("a", GatewayWorld.KeySecret, "w", GatewayConnectionMode.Live).ToString());
        Assert.Contains(await db.AuditEvents.AsNoTracking().ToListAsync(), e => e.Action == AuditActions.GatewayConnectionSaved && e.After!.Contains("\"keySecretChanged\":true"));
    }

    [Fact]
    public async Task Save_WithBlankSecrets_KeepsTheStoredOnes_AndANewSecretResetsTheTestedState()
    {
        var (w, db) = await EmptyWorldAsync();
        await w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, GatewayWorld.WebhookSecret), w.User.Id, null);
        w.Gateway.TestOk = true;
        Assert.True((await w.Connection.TestAsync(w.User.Id, null)).Ok);
        var before = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.Equal("Success", before.LastTestResult);

        var kept = await w.Connection.SaveAsync(Save(w, "  ", "", null, qrMinutes: 20), w.User.Id, null);

        var afterBlank = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.Equal(before.KeySecretProtected, afterBlank.KeySecretProtected);
        Assert.Equal("Success", afterBlank.LastTestResult); // nothing identity-related changed
        Assert.Equal(20, kept.QrValidityMinutes);

        await w.Connection.SaveAsync(Save(w, null, "aNewSecretValue123456"), w.User.Id, null);

        var afterNew = await db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.NotEqual(before.KeySecretProtected, afterNew.KeySecretProtected);
        Assert.Null(afterNew.LastTestResult);
        Assert.Equal("3456", afterNew.KeySecretHint);
    }

    [Fact]
    public async Task Save_Refusals_NameTheField()
    {
        var (w, _) = await EmptyWorldAsync();

        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, "rzp_test_abcdefgh1234", GatewayWorld.KeySecret), w.User.Id, null), "KeyId"); // Test key in Live mode
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, null), w.User.Id, null), "KeySecret"); // nothing stored yet
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, qrMinutes: 7), w.User.Id, null), "QrValidityMinutes");
        var cash = await new FinancialAccountService(w.Db).CreateAsync(new Sellora.Domain.Accounts.CreateAccountInput("Main Cash", FinancialAccountKind.Cash, null, 0m, GatewayWorld.Day), w.User.Id);
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, account: cash.Id), w.User.Id, null), "SettlementAccountId"); // not a bank account
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, account: Guid.NewGuid()), w.User.Id, null), "SettlementAccountId");
        // PG-D15: the settlement account is company-level in v1, so a branch-tagged bank account is refused.
        var branchBank = await new FinancialAccountService(w.Db).CreateAsync(new Sellora.Domain.Accounts.CreateAccountInput("Kochi Bank", FinancialAccountKind.Bank, null, 0m, GatewayWorld.Day), w.User.Id);
        var tracked = await w.Db.FinancialAccounts.IgnoreQueryFilters().SingleAsync(a => a.Id == branchBank.Id);
        tracked.BranchId = Guid.NewGuid();
        await w.Db.SaveChangesAsync();
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, account: branchBank.Id), w.User.Id, null), "SettlementAccountId");
        await GatewayWorld.FailsAsync(() => w.Connection.SaveAsync(new SaveGatewayConnectionInput(PaymentProvider.Cashfree, GatewayConnectionMode.Live, GatewayWorld.KeyId, GatewayWorld.KeySecret, null, null, 15, false, true, true, null), w.User.Id, null), "Provider");
        Assert.Equal(0, await w.Db.PaymentGatewayConnections.CountAsync());
    }

    [Fact]
    public async Task EnableNeedsLiveKeysASuccessfulTestAndASettlementAccount_AndDisableIsAlwaysAllowed()
    {
        var (w, db) = await EmptyWorldAsync();
        await GatewayWorld.FailsAsync(() => w.Connection.EnableAsync(w.User.Id, null), "Status"); // nothing saved

        await w.Connection.SaveAsync(Save(w, "rzp_test_abcdefgh1234", GatewayWorld.KeySecret, GatewayWorld.WebhookSecret, GatewayConnectionMode.Test), w.User.Id, null);
        Assert.Contains("Test mode", await GatewayWorld.FailsAsync(() => w.Connection.EnableAsync(w.User.Id, null), "Status")); // PG-D20

        await w.Connection.SaveAsync(Save(w, GatewayWorld.KeyId, GatewayWorld.KeySecret, GatewayWorld.WebhookSecret), w.User.Id, null);
        Assert.Contains("Test connection", await GatewayWorld.FailsAsync(() => w.Connection.EnableAsync(w.User.Id, null), "Status")); // not tested for these keys

        w.Gateway.TestOk = false;
        var failed = await w.Connection.TestAsync(w.User.Id, null);
        Assert.False(failed.Ok);
        Assert.Equal("Failed", (await db.PaymentGatewayConnections.AsNoTracking().SingleAsync()).LastTestResult);
        await GatewayWorld.FailsAsync(() => w.Connection.EnableAsync(w.User.Id, null), "Status");

        w.Gateway.TestOk = true;
        await w.Connection.TestAsync(w.User.Id, null);
        w.Options.PublicWebhookBaseUrl = null;
        Assert.Contains("webhook address", await GatewayWorld.FailsAsync(() => w.Connection.EnableAsync(w.User.Id, null), "Status"));
        w.Options.PublicWebhookBaseUrl = "https://api.example.com";

        var enabled = await w.Connection.EnableAsync(w.User.Id, null);
        Assert.Equal(GatewayConnectionStatus.Enabled, enabled.Status);

        var disabled = await w.Connection.DisableAsync(w.User.Id, null);
        Assert.Equal(GatewayConnectionStatus.Disabled, disabled.Status);
        Assert.Equal(GatewayConnectionStatus.Disabled, (await w.Connection.DisableAsync(w.User.Id, null)).Status);
    }

    [Fact]
    public async Task ChangingTheKeysOrMode_WhileAnAttemptIsOpen_Is409OpenItems_ButRotatingTheWebhookSecretAndDisableAreAllowed_PgD30()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        await w.QrAsync(sale);

        var ex = await GatewayWorld.ProblemAsync(() => w.Connection.SaveAsync(Save(w, null, "aBrandNewSecret123456"), w.User.Id, null), 409, GatewayCodes.OpenItems);
        Assert.Equal(1, ex.Extensions["attempts"]);
        await GatewayWorld.ProblemAsync(() => w.Connection.SaveAsync(Save(w, "rzp_live_AnotherKeyId0001"), w.User.Id, null), 409, GatewayCodes.OpenItems);
        await GatewayWorld.ProblemAsync(() => w.Connection.SaveAsync(Save(w, "rzp_test_abcdefgh1234", mode: GatewayConnectionMode.Test), w.User.Id, null), 409, GatewayCodes.OpenItems);

        await w.Connection.SaveAsync(Save(w, null, null, "rotatedWebhookSecret9"), w.User.Id, null); // rotation is always allowed
        var disabled = await w.Connection.DisableAsync(w.User.Id, null);

        Assert.Equal(GatewayConnectionStatus.Disabled, disabled.Status);
        Assert.True(w.Protector.TryUnprotect((await w.Db.PaymentGatewayConnections.AsNoTracking().SingleAsync()).WebhookSecretProtected!, out var webhook) && webhook == "rotatedWebhookSecret9");
    }

    [Fact]
    public async Task ChangingTheKeys_OfAnEnabledConnectionWithNothingOpen_DisablesItAndResetsTheTest()
    {
        var w = await GatewayWorld.CreateAsync();

        await w.Connection.SaveAsync(Save(w, null, "aBrandNewSecret123456"), w.User.Id, null);

        var row = await w.Db.PaymentGatewayConnections.AsNoTracking().SingleAsync();
        Assert.Equal(GatewayConnectionStatus.Disabled, row.Status);
        Assert.Null(row.LastTestResult);
    }

    [Fact]
    public async Task TestQr_IsOnlyForTestMode_AndNeverTouchesTheBooks_PgD20()
    {
        var w = await GatewayWorld.CreateAsync();
        await GatewayWorld.FailsAsync(() => w.Connection.CreateTestQrAsync(w.User.Id), "Status"); // Live connection

        var (t, _) = await EmptyWorldAsync();
        await t.Connection.SaveAsync(Save(t, "rzp_test_abcdefgh1234", GatewayWorld.KeySecret, GatewayWorld.WebhookSecret, GatewayConnectionMode.Test), t.User.Id, null);
        var qr = await t.Connection.CreateTestQrAsync(t.User.Id);

        Assert.Equal("TEST", qr.Label);
        Assert.NotNull(qr.QrImageUrl);
        Assert.Equal("Active", (await t.Connection.GetTestQrAsync()).Status);
        Assert.Equal(0, await t.Db.GatewayPayments.CountAsync());
    }

    // ---------------------------------------------------------------- platform

    [Fact]
    public async Task Platform_Catalogue_ListsRazorpayOfferedAndTheOthersPlanned_AndOnlyAnImplementedGatewayCanBeSwitched_AC1()
    {
        var w = await GatewayWorld.CreateAsync();
        var platform = new PaymentGatewayPlatformService(w.Db, w.Registry, w.Time);

        var rows = await platform.ListCatalogAsync();
        Assert.True(rows.Single(r => r.Provider == PaymentProvider.Razorpay).IsOffered);
        Assert.All(rows.Where(r => r.Provider != PaymentProvider.Razorpay), r => { Assert.True(r.IsPlanned); Assert.False(r.IsOffered); });

        await GatewayWorld.FailsAsync(() => platform.SetOfferedAsync(PaymentProvider.Cashfree, true, "pilot", w.User.Id, null), "Provider");
        await GatewayWorld.FailsAsync(() => platform.SetOfferedAsync(PaymentProvider.Razorpay, false, " ", w.User.Id, null), "Reason");

        await platform.SetOfferedAsync(PaymentProvider.Razorpay, false, "switching off for the audit", w.User.Id, "corr");
        await platform.SetOfferedAsync(PaymentProvider.Razorpay, false, "again", w.User.Id, "corr"); // unchanged: no second audit row

        Assert.False((await platform.ListCatalogAsync()).Single(r => r.Provider == PaymentProvider.Razorpay).IsOffered);
        Assert.Equal(1, await w.Db.PlatformAuditEvents.CountAsync(e => e.Action == PlatformAuditActions.PaymentGatewayOfferedChanged));
    }

    [Fact]
    public async Task Platform_CompaniesOverview_ShowsGatewayModeWebhookAndMonthlyCount_WithoutKeyData()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        var attempt = await w.QrAsync(sale);
        await w.ApplyAsync(attempt, w.Gateway.PayQr(attempt.ProviderQrId!, 1365m, at: w.Time.Now));
        w.Db.Companies.Add(new Company { Id = DefaultTenant.CompanyId, Code = "SELL", Name = "Sellora Mart", IsActive = true });
        await w.Db.SaveChangesAsync();
        var platform = new PaymentGatewayPlatformService(w.Db, w.Registry, w.Time);

        var rows = await platform.ListCompaniesAsync(null);

        var row = rows.Single(r => r.CompanyId == DefaultTenant.CompanyId);
        Assert.Equal(PaymentProvider.Razorpay, row.Provider);
        Assert.Equal(GatewayConnectionMode.Live, row.Mode);
        Assert.Equal(GatewayConnectionStatus.Enabled, row.Status);
        Assert.Equal(1, row.PaymentsThisMonth);
        Assert.Equal(0, row.OpenItems);
        Assert.DoesNotContain(GatewayWorld.KeySecret, JsonSerializer.Serialize(rows));
    }

    [Fact]
    public async Task SwitchingTheFeatureOn_NeedsAtLeastOneOfferedGateway_AC2()
    {
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var company = new Company { Id = Guid.NewGuid(), Code = "AAA", Name = "A", IsActive = true };
        var context = new CompanyContext();
        var db = new SelloraDbContext(options, context, TestCompany.Branch);
        db.Companies.Add(company);
        await db.SaveChangesAsync();
        var features = new CompanyFeatureService(db, context, new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }));

        await GatewayWorld.FailsAsync(async () => await features.SetAsync(company.Id, CompanyFeatureCatalog.PaymentGateway, true, "pilot", Guid.NewGuid()), "code");
        Assert.False(await features.IsEnabledAsync(company.Id, CompanyFeatureCatalog.PaymentGateway));
        Assert.Equal(0, await db.PlatformAuditEvents.CountAsync());

        db.PaymentGatewayCatalogItems.Add(new PaymentGatewayCatalogItem { Provider = PaymentProvider.Razorpay, IsOffered = true });
        await db.SaveChangesAsync();
        Assert.Equal(CompanyFeatureOutcome.Changed, await features.SetAsync(company.Id, CompanyFeatureCatalog.PaymentGateway, true, "pilot", Guid.NewGuid()));
        Assert.Equal(CompanyFeatureOutcome.Changed, await features.SetAsync(company.Id, CompanyFeatureCatalog.PaymentGateway, false, "done", Guid.NewGuid())); // switching off needs no offered gateway
    }
}
