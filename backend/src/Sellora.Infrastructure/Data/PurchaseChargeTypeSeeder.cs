using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data;

/// <summary>R3c: the four seeded purchase charge types every company has (Freight, LoadingUnloading, Packing, Other; Other is a system type). The AddMarginTools migration seeds existing companies; this covers new companies and databases created without migrations. Same pattern as <see cref="PriceLevelSeeder"/>.</summary>
public static class PurchaseChargeTypeSeeder
{
    /// <summary>Adds the four type rows for a brand-new company (no query: the company has none).</summary>
    public static void AddFor(SelloraDbContext db, Guid companyId)
    {
        foreach (var type in Defaults(companyId)) db.PurchaseChargeTypes.Add(type);
    }

    /// <summary>Idempotent: adds only the missing types for the company the context is scoped to.</summary>
    public static async Task EnsureAsync(SelloraDbContext db, Guid companyId, CancellationToken ct)
    {
        var existing = await db.PurchaseChargeTypes.Where(t => t.CompanyId == companyId).Select(t => t.Code).ToListAsync(ct);
        var missing = Defaults(companyId).Where(t => !existing.Contains(t.Code)).ToList();
        if (missing.Count == 0) return;
        db.PurchaseChargeTypes.AddRange(missing);
        await db.SaveChangesAsync(ct);
    }

    private static IEnumerable<PurchaseChargeType> Defaults(Guid companyId) =>
    [
        new() { Id = Guid.NewGuid(), CompanyId = companyId, Code = "Freight", Name = "Freight", SortOrder = 1 },
        new() { Id = Guid.NewGuid(), CompanyId = companyId, Code = "LoadingUnloading", Name = "Loading / Unloading", SortOrder = 2 },
        new() { Id = Guid.NewGuid(), CompanyId = companyId, Code = "Packing", Name = "Packing", SortOrder = 3 },
        new() { Id = Guid.NewGuid(), CompanyId = companyId, Code = "Other", Name = "Other", IsSystem = true, SortOrder = 4 },
    ];
}
