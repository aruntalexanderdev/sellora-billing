using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data;

/// <summary>R3b: the three seeded price-level labels every company has. The AddPriceLevels migration seeds existing companies; this covers new companies and databases created without migrations.</summary>
public static class PriceLevelSeeder
{
    /// <summary>Adds the three label rows for a brand-new company (no query: the company has none).</summary>
    public static void AddFor(SelloraDbContext db, Guid companyId)
    {
        foreach (var label in Defaults(companyId)) db.PriceLevels.Add(label);
    }

    /// <summary>Idempotent: adds only the missing labels for the company the context is scoped to.</summary>
    public static async Task EnsureAsync(SelloraDbContext db, Guid companyId, CancellationToken ct)
    {
        var existing = await db.PriceLevels.Where(l => l.CompanyId == companyId).Select(l => l.Code).ToListAsync(ct);
        var missing = Defaults(companyId).Where(l => !existing.Contains(l.Code)).ToList();
        if (missing.Count == 0) return;
        db.PriceLevels.AddRange(missing);
        await db.SaveChangesAsync(ct);
    }

    private static IEnumerable<PriceLevelLabel> Defaults(Guid companyId) =>
    [
        new() { CompanyId = companyId, Code = PriceLevel.Retail, Name = "Retail", SortOrder = 1 },
        new() { CompanyId = companyId, Code = PriceLevel.Wholesale, Name = "Wholesale", SortOrder = 2 },
        new() { CompanyId = companyId, Code = PriceLevel.Special, Name = "Special", SortOrder = 3 },
    ];
}
