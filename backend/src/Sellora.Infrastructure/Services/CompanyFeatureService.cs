using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Features;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Optional per-company features (GS-D12). Reads use an explicit CompanyId (the same code serves company requests and the platform console,
/// which has no company context). The enabled set is cached per company in the shared <see cref="IMemoryCache"/> (Size 1, 30 s) and removed on toggle.
/// </summary>
public sealed class CompanyFeatureService(SelloraDbContext db, CompanyContext companyContext, IMemoryCache cache) : ICompanyFeatureService
{
    public static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    private static readonly string[] CompanyFilter = [CompanyQueryFilter.Name];

    public static string CacheKey(Guid companyId) => $"company-features:{companyId:N}";

    public async Task<bool> IsEnabledAsync(Guid companyId, string code, CancellationToken ct = default) =>
        (await GetEnabledAsync(companyId, ct)).Contains(code, StringComparer.Ordinal);

    public async Task<IReadOnlyList<string>> GetEnabledAsync(Guid companyId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey(companyId), out IReadOnlyList<string>? hit) && hit is not null) return hit;

        var codes = await db.CompanyFeatures.IgnoreQueryFilters(CompanyFilter).AsNoTracking()
            .Where(f => f.CompanyId == companyId && f.IsEnabled)
            .Select(f => f.FeatureCode).ToListAsync(ct);
        IReadOnlyList<string> enabled = codes.Where(CompanyFeatureCatalog.IsKnown).OrderBy(c => c, StringComparer.Ordinal).ToList();
        cache.Set(CacheKey(companyId), enabled, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = CacheTtl });
        return enabled;
    }

    public async Task<IReadOnlyList<CompanyFeatureState>?> ListAsync(Guid companyId, CancellationToken ct = default)
    {
        if (!await db.Companies.AsNoTracking().AnyAsync(c => c.Id == companyId, ct)) return null;
        var rows = await db.CompanyFeatures.IgnoreQueryFilters(CompanyFilter).AsNoTracking()
            .Where(f => f.CompanyId == companyId).ToListAsync(ct);
        return CompanyFeatureCatalog.All.Select(def =>
        {
            var row = rows.FirstOrDefault(r => r.FeatureCode == def.Code);
            return new CompanyFeatureState(def.Code, def.Label, def.Description, row?.IsEnabled ?? false, row?.UpdatedAt, row?.UpdatedByUserId);
        }).ToList();
    }

    public async Task<CompanyFeatureOutcome> SetAsync(
        Guid companyId, string code, bool enabled, string reason, Guid actorUserId, string? correlationId = null, CancellationToken ct = default)
    {
        var cleanReason = (reason ?? string.Empty).Trim();
        if (cleanReason.Length == 0) throw new DomainValidationException("reason", "A reason is required.");
        if (cleanReason.Length > 500) throw new DomainValidationException("reason", "The reason must be at most 500 characters.");
        if (!CompanyFeatureCatalog.IsKnown(code)) throw new DomainValidationException("code", "Unknown feature code.");

        await using var transaction = await StockLocks.BeginAsync(db, ct);
        if (db.Database.IsRelational())
        {
            await db.Database
                .SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"Companies\" WHERE \"Id\" = {companyId} FOR UPDATE")
                .ToListAsync(ct);
        }
        if (!await db.Companies.AnyAsync(c => c.Id == companyId, ct)) return CompanyFeatureOutcome.NotFound;

        var row = await db.CompanyFeatures.IgnoreQueryFilters(CompanyFilter)
            .SingleOrDefaultAsync(f => f.CompanyId == companyId && f.FeatureCode == code, ct);
        var current = row?.IsEnabled ?? false;
        if (current == enabled) return CompanyFeatureOutcome.Unchanged;

        // AC2: the payment gateway can be switched on only while the platform offers at least one gateway that has an adapter.
        if (enabled && code == CompanyFeatureCatalog.PaymentGateway)
        {
            var offered = await db.PaymentGatewayCatalogItems.AsNoTracking().Where(i => i.IsOffered).Select(i => i.Provider).ToListAsync(ct);
            if (!offered.Any(p => Payments.PaymentGatewayRegistry.ImplementedProviders.Contains(p)))
            {
                throw new DomainValidationException("code", "No payment gateway is offered. Offer a gateway in Payment gateways first.");
            }
        }

        // A platform session has no company context: the new row carries its CompanyId explicitly (the scoped context is not mutated).
        var now = DateTimeOffset.UtcNow;
        if (row is null)
        {
            db.CompanyFeatures.Add(new CompanyFeature
            {
                Id = Guid.NewGuid(), CompanyId = companyId, FeatureCode = code, IsEnabled = enabled,
                CreatedAt = now, UpdatedAt = now, UpdatedByUserId = actorUserId,
            });
        }
        else
        {
            row.IsEnabled = enabled;
            row.UpdatedAt = now;
            row.UpdatedByUserId = actorUserId;
        }

        PlatformAuditLog.Append(db, PlatformAuditActions.CompanyFeatureChanged, PlatformAuditTargets.Company, companyId, actorUserId,
            companyId, cleanReason, new { FeatureCode = code, IsEnabled = current }, new { FeatureCode = code, IsEnabled = enabled }, correlationId);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        cache.Remove(CacheKey(companyId));
        return CompanyFeatureOutcome.Changed;
    }
}
