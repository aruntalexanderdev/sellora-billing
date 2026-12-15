using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Reports;

/// <summary>
/// R1b (owner rule, 2026-12-15): in the Company view a member limited to some branches sees figures per branch, never a total across them.
/// Reports keep their own queries: <see cref="RunAsync{T}"/> runs the same query once per readable branch (and once for no branch, which gives
/// the zero top-level figures) through <see cref="BranchContext.FocusRead"/>, so the Branch query filters do the scoping exactly as in the default view.
/// All-branch members and the default (active-branch) view are unchanged.
/// </summary>
internal static class BranchSplit
{
    /// <summary>The branches to split by, or null when the reader gets the report as it is.</summary>
    public static IReadOnlyList<Guid>? Branches(SelloraDbContext db)
    {
        var c = db.BranchContext;
        if (!c.IsCompanyScope || c.AllowedBranchIds is null || c.ReadBranchIds is not { Count: > 1 } read) return null;
        return read.ToList();
    }

    public static async Task<IReadOnlyList<BranchSection<T>>> RunAsync<T>(SelloraDbContext db, IReadOnlyList<Guid> branches, Func<Task<T>> run, CancellationToken ct)
    {
        var labels = await BranchLabels.LoadAsync(db, ct);
        var sections = new List<BranchSection<T>>();
        foreach (var id in branches)
            sections.Add(new BranchSection<T>(id, labels.Code(id), labels.Name(id), await FocusAsync(db, new HashSet<Guid> { id }, run)));
        return sections.OrderBy(s => s.BranchCode ?? s.BranchName, StringComparer.Ordinal).ToList();
    }

    /// <summary>The report with no branch in scope: every figure zero, every list empty (the top level of a split report).</summary>
    public static Task<T> NoneAsync<T>(SelloraDbContext db, Func<Task<T>> run) => FocusAsync(db, new HashSet<Guid>(), run);

    private static async Task<T> FocusAsync<T>(SelloraDbContext db, IReadOnlySet<Guid> ids, Func<Task<T>> run)
    {
        var context = db.BranchContext as BranchContext
            ?? throw new InvalidOperationException("A per-branch report needs the request branch context.");
        using (context.FocusRead(ids)) return await run();
    }
}
