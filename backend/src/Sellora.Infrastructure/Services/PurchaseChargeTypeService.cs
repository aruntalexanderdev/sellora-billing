using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>R3c-DQ10: charge type masters (Freight, LoadingUnloading, Packing, Other seeded). Names are snapshotted onto charges, so a rename never rewrites history.</summary>
public partial class PurchaseChargeTypeService(SelloraDbContext db) : IPurchaseChargeTypeService
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex CodePattern();

    public async Task<PurchaseChargeType> CreateAsync(string code, string name, short sortOrder, CancellationToken ct = default)
    {
        var (cleanCode, cleanName) = Clean(code, name);
        await EnsureUniqueAsync(cleanCode, cleanName, null, ct);
        var type = new PurchaseChargeType { Id = Guid.NewGuid(), Code = cleanCode, Name = cleanName, SortOrder = sortOrder };
        db.PurchaseChargeTypes.Add(type);
        await db.SaveChangesAsync(ct);
        return type;
    }

    public async Task<PurchaseChargeType?> UpdateAsync(Guid id, string code, string name, bool isActive, short sortOrder, CancellationToken ct = default)
    {
        var type = await db.PurchaseChargeTypes.SingleOrDefaultAsync(t => t.Id == id, ct);
        if (type is null) return null;
        var (cleanCode, cleanName) = Clean(code, name);

        if (type.IsSystem)
        {
            if (cleanCode != type.Code || cleanName != type.Name || !isActive || sortOrder != type.SortOrder)
            {
                throw new DomainValidationException("name", $"The {type.Name} charge type is fixed and cannot be changed.");
            }
            return type;
        }
        if (!string.Equals(cleanCode, type.Code, StringComparison.Ordinal)) throw new DomainValidationException("code", "The code of a charge type cannot change.");
        await EnsureUniqueAsync(cleanCode, cleanName, type.Id, ct);
        type.Name = cleanName;
        type.IsActive = isActive;
        type.SortOrder = sortOrder;
        await db.SaveChangesAsync(ct);
        return type;
    }

    private static (string Code, string Name) Clean(string code, string name)
    {
        var c = code?.Trim() ?? "";
        var n = name?.Trim() ?? "";
        if (c.Length == 0) throw new DomainValidationException("code", "Enter a code.");
        if (c.Length > 32 || !CodePattern().IsMatch(c)) throw new DomainValidationException("code", "The code must start with a letter and use letters, digits or underscores (at most 32).");
        if (n.Length == 0) throw new DomainValidationException("name", "Enter a name.");
        if (n.Length > 60) throw new DomainValidationException("name", "The name must be at most 60 characters.");
        return (c, n);
    }

    private async Task EnsureUniqueAsync(string code, string name, Guid? except, CancellationToken ct)
    {
        var lowerCode = code.ToLower();
        var lowerName = name.ToLower();
        if (await db.PurchaseChargeTypes.AnyAsync(t => t.Id != except && t.Code.ToLower() == lowerCode, ct)) throw new DomainValidationException("code", "This code is already used.");
        if (await db.PurchaseChargeTypes.AnyAsync(t => t.Id != except && t.Name.ToLower() == lowerName, ct)) throw new DomainValidationException("name", "This name is already used.");
    }
}
