using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Companies;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Domain.Purchasing;
using Sellora.Domain.Sales;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Payments;

/// <summary>A shop with stock, a Live Enabled Razorpay connection (fake adapter) and every gateway service wired over one in-memory context.</summary>
public sealed class GatewayWorld
{
    public const string KeyId = "rzp_live_AbCdEf1234567890";
    public const string KeySecret = "sEcReTkEyVaLuE9876543210";
    public const string WebhookSecret = "wHsEcReT-0123456789";
    public static readonly DateOnly Day = new(2026, 9, 18);

    public sealed class Clock : TimeProvider
    {
        // Starts at the real current time (whole seconds): paths that read the wall clock (e.g. cancelling a sale closes its QR with DateTimeOffset.UtcNow)
        // must agree with this clock, or a fixed date turns every QR created here into an already-expired one once that date has passed.
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(TimeSpan by) => Now += by;
    }

    public sealed class FeatureSwitch : ICompanyFeatureService
    {
        public bool On { get; set; } = true;
        public Task<bool> IsEnabledAsync(Guid companyId, string code, CancellationToken ct = default) => Task.FromResult(On);
        public Task<IReadOnlyList<string>> GetEnabledAsync(Guid companyId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(On ? [Sellora.Domain.Features.CompanyFeatureCatalog.PaymentGateway] : []);
        public Task<IReadOnlyList<Sellora.Domain.Features.CompanyFeatureState>?> ListAsync(Guid companyId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Sellora.Domain.Features.CompanyFeatureOutcome> SetAsync(Guid companyId, string code, bool enabled, string reason, Guid actorUserId, string? correlationId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    public SelloraDbContext Db = null!;
    public Clock Time { get; } = new();
    public FakePaymentGateway Gateway { get; } = new();
    public FeatureSwitch Feature { get; } = new();
    public IGatewaySecretProtector Protector { get; } = new GatewaySecretProtector(new EphemeralDataProtectionProvider());
    public PaymentGatewayOptions Options { get; } = new() { PublicWebhookBaseUrl = "https://api.example.com", Enabled = true, JobEnabled = true };
    public PaymentGatewayRegistry Registry { get; private set; } = null!;
    public PaymentGatewayService Service { get; private set; } = null!;
    public GatewayRefundService Refunds { get; private set; } = null!;
    public GatewayWebhookService Webhooks { get; private set; } = null!;
    public PaymentGatewayConnectionService Connection { get; private set; } = null!;
    public UpiPaymentService Upi { get; private set; } = null!;
    public ISalesService Sales { get; private set; } = null!;
    public PaymentGatewayConnection Conn { get; private set; } = null!;
    public FinancialAccount Settlement { get; private set; } = null!;
    public FinancialAccount Bank { get; private set; } = null!;
    public Customer WalkIn { get; private set; } = null!;
    public Customer Named { get; private set; } = null!;
    public Product Product { get; private set; } = null!;
    public ProductUnit LooseKg { get; private set; } = null!;
    public User User { get; private set; } = null!;

    public static async Task<GatewayWorld> CreateAsync(bool connectionEnabled = true)
    {
        var w = new GatewayWorld();
        await w.SeedAsync(connectionEnabled);
        return w;
    }

    private async Task SeedAsync(bool connectionEnabled)
    {
        Db = TestCompany.NewDb(new DbContextOptionsBuilder<SelloraDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var role = new Role { Id = Guid.NewGuid(), Name = "Administrator", IsSystem = true };
        User = new User { Id = Guid.NewGuid(), FirstName = "Ravi", LastName = "Krishnan", Username = "admin", Email = "admin@selloramart.in", PasswordHash = "x", RoleId = role.Id, Role = role };
        var unit = new Unit { Id = Guid.NewGuid(), Name = "Kilogram", ShortCode = "kg", MeasurementCategory = MeasurementCategory.Weight, DecimalPlaces = 3, StandardFactor = 1m };
        var tax = new Tax { Id = Guid.NewGuid(), Name = "GST 5%", RatePercent = 5m };
        var inr = new Currency { Id = Guid.NewGuid(), Code = "INR", Name = "Indian Rupee", Symbol = "₹" };
        var supplier = new Supplier { Id = Guid.NewGuid(), Name = "Annapoorna Traders", CurrencyId = inr.Id };
        WalkIn = new Customer { Id = Guid.NewGuid(), Name = "Walk-in Customer", IsWalkIn = true };
        Named = new Customer { Id = Guid.NewGuid(), Name = "Lakshmi Stores", Phone = "9876543210" };
        var settings = new BusinessSettings { Id = Guid.NewGuid(), BusinessName = "Sellora Mart", InvoicePrefix = "INV", BaseCurrencyId = inr.Id };
        Product = new Product { Id = Guid.NewGuid(), Sku = "RICE-BP10", Name = "Ponni Rice", BaseUnitId = unit.Id, BaseUnit = unit, TaxId = tax.Id, Tax = tax, ReorderLevel = 100 };
        LooseKg = TestProductUnits.Base(Product, "Loose kg");
        var bag = TestProductUnits.Pack(Product, TestUnits.Bag(), LooseKg, 10m, "10 kg bag");
        Db.AddRange(role, User, unit, tax, inr, supplier, WalkIn, Named, settings, Product);
        Db.PaymentGatewayCatalogItems.Add(new PaymentGatewayCatalogItem { Provider = PaymentProvider.Razorpay, IsOffered = true });
        await Db.SaveChangesAsync();
        await TaxFixtures.EnablePurchasesAsync(Db);

        var accounts = new FinancialAccountService(Db);
        Settlement = await accounts.CreateAsync(new CreateAccountInput("Razorpay settlement", FinancialAccountKind.Bank, null, 0m, Day), User.Id);
        Bank = await accounts.CreateAsync(new CreateAccountInput("SBI Current", FinancialAccountKind.Bank, null, 0m, Day) { UpiVpa = "shop@oksbi", UpiPayeeName = "Sellora Mart" }, User.Id);
        await new PurchaseService(Db, new ExchangeRateService(Db)).CreatePurchaseAsync(new CreatePurchaseInput(supplier.Id, new DateOnly(2026, 9, 1), null, null, PaymentMethod.Cash, 0,
            [new PurchaseLineInput(Product.Id, bag.Id, 60, 580, 0, 0)]), User.Id);

        Conn = new PaymentGatewayConnection
        {
            Id = Guid.NewGuid(), CompanyId = DefaultTenant.CompanyId, Provider = PaymentProvider.Razorpay, Mode = GatewayConnectionMode.Live,
            Status = connectionEnabled ? GatewayConnectionStatus.Enabled : GatewayConnectionStatus.Draft,
            KeyIdProtected = Protector.Protect(KeyId), KeySecretProtected = Protector.Protect(KeySecret), WebhookSecretProtected = Protector.Protect(WebhookSecret),
            KeyIdHint = "7890", KeySecretHint = "3210", WebhookSecretHint = "6789", SettlementAccountId = Settlement.Id, QrValidityMinutes = 15,
            UseForPosUpi = true, UseForPaymentLinks = true, UseForCards = true, LastTestedAt = Time.Now, LastTestResult = "Success", CreatedByUserId = User.Id,
        };
        Db.PaymentGatewayConnections.Add(Conn);
        await Db.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddKeyedSingleton<IPaymentGateway>(PaymentProvider.Razorpay, Gateway);
        Registry = new PaymentGatewayRegistry(services.BuildServiceProvider());
        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Service = new PaymentGatewayService(Db, Registry, Protector, options, Feature, Time);
        Refunds = new GatewayRefundService(Db, Registry, Protector, Time);
        Webhooks = new GatewayWebhookService(Db, Registry, Protector, Service, Refunds, clock: Time);
        Connection = new PaymentGatewayConnectionService(Db, Registry, Protector, options, Time);
        Upi = new UpiPaymentService(Db, Time, null, Service);
        Sales = ListPricedSales.For(Db);
    }

    // 20 kg @ 65 = 1300 + 5% GST = 1365.
    public Task<SalesInvoice> SaleAsync(decimal paid = 0m, PaymentMethod method = PaymentMethod.Upi, Customer? customer = null, string? utr = null, Guid? account = null) =>
        Sales.CreateSaleAsync(new CreateSaleInput((customer ?? WalkIn).Id, Day, method, paid, [new SaleLineInput(Product.Id, LooseKg.Id, 20, 65, 0)], account, Utr: utr), User.Id);

    /// <summary>A sale on credit for the named customer (a walk-in cannot owe).</summary>
    public Task<SalesInvoice> CreditSaleAsync() => SaleAsync(0m, PaymentMethod.Credit, Named);

    public async Task<UpiPaymentAttempt> QrAsync(SalesInvoice sale, string? key = null) =>
        (await Service.CreateQrAsync(sale.Id, new CreateGatewayQrInput(null, key), User.Id))!;

    public async Task<PaymentLink> LinkAsync(SalesInvoice sale, decimal amount, string? key = null) =>
        (await Service.CreateLinkAsync(sale.Id, new CreatePaymentLinkInput(amount, null, key), User.Id))!;

    public Task<ApplyOutcome> ApplyAsync(UpiPaymentAttempt attempt, GatewayPaymentInfo payment, GatewayCapturedVia via = GatewayCapturedVia.Webhook) =>
        Service.ApplyGatewayPaymentAsync(Conn.Id, new GatewayPaymentSource(attempt.Id, null), payment, via);

    public Task<ApplyOutcome> ApplyAsync(PaymentLink link, GatewayPaymentInfo payment, GatewayCapturedVia via = GatewayCapturedVia.Webhook) =>
        Service.ApplyGatewayPaymentAsync(Conn.Id, new GatewayPaymentSource(null, link.Id), payment, via);

    public Task<GatewayRefund?> Request(Guid salesInvoiceId, RequestGatewayRefundInput input) => Refunds.RequestAsync(salesInvoiceId, input, User.Id);

    public async Task<WebhookResult> DeliverAsync(string body, string eventId, string? secret = null) =>
        await Webhooks.HandleAsync("razorpay", Conn.Id, System.Text.Encoding.UTF8.GetBytes(body), RazorpayPayloads.Sign(secret ?? WebhookSecret, body), eventId);

    public async Task<SalesInvoice> ReloadAsync(SalesInvoice sale)
    {
        Db.ChangeTracker.Clear();
        return await Db.SalesInvoices.AsNoTracking().SingleAsync(i => i.Id == sale.Id);
    }

    public async Task<UpiPaymentAttempt> AttemptAsync(Guid id)
    {
        Db.ChangeTracker.Clear();
        return await Db.UpiPaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    public static async Task<string> FailsAsync(Func<Task> act, string field)
    {
        var ex = await Assert.ThrowsAsync<DomainValidationException>(act);
        Assert.Equal(field, ex.Field);
        return ex.Message;
    }

    public static async Task<GatewayProblemException> ProblemAsync(Func<Task> act, int status, string code)
    {
        var ex = await Assert.ThrowsAsync<GatewayProblemException>(act);
        Assert.Equal(status, ex.Status);
        Assert.Equal(code, ex.Code);
        return ex;
    }
}
