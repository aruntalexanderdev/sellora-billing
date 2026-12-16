using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Sales;

namespace Sellora.Tests.Payments;

/// <summary>Payment links (AC21-AC23, AC29, AC30; PG-D23, PG-D25, PG-D36) and the shape of the API contract (no secret field anywhere).</summary>
public class GatewayLinkTests
{
    [Fact]
    public async Task CreateLink_ForAPartAmount_IsActiveFor7Days_WithTheShortUrlAndTheAllowedMethods()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();

        var link = await w.LinkAsync(sale, 400m);

        Assert.Equal(PaymentLinkStatus.Active, link.Status);
        Assert.StartsWith("https://rzp.io/i/", link.ShortUrl);
        Assert.Equal(w.Time.Now.AddDays(7), link.ExpiresAt);
        Assert.Equal("Upi,NetBanking,Card", link.AllowedMethods);
        Assert.Equal(w.Named.Id, link.CustomerId);
        Assert.Equal(400m, link.Amount);
        Assert.Contains(w.Db.AuditEvents.AsNoTracking().ToList(), e => e.Action == AuditActions.GatewayLinkCreated && e.TargetId == link.Id);
    }

    [Fact]
    public async Task CreateLink_HonoursTheCardSwitch_AndHidesNothingElse()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.SaleAsync();
        w.Conn.UseForCards = false;
        await w.Db.SaveChangesAsync();

        var link = await w.LinkAsync(sale, 100m);

        Assert.Equal("Upi,NetBanking", link.AllowedMethods);
        Assert.Null(link.CustomerId); // a walk-in customer is not stored on the link (PG-D23: customer optional)
    }

    [Fact]
    public async Task CreateLink_AmountRules_AreRejectedByField_AndTheOpenLinksTogetherNeverExceedTheDue()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync(); // due 1365

        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(0m, null, null), w.User.Id), "Amount");
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(10.005m, null, null), w.User.Id), "Amount"); // never rounded
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(0.50m, null, null), w.User.Id), "Amount"); // below the gateway minimum
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(1365.01m, null, null), w.User.Id), "Amount");
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(100m, 1000m, null), w.User.Id), "ExpectedDue");
        Assert.Equal(0, w.Gateway.CallCount("CreateLink"));

        await w.LinkAsync(sale, 900m);
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(500m, null, null), w.User.Id), "Amount"); // 900 + 500 > 1365
        await w.LinkAsync(sale, 465m); // exactly the rest

        w.Conn.UseForPaymentLinks = false;
        await w.Db.SaveChangesAsync();
        await GatewayWorld.FailsAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(1m, null, null), w.User.Id), "Status"); // AC30
    }

    [Fact]
    public async Task ACardPaymentOnALink_BooksAPartialCardPayment_WithProviderLast4AndNoApprovalCode_AC21_AC29()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        var link = await w.LinkAsync(sale, 400m);
        var payment = w.Gateway.PayLink(link.ProviderLinkId!, 400m);

        var result = await w.DeliverAsync(RazorpayPayloads.LinkPaid(link.ProviderLinkId!, payment.ProviderPaymentId, 400m), "evt_l1");

        Assert.Equal(WebhookResultKind.Applied, result.Kind);
        var booked = await w.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentMethod.Card, booked.PaymentMethod);
        Assert.Equal(PaymentProvider.Razorpay, booked.Provider);
        Assert.Equal(400m, booked.Amount);
        Assert.Null(booked.Reference); // no approval code needed (the gateway payment id is the reference)
        Assert.Equal("4242", booked.CardLast4);
        Assert.Equal(CardNetwork.Visa, booked.CardNetwork);
        Assert.Equal(965m, (await w.ReloadAsync(sale)).DueAmount);
        var row = await w.Db.PaymentLinks.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentLinkStatus.Paid, row.Status);
        Assert.NotNull(row.PaidGatewayPaymentId);
        var money = await w.Db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.SalesPaymentId == booked.Id);
        Assert.Equal(w.Settlement.Id, money.AccountId);
        Assert.Equal(payment.ProviderPaymentId, money.SourceReference); // no UTR on a card: the provider payment id is the reference
        Assert.Equal(0, await w.Db.PaymentReferenceClaims.CountAsync()); // card references are not unique (CB-D6)
    }

    [Fact]
    public async Task ANetBankingPayment_IsRecordedAsBankTransfer_WithTheBankReference_PgD36()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        var link = await w.LinkAsync(sale, 300m);
        var payment = w.Gateway.PayLink(link.ProviderLinkId!, 300m, PaymentMethod.BankTransfer, "HDFC0099887766");

        await w.ApplyAsync(link, payment);

        var booked = await w.Db.SalesPayments.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentMethod.BankTransfer, booked.PaymentMethod);
        Assert.Equal("HDFC0099887766", booked.Reference);
        Assert.Equal(1, await w.Db.PaymentReferenceClaims.CountAsync());
    }

    [Fact]
    public async Task APaymentOnACancelledLink_IsRecordedAsExcessWhenTheInvoiceIsAlreadyPaid_AC23_AC24()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        var link = await w.LinkAsync(sale, 400m);

        var cancelled = await w.Service.CancelLinkAsync(sale.Id, link.Id, w.User.Id);

        Assert.Equal(PaymentLinkStatus.Cancelled, cancelled!.Status);
        Assert.Equal(PaymentLinkStatus.Cancelled, w.Gateway.Links[link.ProviderLinkId!].Status == GatewayLinkStatus.Cancelled ? PaymentLinkStatus.Cancelled : PaymentLinkStatus.Active); // closed at the gateway too
        await GatewayWorld.ProblemAsync(() => w.Service.CancelLinkAsync(sale.Id, link.Id, w.User.Id), 409, "link_not_active");

        await w.Sales.AddPaymentAsync(sale.Id, new AddSalePaymentInput(1365m, PaymentMethod.Cash, 1365m), w.User.Id);
        var late = await w.ApplyAsync(link, w.Gateway.PayLink(link.ProviderLinkId!, 400m));

        Assert.Equal(ApplyOutcomeKind.Excess, late.Kind);
        Assert.Equal(400m, late.Excess);
        Assert.Equal(PaymentLinkStatus.Cancelled, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync()).Status); // history is not rewritten
        Assert.Equal(1365m, (await w.ReloadAsync(sale)).PaidAmount);
    }

    [Fact]
    public async Task TheLinkCheck_FindsAPaymentTheWebhookMissed_AndExpiresALinkNobodyPaid()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        var paid = await w.LinkAsync(sale, 400m);
        var idle = await w.LinkAsync(sale, 300m);
        w.Gateway.PayLink(paid.ProviderLinkId!, 400m);

        Assert.True(await w.Service.CheckLinkAsync(paid.Id));
        Assert.Equal(PaymentLinkStatus.Paid, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync(l => l.Id == paid.Id)).Status);
        Assert.False(await w.Service.CheckLinkAsync(idle.Id)); // nothing yet; the next check is scheduled

        w.Time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        Assert.True(await w.Service.CheckLinkAsync(idle.Id));
        Assert.Equal(PaymentLinkStatus.Expired, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync(l => l.Id == idle.Id)).Status);
    }

    [Fact]
    public async Task ALinkWhoseCreateAnswerWasLost_StaysCreating_AndTheJobFindsItByReference()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        w.Gateway.Failure = GatewayErrorKind.Timeout;

        await GatewayWorld.ProblemAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(400m, null, null), w.User.Id), 502, GatewayCodes.GatewayError);
        var stuck = await w.Db.PaymentLinks.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentLinkStatus.Creating, stuck.Status);

        // The gateway had in fact created it.
        w.Gateway.Failure = null;
        w.Gateway.Links["plink_late"] = new FakePaymentGateway.FakeLink { Amount = 400m, Reference = stuck.Id.ToString("N") };
        w.Time.Advance(TimeSpan.FromMinutes(3));
        Assert.True(await w.Service.CheckLinkAsync(stuck.Id));

        var found = await w.Db.PaymentLinks.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentLinkStatus.Active, found.Status);
        Assert.Equal("plink_late", found.ProviderLinkId);
    }

    [Fact]
    public async Task ALinkTheGatewayRefuses_IsFailed_NotLeftCreating()
    {
        var w = await GatewayWorld.CreateAsync();
        var sale = await w.CreditSaleAsync();
        w.Gateway.Failure = GatewayErrorKind.Rejected;

        await GatewayWorld.ProblemAsync(() => w.Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(400m, null, null), w.User.Id), 502, GatewayCodes.GatewayError);

        Assert.Equal(PaymentLinkStatus.Failed, (await w.Db.PaymentLinks.AsNoTracking().SingleAsync()).Status);
    }

    // ---------------------------------------------------------------- the contract carries no secret

    [Fact]
    public void NoGatewayDto_HasAFieldThatCouldCarryAKeyOrSecret_OnlyLast4HintsAndFlags()
    {
        var dtos = new[] { typeof(GatewayConnectionDto), typeof(GatewayAvailabilityDto), typeof(GatewayTestResultDto), typeof(GatewayTestQrDto), typeof(PaymentLinkDto), typeof(GatewayRefundDto), typeof(GatewayPaymentDto), typeof(PlatformGatewayCompanyDto) };
        foreach (var property in dtos.SelectMany(t => t.GetProperties()))
        {
            var name = property.Name;
            var sensitive = name.Contains("Secret", StringComparison.OrdinalIgnoreCase) || name.Contains("KeyId", StringComparison.OrdinalIgnoreCase) || name.Contains("Protected", StringComparison.OrdinalIgnoreCase);
            if (sensitive) Assert.True(name.EndsWith("Hint", StringComparison.Ordinal), $"{property.DeclaringType!.Name}.{name} could carry key material.");
        }
        var request = typeof(SaveGatewayConnectionRequest).GetProperties().Select(p => p.Name).ToList();
        Assert.Contains("KeySecret", request); // write-only: only the request has it
        Assert.DoesNotContain(typeof(GatewayConnectionDto).GetProperties(), p => p.Name is "KeySecret" or "WebhookSecret" or "KeyId");
    }
}
