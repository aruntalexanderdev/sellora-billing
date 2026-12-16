using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Accounts;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Payments;

/// <summary>
/// Thread-safe in-memory gateway for the PostgreSQL gateway tests (a copy of the idea of <c>Sellora.Tests.Payments.FakePaymentGateway</c>, which this project cannot reference).
/// Signature check and event parsing delegate to the real Razorpay adapter, so webhook bodies are real Razorpay payloads. Counts the status reads per QR so a test can
/// tell how often a row was checked.
/// </summary>
public sealed class PgFakeGateway : IPaymentGateway
{
    private sealed class NoHttp : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new InvalidOperationException("The fake gateway makes no HTTP calls."); }

    private readonly RazorpayGateway real = new(new NoHttp(), NullLogger<RazorpayGateway>.Instance);
    private readonly object gate = new();
    private int sequence;
    private readonly Dictionary<string, List<GatewayPaymentInfo>> qrPayments = [];
    private readonly Dictionary<string, bool> qrClosed = [];
    private readonly Dictionary<string, GatewayPaymentInfo> payments = [];
    private readonly Dictionary<string, List<GatewayRefundResult>> refunds = [];

    public PaymentProvider Provider => PaymentProvider.Razorpay;

    /// <summary>When set, every call except signature / parse throws this kind of failure.</summary>
    public GatewayErrorKind? Failure { get; set; }

    public ConcurrentDictionary<string, int> GetQrCalls { get; } = new();
    public int Reads(string qrId) => GetQrCalls.TryGetValue(qrId, out var n) ? n : 0;
    public ConcurrentBag<string> Calls { get; } = [];
    public int CallCount(string name) => Calls.Count(c => c == name);

    private void Check(string name)
    {
        Calls.Add(name);
        if (Failure is { } kind) throw new GatewayException(kind, "fake", "The fake gateway failed.");
    }

    public GatewayLimits GetLimits() => real.GetLimits();

    public string? KeyIdPrefix(GatewayConnectionMode mode) => real.KeyIdPrefix(mode);

    public Task<GatewayTestResult> TestAsync(GatewayCredentials credentials, CancellationToken ct) => Task.FromResult(new GatewayTestResult(true, 5, null));

    public Task<GatewayQr> CreateUpiQrAsync(GatewayCredentials credentials, GatewayQrRequest request, CancellationToken ct)
    {
        Check("CreateQr");
        lock (gate)
        {
            var id = $"qr_{++sequence:D4}";
            qrPayments[id] = [];
            qrClosed[id] = false;
            return Task.FromResult(new GatewayQr(id, $"https://qr.example/{id}.png", null));
        }
    }

    public Task<GatewayQrState> GetQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        Check("GetQr");
        GetQrCalls.AddOrUpdate(providerQrId, 1, (_, n) => n + 1);
        lock (gate) return Task.FromResult(new GatewayQrState(providerQrId, qrClosed[providerQrId], qrPayments[providerQrId].ToList()));
    }

    public Task CloseQrAsync(GatewayCredentials credentials, string providerQrId, CancellationToken ct)
    {
        Check("CloseQr");
        lock (gate) qrClosed[providerQrId] = true;
        return Task.CompletedTask;
    }

    public Task<GatewayLink> CreateLinkAsync(GatewayCredentials credentials, GatewayLinkRequest request, CancellationToken ct) => throw new NotSupportedException();

    public Task<GatewayLinkState> GetLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct) => throw new NotSupportedException();

    public Task<GatewayLink?> FindLinkByReferenceAsync(GatewayCredentials credentials, string reference, CancellationToken ct) => throw new NotSupportedException();

    public Task CancelLinkAsync(GatewayCredentials credentials, string providerLinkId, CancellationToken ct) => throw new NotSupportedException();

    public Task<GatewayPaymentInfo> GetPaymentAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct)
    {
        Check("GetPayment");
        lock (gate) return Task.FromResult(payments[providerPaymentId]);
    }

    public Task<GatewayRefundResult> CreateRefundAsync(GatewayCredentials credentials, string providerPaymentId, GatewayRefundRequest request, CancellationToken ct)
    {
        Calls.Add("CreateRefund");
        lock (gate)
        {
            var result = new GatewayRefundResult($"rfnd_{++sequence:D4}", providerPaymentId, request.Amount, GatewayRefundState.Processed, request.Receipt);
            if (!refunds.TryGetValue(providerPaymentId, out var list)) refunds[providerPaymentId] = list = [];
            list.Add(result);
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<GatewayRefundResult>> ListRefundsAsync(GatewayCredentials credentials, string providerPaymentId, CancellationToken ct)
    {
        Calls.Add("ListRefunds");
        lock (gate) return Task.FromResult<IReadOnlyList<GatewayRefundResult>>(refunds.GetValueOrDefault(providerPaymentId)?.ToList() ?? []);
    }

    public bool VerifyWebhookSignature(string webhookSecret, ReadOnlySpan<byte> rawBody, string? signature) => real.VerifyWebhookSignature(webhookSecret, rawBody, signature);

    public GatewayEvent ParseEvent(ReadOnlySpan<byte> rawBody, string? eventId) => real.ParseEvent(rawBody, eventId);

    /// <summary>The customer pays the QR: the payment is recorded at the "gateway" and returned (what a status read and the webhook both report).</summary>
    public GatewayPaymentInfo PayQr(string qrId, decimal amount, string? utr, string paymentId, DateTimeOffset paidAt)
    {
        var payment = new GatewayPaymentInfo(paymentId, GatewayPaymentStatus.Captured, amount, PaymentMethod.Upi, utr, null, null, paidAt);
        lock (gate)
        {
            qrPayments[qrId].Add(payment);
            payments[paymentId] = payment;
        }
        return payment;
    }
}

/// <summary>Razorpay webhook bodies as the adapter maps them, and their signature.</summary>
public static class PgPayloads
{
    public static string QrCredited(string qrId, string paymentId, decimal rupees, string? utr)
    {
        var acquirer = utr is null ? "{}" : "{\"rrn\":\"" + utr + "\"}";
        var payment = "{\"id\":\"" + paymentId + "\",\"entity\":\"payment\",\"amount\":" + (long)(rupees * 100m) + ",\"currency\":\"INR\",\"status\":\"captured\",\"method\":\"upi\","
            + "\"captured\":true,\"notes\":[],\"acquirer_data\":" + acquirer + ",\"created_at\":1798000000}";
        return "{\"entity\":\"event\",\"event\":\"qr_code.credited\",\"payload\":{\"qr_code\":{\"entity\":{\"id\":\"" + qrId + "\",\"status\":\"active\"}},\"payment\":{\"entity\":" + payment + "}}}";
    }

    public static string Sign(string secret, string body) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));
}

