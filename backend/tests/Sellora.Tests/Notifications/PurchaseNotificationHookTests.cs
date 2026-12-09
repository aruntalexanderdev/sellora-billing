using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Infrastructure.Services;
using Sellora.Tests.Branches;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Purchase hook points not covered by the payment walk-through (AC11/AC12, NT-D52): create, edit, return (+refund), standalone refund, payment reversal, cancel.</summary>
public class PurchaseNotificationHookTests
{
    private sealed record Fixture(BranchWorld W, NotificationKit Kit, UserCompanyMembership Worker, UserCompanyMembership Viewer, UserCompanyMembership RefundOnly,
        UserCompanyMembership PayOnly, UserCompanyMembership ReturnOnly, UserCompanyMembership SalesOnly)
    {
        public PurchaseService Service(Sellora.Infrastructure.Data.SelloraDbContext db) =>
            new(db, new ExchangeRateService(db), null, null, new NotificationPublisher(db, NotificationKit.Context(Worker), TestCompany.Branch));
    }

    private static async Task<Fixture> NewAsync()
    {
        var w = await BranchWorld.CreateAsync();
        var read = w.Db(); // lives for the whole test: the reader uses the kit context
        var kit = new NotificationKit(read);
        var viewer = kit.CompanyWide("viewer", "Purchase.View").Membership;
        var refund = kit.CompanyWide("refunder", "Purchase.Refund").Membership;
        var pay = kit.CompanyWide("payer", "Purchase.Pay").Membership;
        var ret = kit.CompanyWide("returner", "Purchase.Return").Membership;
        var sales = kit.CompanyWide("sales", "Sales.View", "Sales.Receive").Membership;
        var worker = new UserCompanyMembership { Id = Guid.NewGuid(), UserId = w.UserId, CompanyId = TestCompany.DefaultId, Status = MembershipStatus.Active, AccessScope = CompanyAccessScope.CompanyWide };
        read.UserCompanyMemberships.Add(worker);
        await read.SaveChangesAsync();
        await Task.Delay(10);
        return new Fixture(w, kit, worker, viewer, refund, pay, ret, sales);
    }

    private static async Task<PurchaseOrder> CreateAsync(Fixture f, decimal paid = 0m)
    {
        await using var db = f.W.Db();
        return await f.Service(db).CreatePurchaseAsync(new CreatePurchaseInput(f.W.SupplierId, BranchWorld.Day, null, null, PaymentMethod.Cash, paid,
            [new PurchaseLineInput(f.W.ProductId, f.W.ProductUnitId, 10m, 10m, 0, 0)]), f.W.UserId);
    }

    private static async Task<string[]> TypesAsync(Fixture f, UserCompanyMembership m) =>
        (await f.Kit.Reader(m).ListAsync(null, 1, 100)).Items.OrderBy(i => i.PublishedAt).Select(i => i.Type).ToArray();

