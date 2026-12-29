using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Read side of the bell. One visibility predicate (spec "Read-time visibility query"): company, published, not revoked, within retention (open actions
/// never expire), not expired, not the actor, not excluded, and an audience row matching a bucket of the user's access (wide codes by <c>PermissionCode</c>, keys by
/// <c>AudienceKey</c>, each bucket with its "since"). Written as a bucketed OR in LINQ so it runs on PostgreSQL and on InMemory. The bell adds the
/// read-all watermark and the per-user read marks; pending actions and by-id lookups do not (NT-D45).
/// </summary>
public sealed class NotificationService(SelloraDbContext db, INotificationAccessService access, IBranchContext branches) : INotificationService
{
    public const int MaxPageSize = 100;
    public const int TotalCap = 1000;
    public const int BadgeCap = 100;
    public const int MaxBatch = 200;
    public const int PendingItemsPerGroup = 5;
    /// <summary>Fallback when the company has no settings row (NT-D31). The setting itself is <c>BusinessSettings.NotificationRetentionDays</c>, 7-365 (NT-D49).</summary>
    public const int DefaultRetentionDays = 90;

    private sealed record Scope(NotificationAccess Access, DateTimeOffset Now, int RetentionDays);

    // ------------------------------------------------------------------ queries

    public async Task<NotificationPage> ListAsync(string? tab, int page, int pageSize, CancellationToken ct = default)
    {
        var t = NotificationTabs.Parse(tab);
        if (page < 1) throw new DomainValidationException("page", "Page must be at least 1.");
        if (pageSize < 1 || pageSize > MaxPageSize) throw new DomainValidationException("pageSize", $"Page size must be between 1 and {MaxPageSize}.");

        var scope = await ScopeAsync(ct);
        if (scope is null) return new NotificationPage([], 0, page, pageSize);

        var query = ApplyTab(await BellAsync(scope, ct), t);
        var total = await query.Select(n => n.Id).Take(TotalCap).CountAsync(ct);
        var rows = await Ordered(query).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync(ct);
        var labels = await LoadBranchLabelsAsync(rows.SelectMany(BranchIds).Distinct().ToList(), ct);
        return new NotificationPage(rows.Select(n => ToItem(n, labels)).ToList(), total, page, pageSize);
    }

    public async Task<NotificationItem?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(ct);
        if (scope is null) return null;
        var row = await Visible(scope).Where(n => n.Id == id).AsNoTracking().SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var labels = await LoadBranchLabelsAsync(BranchIds(row).ToList(), ct);
        return ToItem(row, labels);
    }

    public async Task<NotificationCounts> UnreadCountAsync(CancellationToken ct = default)
    {
        var scope = await ScopeAsync(ct);
        if (scope is null) return new NotificationCounts(0, 0, null);
        var bell = await BellAsync(scope, ct);
        // Action items sort first, so the capped window counts open actions exactly up to the cap.
        var window = await Ordered(bell).Select(n => n.IsOpen).Take(BadgeCap).ToListAsync(ct);
        var latest = window.Count == 0 ? null : await bell.MaxAsync(n => (DateTimeOffset?)n.PublishedAt, ct);
        return new NotificationCounts(window.Count, window.Count(open => open), latest);
    }

    public async Task<PendingActionsResult> GetPendingActionsAsync(CancellationToken ct = default)
    {
        var scope = await ScopeAsync(ct);
        if (scope is null) return new PendingActionsResult(0, []);

        var open = Visible(scope).Where(n => n.IsOpen && n.ActionType != null);
        var counts = await open.GroupBy(n => n.ActionType!).Select(g => new { ActionType = g.Key, Count = g.Count() }).ToListAsync(ct);

        var groups = new List<PendingActionGroup>();
        foreach (var c in counts.OrderBy(c => c.ActionType, StringComparer.Ordinal))
        {
            var type = c.ActionType;
            var items = await open.Where(n => n.ActionType == type).OrderByDescending(n => n.PublishedAt).ThenByDescending(n => n.Id)
                .Take(PendingItemsPerGroup).AsNoTracking()
                .Select(n => new { n.Id, n.DocumentType, n.DocumentId, n.DocumentNo, n.BranchId, n.PublishedAt })
                .ToListAsync(ct);
            var labels = await LoadBranchLabelsAsync(items.Where(i => i.BranchId != null).Select(i => i.BranchId!.Value).Distinct().ToList(), ct);
            groups.Add(new PendingActionGroup(type, c.Count, items.Select(i => new PendingActionItem(
                i.Id, i.DocumentType, i.DocumentId, i.DocumentNo, i.BranchId,
                i.BranchId is { } b && labels.TryGetValue(b, out var l) ? l.Name : null, i.PublishedAt)).ToList()));
        }
        return new PendingActionsResult(groups.Sum(g => g.Count), groups);
    }

    public async Task<NotificationTarget?> CheckTargetAsync(Guid id, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(ct);
        if (scope is null) return null;
        var n = await Visible(scope).Where(x => x.Id == id).AsNoTracking()
            .Select(x => new { x.DocumentType, x.DocumentId, x.BranchId, x.RelatedBranchIds }).SingleOrDefaultAsync(ct);
        if (n is null) return null;
        if (n.DocumentType is null || n.DocumentId is not { } docId) return new NotificationTarget(NotificationTargetStatus.Ok, null, null, null);

        // Existence ignores the branch read filter (the notification's branch may differ from the working branch); access is checked explicitly.
        var (exists, involved) = await FindDocumentAsync(n.DocumentType, docId, ct);
        if (!exists) return new NotificationTarget(NotificationTargetStatus.NotFound, n.DocumentType, docId, null);

        if (involved.Count > 0 && !involved.Any(branches.CanAccess))
        {
            return new NotificationTarget(NotificationTargetStatus.NoAccess, n.DocumentType, docId, null);
        }

        var switchTo = SwitchTarget(n.BranchId, involved);
        return new NotificationTarget(NotificationTargetStatus.Ok, n.DocumentType, docId, switchTo);
    }

    /// <summary>The branch to work in to open the document: none when the active branch already sees it; else the label branch when
    /// accessible; else an accessible involved branch, preferring the destination (involved lists it last) — a destination-only user
    /// must not land on a consignment/transfer page under a branch the read filter hides it from.</summary>
    private Guid? SwitchTarget(Guid? labelBranchId, IReadOnlyList<Guid> involved)
    {
        if (involved.Count == 0) return null; // company-wide master data
        var active = branches.ActiveBranchId;
        if (active is { } a && involved.Contains(a) && branches.CanAccess(a)) return null;
        if (labelBranchId is { } label && involved.Contains(label) && branches.CanAccess(label)) return label;
        return Enumerable.Reverse(involved).Where(branches.CanAccess).Select(x => (Guid?)x).FirstOrDefault();
    }

    // ------------------------------------------------------------------ read state

    public async Task<bool> MarkReadAsync(Guid id, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(ct);
        if (scope is null) return false;
        if (!await Visible(scope).AnyAsync(n => n.Id == id, ct)) return false;
        await InsertReadsAsync(scope.Access, [id], ct);
        return true;
    }

    public async Task MarkReadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0) throw new DomainValidationException("ids", "Select at least one notification.");
        if (distinct.Length > MaxBatch) throw new DomainValidationException("ids", $"At most {MaxBatch} notifications can be marked read at once.");

        var scope = await ScopeAsync(ct);
        if (scope is null) return;
        var visible = await Visible(scope).Where(n => distinct.Contains(n.Id)).Select(n => n.Id).ToListAsync(ct);
        await InsertReadsAsync(scope.Access, visible, ct);
    }

    public async Task ReadAllAsync(DateTimeOffset? upTo, CancellationToken ct = default)
    {
        var a = await access.GetCurrentAsync(ct);
        if (a.IsEmpty && a.UserId == Guid.Empty) return;
        var now = DateTimeOffset.UtcNow;
        var mark = upTo is { } u && u < now ? u : now;

        for (var attempt = 0; ; attempt++)
        {
            var state = await db.NotificationReadStates.SingleOrDefaultAsync(s => s.UserId == a.UserId, ct);
            if (state is null)
            {
                db.NotificationReadStates.Add(new NotificationReadState { CompanyId = a.CompanyId, UserId = a.UserId, ReadAllBefore = mark });
            }
            else if (mark > state.ReadAllBefore)
            {
                state.ReadAllBefore = mark;
            }
            else
            {
                return;
            }

            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // Two concurrent first read-alls: the other insert won; retry as an update.
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task InsertReadsAsync(NotificationAccess a, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        var already = await db.NotificationReads.Where(r => r.UserId == a.UserId && ids.Contains(r.NotificationId)).Select(r => r.NotificationId).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var id in ids.Except(already))
        {
            db.NotificationReads.Add(new NotificationRead { CompanyId = a.CompanyId, UserId = a.UserId, NotificationId = id, ReadAt = now });
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // A concurrent mark of the same item: idempotent, so the mark exists either way.
            db.ChangeTracker.Clear();
        }
    }

    // ------------------------------------------------------------------ predicate

    private async Task<Scope?> ScopeAsync(CancellationToken ct)
    {
        var a = await access.GetCurrentAsync(ct);
        if (a.IsEmpty) return null;
        // AC42: read on every request (one tiny query, company-filtered), never cached, so a change applies immediately.
        var days = await db.BusinessSettings.AsNoTracking().Select(s => (int?)s.NotificationRetentionDays).FirstOrDefaultAsync(ct);
        return new Scope(a, DateTimeOffset.UtcNow, days ?? DefaultRetentionDays);
    }

    /// <summary>Everything the user may see regardless of read state.</summary>
    private IQueryable<Notification> Visible(Scope scope)
    {
        var me = scope.Access.UserId;
        var now = scope.Now;
        var cutoff = now.AddDays(-scope.RetentionDays);

        var audience = Or(
            scope.Access.WideBuckets.Select(b => WideBucket(b.Items, b.Since))
                .Concat(scope.Access.KeyBuckets.Select(b => KeyBucket(b.Items, b.Since))));
        var audienceIds = db.NotificationAudiences.Where(audience).Select(a => a.NotificationId);

        return db.Notifications.Where(n =>
            n.PublishedAt <= now && n.RevokedAt == null
            && (n.IsOpen || n.PublishedAt >= cutoff)
            // NT-D10: a closed Action item is gone for everyone; the FYI raised with the closing action takes its place.
            && (n.Kind != NotificationKinds.Action || n.IsOpen)
            && (n.ExpiresAt == null || n.ExpiresAt > now)
            && (n.ActorUserId == null || n.ActorUserId != me)
            && !n.ExcludedUserIds.Contains(me)
            && audienceIds.Contains(n.Id));
    }

    /// <summary>Visible and unread: after the read-all watermark and without a read mark.</summary>
    private async Task<IQueryable<Notification>> BellAsync(Scope scope, CancellationToken ct)
    {
        var me = scope.Access.UserId;
        var watermark = await db.NotificationReadStates.Where(s => s.UserId == me).Select(s => (DateTimeOffset?)s.ReadAllBefore).SingleOrDefaultAsync(ct)
            ?? DateTimeOffset.MinValue;
        return Visible(scope).Where(n => n.PublishedAt > watermark && !db.NotificationReads.Any(r => r.UserId == me && r.NotificationId == n.Id));
    }

    private static IQueryable<Notification> Ordered(IQueryable<Notification> q) =>
        q.OrderByDescending(n => n.IsOpen).ThenByDescending(n => n.PublishedAt).ThenByDescending(n => n.Id);

    private static IQueryable<Notification> ApplyTab(IQueryable<Notification> q, string tab) => tab switch
    {
        NotificationTabs.Action => q.Where(n => n.Kind == NotificationKinds.Action && n.IsOpen),
        NotificationTabs.Stock => q.Where(n => n.Category == NotificationCategories.Stock),
        NotificationTabs.Purchase => q.Where(n => n.Category == NotificationCategories.Purchase),
        NotificationTabs.Masters => q.Where(n => n.Category == NotificationCategories.Masters),
        NotificationTabs.Announcements => q.Where(n => n.Category == NotificationCategories.Announcements),
        _ => q,
    };

    // The captured arrays/instants become query parameters (one OR term per bucket), not inlined constants.
    private static Expression<Func<NotificationAudience, bool>> WideBucket(string[] codes, DateTimeOffset since) =>
        a => a.PermissionCode != null && codes.Contains(a.PermissionCode) && a.PublishedAt >= since;

    private static Expression<Func<NotificationAudience, bool>> KeyBucket(string[] keys, DateTimeOffset since) =>
        a => keys.Contains(a.AudienceKey) && a.PublishedAt >= since;

    private static Expression<Func<NotificationAudience, bool>> Or(IEnumerable<Expression<Func<NotificationAudience, bool>>> terms)
    {
        var parameter = Expression.Parameter(typeof(NotificationAudience), "a");
        Expression? body = null;
        foreach (var term in terms)
        {
            var replaced = new ParameterReplacer(term.Parameters[0], parameter).Visit(term.Body)!;
            body = body is null ? replaced : Expression.OrElse(body, replaced);
        }
        return Expression.Lambda<Func<NotificationAudience, bool>>(body ?? Expression.Constant(false), parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    // ------------------------------------------------------------------ mapping / lookups

    private static IEnumerable<Guid> BranchIds(Notification n) =>
        (n.BranchId is { } b ? new[] { b } : []).Concat(n.RelatedBranchIds).Distinct();

    private async Task<Dictionary<Guid, NotificationBranchLabel>> LoadBranchLabelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = await db.Branches.AsNoTracking().Where(b => ids.Contains(b.Id)).Select(b => new NotificationBranchLabel(b.Id, b.Code, b.Name)).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id);
    }

    private static NotificationItem ToItem(Notification n, IReadOnlyDictionary<Guid, NotificationBranchLabel> labels) => new(
        n.Id, n.Type, n.Category, n.Kind, n.Priority, n.PublishedAt, n.ActorName, n.ActorBranchName, n.BranchId,
        BranchIds(n).Where(labels.ContainsKey).Select(id => labels[id]).ToList(),
        n.DocumentType, n.DocumentId, n.DocumentNo,
        n.DocumentType is not null && n.DocumentId is { } d ? $"{n.DocumentType}:{d}" : $"notification:{n.Id}",
        n.ActionType, n.IsOpen, n.Payload, n.PayloadVersion);

    // Existence + the branches the document involves (empty = company-wide master data). Company filter only; the branch read filter is bypassed.
    private async Task<(bool Exists, List<Guid> Branches)> FindDocumentAsync(string type, Guid id, CancellationToken ct)
    {
        switch (type)
        {
            case NotificationDocumentTypes.StockTransfer:
            {
                var t = await db.StockTransfers.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { x.BranchId, x.SourceBranchId, x.DestinationBranchId }).SingleOrDefaultAsync(ct);
                return t is null ? (false, []) : (true, Distinct(t.BranchId, t.SourceBranchId, t.DestinationBranchId));
            }
            case NotificationDocumentTypes.Purchase:
            {
                var p = await db.PurchaseOrders.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(x => x.Id == id).Select(x => (Guid?)x.BranchId).SingleOrDefaultAsync(ct);
                return p is null ? (false, []) : (true, Distinct(p));
            }
            case NotificationDocumentTypes.Shipment:
            {
                var s = await db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { x.BranchId }).SingleOrDefaultAsync(ct);
                return s is null ? (false, []) : (true, Distinct(s.BranchId));
            }
            case NotificationDocumentTypes.Consignment:
            {
                var c = await (from x in db.Consignments.AsNoTracking()
                               join sh in db.Shipments.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking() on x.ShipmentId equals sh.Id
                               where x.Id == id
                               select new { SourceBranchId = sh.BranchId, x.DestinationBranchId }).SingleOrDefaultAsync(ct);
                return c is null ? (false, []) : (true, Distinct(c.SourceBranchId, c.DestinationBranchId));
            }
            case NotificationDocumentTypes.Offer:
            {
                var o = await db.Offers.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().Where(x => x.Id == id).Select(x => new { x.BranchId }).SingleOrDefaultAsync(ct);
                return o is null ? (false, []) : (true, Distinct(o.BranchId));
            }
            case NotificationDocumentTypes.TaxComponent:
                return (await db.TaxComponents.AsNoTracking().AnyAsync(x => x.Id == id, ct), []);
            case NotificationDocumentTypes.TaxProfile:
                return (await db.TaxProfiles.AsNoTracking().AnyAsync(x => x.Id == id, ct), []);
            case NotificationDocumentTypes.Product:
                return (await db.Products.AsNoTracking().AnyAsync(x => x.Id == id, ct), []);
            case NotificationDocumentTypes.ProductCategory:
                return (await db.ProductCategories.AsNoTracking().AnyAsync(x => x.Id == id, ct), []);
            case NotificationDocumentTypes.User:
            {
                // Users are global; the document exists here while the user is a member of the current company. Branches = its active allocations.
                var companyId = db.CompanyContext.RequireCompanyId();
                var membershipId = await db.UserCompanyMemberships.AsNoTracking()
                    .Where(m => m.UserId == id && m.CompanyId == companyId).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
                if (membershipId is null) return (false, []);
                var branchIds = await db.UserBranchAssignments.AsNoTracking()
                    .Where(a => a.UserCompanyMembershipId == membershipId && a.Status == AssignmentStatus.Active)
                    .Select(a => a.BranchId).Distinct().ToListAsync(ct);
                return (true, branchIds);
            }
            default:
                return (false, []);
        }
    }

    private static List<Guid> Distinct(params Guid?[] ids) => ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
}