/// <summary>
/// A database with an INR company, a user, a manual UPI bank account (via <see cref="UpiWorld"/>), a Razorpay settlement account and one Live, Enabled gateway connection
/// (fake adapter, controllable clock). Every service is built per DbContext, so each concurrent writer has its own connection; <see cref="NewJob"/> builds a
/// <see cref="PaymentGatewayJob"/> over a real DI container (own scope per row), as the API host does.
/// </summary>
public sealed class GatewayPgWorld : IAsyncDisposable
{
    public const string KeyId = "rzp_live_AbCdEf1234567890";
    public const string KeySecret = "sEcReTkEyVaLuE9876543210";
    public const string WebhookSecret = "wHsEcReT-0123456789";

    private readonly ServiceProvider root;
    private readonly PaymentGatewayOptions options = new() { PublicWebhookBaseUrl = "https://api.example.com", Enabled = true, JobEnabled = true };

    private GatewayPgWorld(TestDatabase database, UpiWorld upi, ManualClock clock, PgFakeGateway fake, IGatewaySecretProtector protector, Guid connectionId, Guid settlementId)
    {
        Database = database;
        Upi = upi;
        Clock = clock;
        Fake = fake;
        Protector = protector;
        ConnectionId = connectionId;
        SettlementId = settlementId;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<CompanyContext>();
        services.AddScoped<ICompanyContext>(sp => sp.GetRequiredService<CompanyContext>());
        services.AddScoped<BranchContext>();
        services.AddScoped<IBranchContext>(sp => sp.GetRequiredService<BranchContext>());
        services.AddDbContext<SelloraDbContext>(o => o.UseNpgsql(database.ConnectionString));
        services.AddSingleton(protector);
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
        services.AddKeyedSingleton<IPaymentGateway>(PaymentProvider.Razorpay, fake);
        services.AddScoped<PaymentGatewayRegistry>();
        services.AddScoped<IPaymentGatewayService, PaymentGatewayService>();
        services.AddScoped<IGatewayRefundService, GatewayRefundService>();
        services.AddScoped<IGatewayWebhookService, GatewayWebhookService>();
        root = services.BuildServiceProvider();
        Registry = new PaymentGatewayRegistry(root);
    }