    private static async Task AssertNoCostAsync(Fixture f)
    {
        await using var db = f.W.Db();
        var payloads = await db.Notifications.AsNoTracking().Select(n => n.Payload).ToListAsync();
        Assert.NotEmpty(payloads);
        Assert.All(payloads, p =>
        {
            Assert.DoesNotContain("unitCost", p, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("averageCost", p, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("avgCost", p, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task CreatePurchase_RaisesInfoForPurchaseViewHoldersOnly_WithDocumentTotalsButNoUnitCost()
    {
        var f = await NewAsync();
        var purchase = await CreateAsync(f);

        var item = Assert.Single((await f.Kit.Reader(f.Viewer).ListAsync("purchase", 1, 50)).Items);
        Assert.Equal(NotificationTypes.PurchaseCreated, item.Type);
        Assert.Equal(NotificationDocumentTypes.Purchase, item.DocumentType);
        Assert.Equal(purchase.Id, item.DocumentId);
        Assert.Empty(await TypesAsync(f, f.SalesOnly)); // AC12
        Assert.Empty(await TypesAsync(f, f.PayOnly)); // created is View-only
        await AssertNoCostAsync(f);
    }

    [Fact]
    public async Task UpdateHeader_ChangedNotes_RaisesEdited_UnchangedRaisesNothing()
    {
        var f = await NewAsync();
        var purchase = await CreateAsync(f);
        await using (var db = f.W.Db()) await f.Service(db).UpdateHeaderAsync(purchase.Id, new UpdatePurchaseHeaderInput("SI-1", "first"), f.W.UserId, CancellationToken.None);
        await using (var db = f.W.Db()) await f.Service(db).UpdateHeaderAsync(purchase.Id, new UpdatePurchaseHeaderInput("SI-1", "first"), f.W.UserId, CancellationToken.None);

        Assert.Equal([NotificationTypes.PurchaseCreated, NotificationTypes.PurchaseEdited], await TypesAsync(f, f.Viewer));
        await AssertNoCostAsync(f);
    }

    [Fact]
    public async Task CancelPurchase_RaisesWarningToViewHoldersOnly_AndIsTransactional()
    {
        var f = await NewAsync();
        var purchase = await CreateAsync(f);
        await using (var db = f.W.Db()) await f.Service(db).CancelPurchaseAsync(purchase.Id, f.W.UserId);

        var items = (await f.Kit.Reader(f.Viewer).ListAsync(null, 1, 50)).Items.OrderBy(i => i.PublishedAt).ToList();
        Assert.Equal(NotificationTypes.PurchaseCancelled, items[^1].Type);
        Assert.Equal(NotificationPriorities.Warning, items[^1].Priority);
        Assert.Empty(await TypesAsync(f, f.SalesOnly));
        await AssertNoCostAsync(f);
    }

    [Fact]
    public async Task ReturnWithRefund_RaisesReturnAndRefund_ToTheirPermissionHolders_WithoutUnitCost()
    {
        var f = await NewAsync();
        var purchase = await CreateAsync(f, paid: 100m);
        Guid lineId;
        await using (var db = f.W.Db()) lineId = await db.PurchaseOrderLines.Where(l => l.PurchaseOrderId == purchase.Id).Select(l => l.Id).SingleAsync();
        await using (var db = f.W.Db())
        {
            await f.Service(db).CreateReturnAsync(new CreatePurchaseReturnInput(purchase.Id, BranchWorld.Day, "damaged", [new PurchaseReturnLineInput(lineId, null, 2m)],
                new RefundDetails(10m, PaymentMethod.Cash)), f.W.UserId);
        }

        Assert.Equal([NotificationTypes.PurchaseCreated, NotificationTypes.PurchaseRefund, NotificationTypes.PurchaseReturn], await TypesAsync(f, f.Viewer));
        Assert.Equal([NotificationTypes.PurchaseRefund], await TypesAsync(f, f.RefundOnly));
        Assert.Equal([NotificationTypes.PurchaseReturn], await TypesAsync(f, f.ReturnOnly));
        Assert.Empty(await TypesAsync(f, f.SalesOnly));
        await AssertNoCostAsync(f); // NT-D52: Return / Refund payloads carry the document total only
    }

    [Fact]
    public async Task ReversePayment_RaisesWarningToViewAndPayHolders_WithoutUnitCost()
    {
        var f = await NewAsync();
        var purchase = await CreateAsync(f, paid: 100m);
        Guid paymentId;
        await using (var db = f.W.Db())
        {
            paymentId = await db.PurchasePayments.Where(p => p.PurchaseOrderId == purchase.Id && p.Kind == PaymentEntryKind.Payment).Select(p => p.Id).FirstAsync();
        }
        await using (var db = f.W.Db()) await f.Service(db).ReversePaymentAsync(purchase.Id, paymentId, new ReversePaymentInput("entered in error"), f.W.UserId);

        Assert.Equal([NotificationTypes.PurchaseCreated, NotificationTypes.PurchasePaymentReversed], await TypesAsync(f, f.Viewer));
        Assert.Equal([NotificationTypes.PurchasePaymentReversed], await TypesAsync(f, f.PayOnly));
        var reversed = (await f.Kit.Reader(f.Viewer).ListAsync(null, 1, 50)).Items.Single(i => i.Type == NotificationTypes.PurchasePaymentReversed);
        Assert.Equal(NotificationPriorities.Warning, reversed.Priority);
        Assert.Empty(await TypesAsync(f, f.SalesOnly));
        await AssertNoCostAsync(f);
    }
}
