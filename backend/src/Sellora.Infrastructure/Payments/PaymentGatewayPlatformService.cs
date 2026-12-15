using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Payments;

/// <summary>Platform console: which gateways are offered (PG-D12, AC1) and the per-company overview. Never touches keys. Runs without a company context.</summary>
public sealed class PaymentGatewayPlatformService(SelloraDbContext db, PaymentGatewayRegistry registry, TimeProvider? clock = null) : IPaymentGatewayPlatformService
{
    private static string Label(PaymentProvider p) => p switch
    {
        PaymentProvider.Razorpay => "Razorpay",
        PaymentProvider.Cashfree => "Cashfree",
        PaymentProvider.PhonePe => "PhonePe PG",
        _ => p.ToString(),
    };

    private static IEnumerable<PaymentProvider> Providers => Enum.GetValues<PaymentProvider>().Where(p => p != PaymentProvider.Manual);

    public async Task<IReadOnlyList<PlatformGatewayCatalogRow>> ListCatalogAsync(CancellationToken ct = default)
    {
        var rows = await db.PaymentGatewayCatalogItems.AsNoTracking().ToListAsync(ct);
        return Providers.Select(p => new PlatformGatewayCatalogRow(
            p, Label(p), rows.FirstOrDefault(r => r.Provider == p)?.IsOffered == true && registry.IsImplemented(p), !registry.IsImplemented(p))).ToList();
    }

    public async Task SetOfferedAsync(PaymentProvider provider, bool isOffered, string reason, Guid actorUserId, string? correlationId, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(provider) || provider == PaymentProvider.Manual || !registry.IsImplemented(provider))
        {
            throw new DomainValidationException("Provider", "This gateway is planned and cannot be offered yet.");
        }
        var cleanReason = (reason ?? string.Empty).Trim();
        if (cleanReason.Length == 0) throw new DomainValidationException("Reason", "A reason is required.");
        if (cleanReason.Length > 500) throw new DomainValidationException("Reason", "The reason must be at most 500 characters.");

        await using var tx = await StockLocks.BeginAsync(db, ct);
        var row = await db.PaymentGatewayCatalogItems.SingleOrDefaultAsync(i => i.Provider == provider, ct);
        var current = row?.IsOffered ?? false;
        if (current == isOffered) return;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (row is null) db.PaymentGatewayCatalogItems.Add(new PaymentGatewayCatalogItem { Provider = provider, IsOffered = isOffered, UpdatedAt = now, UpdatedByUserId = actorUserId });
        else { row.IsOffered = isOffered; row.UpdatedAt = now; row.UpdatedByUserId = actorUserId; }
        PlatformAuditLog.Append(db, PlatformAuditActions.PaymentGatewayOfferedChanged, PlatformAuditTargets.PaymentGatewayCatalogItem, GuidFor(provider), actorUserId, null,
            cleanReason, new { Provider = provider.ToString(), IsOffered = current }, new { Provider = provider.ToString(), IsOffered = isOffered }, correlationId);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    // PlatformAuditEvents.TargetId is a Guid; the provider has none, so a stable id is derived from its name.
    private static Guid GuidFor(PaymentProvider provider) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("payment-gateway:" + provider)));

    public async Task<IReadOnlyList<PlatformGatewayCompanyRow>> ListCompaniesAsync(string? search, CancellationToken ct = default)
    {
        var companies = db.Companies.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            companies = companies.Where(c => c.Name.ToLower().Contains(s));
        }
        var list = await companies.OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var ids = list.Select(c => c.Id).ToList();

        var enabled = (await db.CompanyFeatures.IgnoreQueryFilters(GatewaySupport.CompanyFilter).AsNoTracking()
            .Where(f => f.FeatureCode == CompanyFeatureCatalog.PaymentGateway && f.IsEnabled && ids.Contains(f.CompanyId)).Select(f => f.CompanyId).ToListAsync(ct)).ToHashSet();
        var connections = (await db.PaymentGatewayConnections.IgnoreQueryFilters(GatewaySupport.CompanyFilter).AsNoTracking()
            .Where(c => ids.Contains(c.CompanyId)).ToListAsync(ct)).ToDictionary(c => c.CompanyId);

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var payments = await db.GatewayPayments.IgnoreQueryFilters(GatewaySupport.CompanyFilter).AsNoTracking()
            .Where(g => g.PaidAt >= monthStart && ids.Contains(g.CompanyId)).GroupBy(g => g.CompanyId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var paymentCounts = payments.ToDictionary(x => x.Key, x => x.Count);

        var rows = new List<PlatformGatewayCompanyRow>();
        foreach (var c in list)
        {
            connections.TryGetValue(c.Id, out var conn);
            var open = conn is null ? 0 : (await GatewaySupport.CountOpenItemsAsync(db, conn.Id, true, ct)).Total;
            rows.Add(new PlatformGatewayCompanyRow(
                c.Id, c.Name, enabled.Contains(c.Id), conn?.Provider, conn?.Mode, conn?.Status, conn?.LastWebhookAt,
                conn?.LastWebhookFailedAt is { } failed && (conn.LastWebhookAt is null || failed > conn.LastWebhookAt),
                paymentCounts.GetValueOrDefault(c.Id), open));
        }
        return rows;
    }
}