    public TestDatabase Database { get; }
    public UpiWorld Upi { get; }
    public ManualClock Clock { get; }
    public PgFakeGateway Fake { get; }
    public IGatewaySecretProtector Protector { get; }
    public PaymentGatewayRegistry Registry { get; }
    public Guid ConnectionId { get; }
    public Guid SettlementId { get; }
    public Guid UserId => Upi.UserId;

    public static async Task<GatewayPgWorld> CreateAsync(TestDatabase database)
    {
        var upi = await UpiWorld.SeedAsync(database);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var protector = new GatewaySecretProtector(new EphemeralDataProtectionProvider());
        Guid settlementId, connectionId = Guid.NewGuid();
        await using (var db = database.CreateDbContext())
        {
            var settlement = await new FinancialAccountService(db).CreateAsync(
                new CreateAccountInput("Razorpay settlement", FinancialAccountKind.Bank, null, 0m, new DateOnly(2026, 1, 1)), upi.UserId);
            settlementId = settlement.Id;
            // the catalogue rows come from the migration; Razorpay is offered for this company's tests
            await db.PaymentGatewayCatalogItems.Where(i => i.Provider == PaymentProvider.Razorpay).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsOffered, true));
            db.PaymentGatewayConnections.Add(new PaymentGatewayConnection
            {
                Id = connectionId, CompanyId = Sellora.Domain.Companies.DefaultTenant.CompanyId, Provider = PaymentProvider.Razorpay, Mode = GatewayConnectionMode.Live,
                Status = GatewayConnectionStatus.Enabled, KeyIdProtected = protector.Protect(KeyId), KeySecretProtected = protector.Protect(KeySecret),
                WebhookSecretProtected = protector.Protect(WebhookSecret), KeyIdHint = "7890", KeySecretHint = "3210", WebhookSecretHint = "6789",
                SettlementAccountId = settlementId, QrValidityMinutes = 15, UseForPosUpi = true, UseForPaymentLinks = true, UseForCards = true,
                LastTestedAt = clock.GetUtcNow(), LastTestResult = "Success", CreatedByUserId = upi.UserId,
            });
            await db.SaveChangesAsync();
        }
        return new GatewayPgWorld(database, upi, clock, new PgFakeGateway(), protector, connectionId, settlementId);
    }

    public PaymentGatewayService Gateway(SelloraDbContext db) =>
        new(db, Registry, Protector, Microsoft.Extensions.Options.Options.Create(options), null, Clock);

    public GatewayRefundService Refunds(SelloraDbContext db) => new(db, Registry, Protector, Clock);

    public GatewayWebhookService Webhooks(SelloraDbContext db) => new(db, Registry, Protector, Gateway(db), Refunds(db), clock: Clock);

    /// <summary>The manual (shop QR) UPI service, wired to the gateway service the way the API does (a fallback closes the gateway QR).</summary>
    public UpiPaymentService Manual(SelloraDbContext db) => new(db, Clock, null, Gateway(db));

    public PaymentGatewayJob NewJob() => new(root.GetRequiredService<IServiceScopeFactory>(), Microsoft.Extensions.Options.Options.Create(options), Clock, NullLogger<PaymentGatewayJob>.Instance);

    /// <summary>An unpaid sale of <paramref name="total"/> with a Pending gateway QR for the whole due.</summary>
    public async Task<(Guid InvoiceId, UpiPaymentAttempt Attempt)> NewQrAsync(decimal total = 1000m)
    {
        var invoiceId = await Upi.AddInvoiceAsync(Database, total);
        await using var db = Database.CreateDbContext();
        var attempt = (await Gateway(db).CreateQrAsync(invoiceId, new CreateGatewayQrInput(null, null), UserId))!;
        return (invoiceId, attempt);
    }

    /// <summary>The customer pays the QR at the gateway (not yet reported to Sellora).</summary>
    public GatewayPaymentInfo Pay(UpiPaymentAttempt attempt, decimal amount, string paymentId, string? utr = UpiWorld.Utr1) =>
        Fake.PayQr(attempt.ProviderQrId!, amount, utr, paymentId, Clock.GetUtcNow());

    public async Task<ApplyOutcome> ApplyAsync(UpiPaymentAttempt attempt, GatewayPaymentInfo payment, GatewayCapturedVia via = GatewayCapturedVia.Webhook)
    {
        await using var db = Database.CreateDbContext();
        return await Gateway(db).ApplyGatewayPaymentAsync(ConnectionId, new GatewayPaymentSource(attempt.Id, null), payment, via);
    }

    public (byte[] Body, string Signature) Signed(string body) => (Encoding.UTF8.GetBytes(body), PgPayloads.Sign(WebhookSecret, body));

    public async ValueTask DisposeAsync() => await root.DisposeAsync();
}

/// <summary>The G2..G10 queries of the payment gateway validation script (the shipped file, not a copy): each must return no rows.</summary>
public static class GatewayValidation
{
    public static List<(string Id, string Sql)> Statements()
    {
        var path = BackfillScript.RepoPath("backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", "20261215083037_AddPaymentGateway.validation.sql");
        var result = new List<(string, string)>();
        var current = new List<string>();
        foreach (var raw in File.ReadAllText(path).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.TrimStart().StartsWith("--")) continue;
            if (line.Trim().Equals("BEGIN;", StringComparison.OrdinalIgnoreCase)) break; // the unique-index smoke test follows: not a zero-row query
            if (string.IsNullOrWhiteSpace(line) && current.Count == 0) continue;
            current.Add(line);
            if (!line.TrimEnd().EndsWith(';')) continue;
            result.Add(($"stmt#{result.Count + 1}", string.Join('\n', current)));
            current.Clear();
        }
        Assert.Empty(current);
        // statement 1 is G1 (row counts, reported not asserted); the rest (G1b x2, G2..G10) return no rows
        Assert.StartsWith("SELECT 'SalesPayments' t", result[0].Item2);
        return result.Skip(1).ToList();
    }

    public static async Task AssertCleanAsync(TestDatabase database, string when)
    {
        var statements = Statements();
        Assert.True(statements.Count >= 11, $"Only {statements.Count} validation statements parsed (expected G1b x2, G2..G10 = 11).");
        foreach (var (id, sql) in statements)
        {
            await using var connection = new Npgsql.NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync();
            await using var command = new Npgsql.NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i)))));
            Assert.True(rows.Count == 0, $"{when}: validation {id} returned {rows.Count} row(s): {string.Join(" | ", rows.Take(5))}\n{sql}");
        }
    }
}
