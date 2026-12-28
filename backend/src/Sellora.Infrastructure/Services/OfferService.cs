using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Domain.Offers;
using Sellora.Domain.Time;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <inheritdoc cref="IOfferService"/>
public class OfferService(SelloraDbContext db, IEffectivePermissionService permissions, IBusinessClock? businessClock = null, INotificationPublisher? notifications = null) : IOfferService
{
    private const string View = "Offers.View", Manage = "Offers.Manage", Approve = "Offers.Approve";
    private const int MaxTargets = 500;

    private readonly IBusinessClock clock = businessClock ?? new BusinessClock(db);

    // ---- who is asking ----

    /// <summary>Company rights need the code company-wide AND membership of every branch (as company prices, R3b-DQ1): a member limited to some branches acts for a branch.</summary>
    private sealed record Actor(EffectivePermissionSet Set, IBranchContext Branches)
    {
        private bool Company(string code) => Branches.AllowedBranchIds is null && Set.HasCompanyLevel(code);
        public bool ReadsAll => Company(View);
        public bool ManagesCompany => Company(Manage);
        public bool Approves => Company(Approve);
        public bool CanManage(Offer o) => ManagesCompany || (o.BranchId is { } b && Branches.CanAccess(b) && Set.HasAtBranch(Manage, b));
    }

    private async Task<Actor> ActorAsync(CancellationToken ct) => new(await permissions.GetCurrentAsync(ct), db.BranchContext);

    /// <summary>A company user sees every offer. A branch sees its own, and the company offers that apply to it once they are out of draft (BR10).</summary>
    private IQueryable<Offer> Visible(Actor actor)
    {
        // Company users decide on the offers of every branch, whichever branch they work in: only the Branch filter is lifted, Company stays on.
        if (actor.ReadsAll || actor.ManagesCompany || actor.Approves) return db.Offers.IgnoreQueryFilters([BranchQueryFilter.Name]);
        var branches = (db.BranchContext.ReadBranchIds ?? (db.BranchContext.ActiveBranchId is { } active ? new HashSet<Guid> { active } : [])).ToList();
        return db.Offers.Where(o => (o.BranchId != null && branches.Contains(o.BranchId.Value))
            || (o.BranchId == null && o.Status != OfferStatus.Draft && (o.AllBranches || o.Branches.Any(b => branches.Contains(b.BranchId)))));
    }

    // ---- reads ----

    public async Task<OfferPage> ListAsync(OfferQuery query, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct);
        var q = Visible(actor).AsNoTracking();
        if (query.Kind is { } kind) q = q.Where(o => o.Kind == kind);
        if (query.BranchId is { } branch) q = q.Where(o => o.BranchId == branch || (o.BranchId == null && (o.AllBranches || o.Branches.Any(b => b.BranchId == branch))));
        if (query.Search?.Trim().ToLower() is { Length: > 0 } search) q = q.Where(o => o.Name.ToLower().Contains(search));

        // Scheduled / Active / Expired depend on each owner branch's own clock, so the status is worked out here. A company has at most a few hundred offers and only these columns are read.
        var rows = await q.OrderByDescending(o => o.CreatedAt).ThenBy(o => o.Id).Select(o => new { o.Id, o.BranchId, o.Status, o.StartsAt, o.EndsAt }).ToListAsync(ct);
        var statuses = new List<(Guid Id, OfferDisplayStatus Status)>(rows.Count);
        foreach (var r in rows) statuses.Add((r.Id, Display(r.Status, r.StartsAt, r.EndsAt, await NowAsync(actor, r.BranchId, ct))));
        var counts = statuses.GroupBy(s => s.Status).ToDictionary(g => g.Key, g => g.Count());

        var matching = statuses.Where(s => query.Status is null || s.Status == query.Status).Select(s => s.Id).ToList();
        var ids = matching.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        var offers = await WithParts(Visible(actor)).AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
        var items = new List<OfferView>();
        foreach (var id in ids) if (offers.TryGetValue(id, out var offer)) items.Add(await ViewAsync(actor, offer, ct));
        return new OfferPage(items, matching.Count, counts);
    }

    public async Task<OfferView?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct);
        var offer = await WithParts(Visible(actor)).AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct);
        return offer is null ? null : await ViewAsync(actor, offer, ct);
    }

    private static IQueryable<Offer> WithParts(IQueryable<Offer> q) => q.Include(o => o.Targets).Include(o => o.Branches).Include(o => o.PriceLevels).AsSplitQuery();

    private async Task<OfferView> ViewAsync(Actor actor, Offer o, CancellationToken ct)
    {
        var now = await NowAsync(actor, o.BranchId, ct);
        return new OfferView(o, Display(o.Status, o.StartsAt, o.EndsAt, now), Actions(actor, o, now));
    }

    /// <summary>Wall-clock time of the owner branch; for a company offer, of the reader's branch (a company user: the company's own zone).</summary>
    private async Task<DateTime> NowAsync(Actor actor, Guid? ownerBranch, CancellationToken ct) =>
        BusinessTime.ToLocal(clock.UtcNow, await clock.GetTimeZoneAsync(ownerBranch ?? (actor.ReadsAll ? null : db.BranchContext.ActiveBranchId), ct));

    private static OfferDisplayStatus Display(OfferStatus status, DateTime starts, DateTime ends, DateTime now) => status switch
    {
        OfferStatus.Approved => now >= ends ? OfferDisplayStatus.Expired : now < starts ? OfferDisplayStatus.Scheduled : OfferDisplayStatus.Active,
        OfferStatus.Draft => OfferDisplayStatus.Draft,
        OfferStatus.Pending => OfferDisplayStatus.Pending,
        OfferStatus.Rejected => OfferDisplayStatus.Rejected,
        OfferStatus.Paused => OfferDisplayStatus.Paused,
        _ => OfferDisplayStatus.Ended,
    };

    private static List<OfferAction> Actions(Actor actor, Offer o, DateTime now)
    {
        var actions = new List<OfferAction>();
        if (o.Status == OfferStatus.Pending && actor.Approves)
        {
            if (now < o.EndsAt) actions.Add(OfferAction.Approve);
            actions.Add(OfferAction.Reject);
        }
        if (!actor.CanManage(o)) return actions;
        if (o.Status != OfferStatus.Ended) actions.Add(OfferAction.Edit);
        if (o.Status is OfferStatus.Draft or OfferStatus.Rejected && now < o.EndsAt) actions.Add(OfferAction.Submit);
        if (o.Status == OfferStatus.Approved && now < o.EndsAt) actions.Add(OfferAction.Pause);
        if (o.Status == OfferStatus.Paused && (!o.PausedByCompany || actor.ManagesCompany)) actions.Add(OfferAction.Resume);
        if (NeverSubmitted(o)) actions.Add(OfferAction.Delete);
        else if (o.Status != OfferStatus.Ended) actions.Add(OfferAction.End);
        return actions;
    }

    private static bool NeverSubmitted(Offer o) => o.Status == OfferStatus.Draft && o.SubmittedAt is null;

    // ---- create, edit, delete ----

    public async Task<OfferView> CreateAsync(OfferInput input, Guid userId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct);
        Guid? owner = null;
        if (!actor.ManagesCompany)
        {
            owner = (await BranchRules.ResolveWorkingBranchAsync(db, ct)).Id;
            if (!actor.Set.HasAtBranch(Manage, owner.Value)) throw new OfferForbiddenException("You are not allowed to create offers at this branch.");
        }

        var now = clock.UtcNow;
        var offer = new Offer { Id = Guid.NewGuid(), BranchId = owner, Name = "", CreatedAt = now, CreatedByUserId = userId };
        await ApplyAsync(offer, input, ct);
        offer.UpdatedAt = now;
        offer.UpdatedByUserId = userId;
        db.Offers.Add(offer);
        Audit(offer, OfferAuditActions.Created, userId, null, null);
        await db.SaveChangesAsync(ct);
        return await ViewAsync(actor, offer, ct);
    }

    public Task<OfferView?> UpdateAsync(Guid id, OfferInput input, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Updated, needsApprover: false, async (actor, o) =>
        {
            if (o.Status == OfferStatus.Ended) throw State("An ended offer cannot be edited. Create a new one.");
            var terms = Terms(o);
            await ApplyAsync(o, input, ct);
            var changed = Terms(o) != terms;

            if (o.Status == OfferStatus.Rejected) o.Status = OfferStatus.Draft;   // corrected, to be submitted again
            else if (o.BranchId is not null && changed && o.Status is OfferStatus.Approved or OfferStatus.Paused)
            {
                if (actor.ManagesCompany && actor.Approves) (o.DecidedAt, o.DecidedByUserId) = (clock.UtcNow, userId);
                else await RequestApprovalAsync(o, userId, ct);                    // BR9
            }
            return null;
        }, ct);

    public async Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var actor = await ActorAsync(ct);
        var offer = await FindForChangeAsync(actor, id, needsApprover: false, ct);
        if (offer is null) return false;
        if (!NeverSubmitted(offer)) throw State("Only a draft that was never submitted can be deleted. End the offer instead.");
        Audit(offer, OfferAuditActions.Deleted, userId, null, Snapshot(offer), deleted: true);
        db.Offers.Remove(offer);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ---- lifecycle ----

    public Task<OfferView?> SubmitAsync(Guid id, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Submitted, needsApprover: false, async (actor, o) =>
        {
            if (o.Status is not (OfferStatus.Draft or OfferStatus.Rejected)) throw State("Only a draft or rejected offer can be submitted.");
            await EnsureNotOverAsync(actor, o, ct);
            if (o.BranchId is not null)
            {
                await RequestApprovalAsync(o, userId, ct);
                return null;
            }
            // BR6: a company offer needs no second person; who submitted it is recorded as the approver too.
            (o.Status, o.SubmittedAt, o.SubmittedByUserId, o.DecidedAt, o.DecidedByUserId) = (OfferStatus.Approved, clock.UtcNow, userId, clock.UtcNow, userId);
            return null;
        }, ct);

    public Task<OfferView?> ApproveAsync(Guid id, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Approved, needsApprover: true, async (actor, o) =>
        {
            if (o.Status != OfferStatus.Pending) throw State("Only an offer waiting for approval can be approved.");
            await EnsureNotOverAsync(actor, o, ct);
            (o.Status, o.DecidedAt, o.DecidedByUserId, o.RejectionReason) = (OfferStatus.Approved, clock.UtcNow, userId, null);
            await DecidedAsync(NotificationTypes.OfferApproved, o, warning: false, ct);
            return null;
        }, ct);

    public Task<OfferView?> RejectAsync(Guid id, uint version, string? reason, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Rejected, needsApprover: true, async (_, o) =>
        {
            if (o.Status != OfferStatus.Pending) throw State("Only an offer waiting for approval can be rejected.");
            var note = AuditLog.RequireReason(reason);
            if (note.Length > 200) throw new DomainValidationException("reason", "The reason must be at most 200 characters.");
            (o.Status, o.DecidedAt, o.DecidedByUserId, o.RejectionReason) = (OfferStatus.Rejected, clock.UtcNow, userId, note);
            await DecidedAsync(NotificationTypes.OfferRejected, o, warning: true, ct);
            return note;
        }, ct);

    public Task<OfferView?> PauseAsync(Guid id, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Paused, needsApprover: false, (actor, o) =>
        {
            if (o.Status != OfferStatus.Approved) throw State("Only an approved offer can be paused.");
            (o.Status, o.PausedByCompany) = (OfferStatus.Paused, actor.ManagesCompany);
            return Task.FromResult<string?>(null);
        }, ct);

    public Task<OfferView?> ResumeAsync(Guid id, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Resumed, needsApprover: false, (actor, o) =>
        {
            if (o.Status != OfferStatus.Paused) throw State("Only a paused offer can be resumed.");
            if (o.PausedByCompany && !actor.ManagesCompany) throw new OfferForbiddenException("The company paused this offer, so only the company can resume it.");
            (o.Status, o.PausedByCompany) = (OfferStatus.Approved, false);
            return Task.FromResult<string?>(null);
        }, ct);

    public Task<OfferView?> EndAsync(Guid id, uint version, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(id, version, userId, OfferAuditActions.Ended, needsApprover: false, async (_, o) =>
        {
            if (o.Status == OfferStatus.Ended) throw State("This offer has already ended.");
            if (NeverSubmitted(o)) throw State("This draft was never submitted. Delete it instead.");
            (o.Status, o.PausedByCompany) = (OfferStatus.Ended, false);
            await notifications.CloseAsync(o.Id, ct, NotificationActionTypes.OfferApprove);
            return null;
        }, ct);

    /// <summary>Loads, checks access and version, applies <paramref name="change"/> (it returns the audit reason), audits and saves in one unit of work.</summary>
    private async Task<OfferView?> ChangeAsync(
        Guid id, uint version, Guid userId, string auditAction, bool needsApprover, Func<Actor, Offer, Task<string?>> change, CancellationToken ct)
    {
        var actor = await ActorAsync(ct);
        var offer = await FindForChangeAsync(actor, id, needsApprover, ct);
        if (offer is null) return null;
        if (offer.Version != version) throw new DbUpdateConcurrencyException("The offer changed since it was read.");

        var before = Snapshot(offer);
        var reason = await change(actor, offer);
        // Always touched, so a change of targets alone also moves the version.
        offer.UpdatedAt = clock.UtcNow;
        offer.UpdatedByUserId = userId;
        Audit(offer, auditAction, userId, reason, before);
        await db.SaveChangesAsync(ct);
        return await ViewAsync(actor, offer, ct);
    }

    private async Task<Offer?> FindForChangeAsync(Actor actor, Guid id, bool needsApprover, CancellationToken ct)
    {
        var offer = await WithParts(Visible(actor)).SingleOrDefaultAsync(o => o.Id == id, ct);
        if (offer is null) return null;
        if (needsApprover ? !actor.Approves : !actor.CanManage(offer))
        {
            throw new OfferForbiddenException(needsApprover ? "Only the company can approve or reject offers." : "Only the company can change this offer.");
        }
        return offer;
    }

    private async Task RequestApprovalAsync(Offer o, Guid userId, CancellationToken ct)
    {
        (o.Status, o.PausedByCompany, o.SubmittedAt, o.SubmittedByUserId) = (OfferStatus.Pending, false, clock.UtcNow, userId);
        (o.DecidedAt, o.DecidedByUserId, o.RejectionReason) = (null, null, null);
        // A null branch = the company endpoint: company-wide holders of the code.
        await notifications.PublishEventAsync(NotificationHooks.Action(NotificationTypes.OfferApprovalNeeded, NotificationCategories.Masters, NotificationActionTypes.OfferApprove, [Approve], [null],
            o.BranchId, Document(o), NotificationDocumentTypes.Offer, o.Id, Payload(o)), ct);
    }

    private async Task DecidedAsync(string type, Offer o, bool warning, CancellationToken ct)
    {
        await notifications.CloseAsync(o.Id, ct, NotificationActionTypes.OfferApprove);
        await notifications.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Masters, [Manage], [o.BranchId], o.BranchId, Document(o), Payload(o), warning), ct);
    }

    private static NotificationDocument Document(Offer o) => new(NotificationDocumentTypes.Offer, o.Id, null);

    private static object Payload(Offer o) => new { name = o.Name, kind = o.Kind.ToString(), value = o.Value, startsAt = o.StartsAt, endsAt = o.EndsAt, reason = o.RejectionReason };

    private async Task EnsureNotOverAsync(Actor actor, Offer o, CancellationToken ct)
    {
        if (await NowAsync(actor, o.BranchId, ct) >= o.EndsAt) throw new DomainValidationException("endsAt", "The end of this offer has already passed. Change the dates first.");
    }

    private static DomainValidationException State(string message) => new("status", message);

    // ---- terms ----

    private async Task ApplyAsync(Offer o, OfferInput input, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        void Fail(string field, string message) => errors.Add(new FieldError(field, message));
        var precision = (await db.GetCurrentCompanySettingsAsync(ct)).BaseCurrencyDecimalPrecision;
        bool TooFine(decimal amount) => Math.Round(amount, precision, MidpointRounding.AwayFromZero) != amount;

        var name = input.Name?.Trim() ?? "";
        if (name.Length == 0) Fail("name", "Give the offer a name.");
        else if (name.Length > 80) Fail("name", "The name must be at most 80 characters.");
        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description?.Length > 300) Fail("description", "The description must be at most 300 characters.");

        if (!Enum.IsDefined(input.Kind)) throw new DomainValidationException("kind", "Select a valid offer type.");
        var percent = input.Kind is OfferKind.LinePercent or OfferKind.BillPercent;
        var onBill = input.Kind is OfferKind.BillPercent or OfferKind.BillAmount;
        if (input.Value <= 0) Fail("value", "Enter a discount above zero.");
        else if (percent && input.Value > 100) Fail("value", "The percent cannot be more than 100.");
        else if (percent && Math.Round(input.Value, 4, MidpointRounding.AwayFromZero) != input.Value) Fail("value", "The percent can have at most 4 decimal places.");
        else if (!percent && TooFine(input.Value)) Fail("value", $"The amount can have at most {precision} decimal places.");

        if (input.MaxDiscount is { } max)
        {
            if (!percent) Fail("maxDiscount", "Only a percent offer can have a maximum discount.");
            else if (max <= 0 || TooFine(max)) Fail("maxDiscount", $"Enter an amount above zero with at most {precision} decimal places.");
        }
        if (onBill)
        {
            if (input.MinBillAmount is not { } min || min <= 0 || TooFine(min)) Fail("minBillAmount", $"Enter the minimum bill amount, above zero with at most {precision} decimal places.");
        }
        else if (input.MinBillAmount is not null) Fail("minBillAmount", "Only a bill offer has a minimum bill amount.");

        // Branch wall-clock time: a value with a time zone would silently mean another hour.
        if (input.StartsAt.Kind != DateTimeKind.Unspecified) Fail("startsAt", "Send the start as local time without a time zone.");
        if (input.EndsAt.Kind != DateTimeKind.Unspecified) Fail("endsAt", "Send the end as local time without a time zone.");
        else if (input.EndsAt <= input.StartsAt) Fail("endsAt", "The end must be after the start.");
        if (input.Weekdays is < 1 or > 127) Fail("weekdays", "Choose at least one day.");
        if (input.WindowStart is null != input.WindowEnd is null) Fail("windowEnd", "Give both the daily start and end time, or neither.");
        else if (input.WindowStart is not null && input.WindowStart == input.WindowEnd) Fail("windowEnd", "The daily start and end time must differ.");

        var levels = (input.PriceLevels is { } given ? given : [PriceLevel.Retail]).Distinct().ToList();
        if (levels.Count == 0 || levels.Any(l => !Enum.IsDefined(l))) Fail("priceLevels", "Choose at least one price level.");

        var branchIds = new List<Guid>();
        if (o.BranchId is not null)
        {
            // E13: branches in the request are ignored; the offer stays with its own branch.
            if (input.AllowBelowCost) Fail("allowBelowCost", "A branch offer cannot go below cost.");
        }
        else if (!input.AllBranches)
        {
            branchIds = (input.BranchIds ?? []).Distinct().ToList();
            if (branchIds.Count == 0) Fail("branchIds", "Choose at least one branch, or all branches.");
            else if (await db.Branches.CountAsync(b => branchIds.Contains(b.Id), ct) != branchIds.Count) Fail("branchIds", "Select valid branches.");
        }

        var targets = (input.Targets ?? []).Distinct().ToList();
        await CheckTargetsAsync(input.Kind, onBill, targets, errors, ct);
        if (errors.Count > 0) throw new DomainValidationException(errors);

        (o.Name, o.Description, o.Kind, o.Value, o.MaxDiscount, o.MinBillAmount) = (name, description, input.Kind, input.Value, input.MaxDiscount, input.MinBillAmount);
        (o.StartsAt, o.EndsAt, o.Weekdays, o.WindowStart, o.WindowEnd) = (input.StartsAt, input.EndsAt, input.Weekdays, input.WindowStart, input.WindowEnd);
        (o.AllBranches, o.AllowBelowCost) = (o.BranchId is null && input.AllBranches, input.AllowBelowCost);

        // Rows that stay are kept, so an unchanged part is not deleted and inserted again under its unique key.
        Sync(o.PriceLevels, levels, l => l.PriceLevel, l => new OfferPriceLevel { OfferId = o.Id, PriceLevel = l });
        Sync(o.Branches, branchIds, b => b.BranchId, b => new OfferBranch { OfferId = o.Id, BranchId = b });
        var known = o.Targets.ToList();
        Sync(o.Targets, targets, Key, t => new OfferTarget
        {
            Id = Guid.NewGuid(), OfferId = o.Id, TargetType = t.TargetType, ProductId = t.ProductId, ProductUnitId = t.ProductUnitId, CategoryId = t.CategoryId, SubcategoryId = t.SubcategoryId,
        });
        // The key is preset, so a target added to a tracked offer would otherwise be taken for an existing row.
        foreach (var added in o.Targets.Except(known)) db.OfferTargets.Add(added);
    }

    private static OfferTargetInput Key(OfferTarget t) => new(t.TargetType, t.ProductId, t.ProductUnitId, t.CategoryId, t.SubcategoryId);

    private static void Sync<TRow, TKey>(ICollection<TRow> rows, IReadOnlyCollection<TKey> wanted, Func<TRow, TKey> key, Func<TKey, TRow> create)
    {
        foreach (var row in rows.Where(r => !wanted.Contains(key(r))).ToList()) rows.Remove(row);
        var have = rows.Select(key).ToHashSet();
        foreach (var k in wanted.Where(k => !have.Contains(k))) rows.Add(create(k));
    }

    private async Task CheckTargetsAsync(OfferKind kind, bool onBill, List<OfferTargetInput> targets, List<FieldError> errors, CancellationToken ct)
    {
        void Fail(string message) => errors.Add(new FieldError("targets", message));
        if (onBill)
        {
            if (targets.Count > 0) Fail("A bill offer applies to the whole bill, not to items.");
            return;
        }
        if (targets.Count == 0) { Fail("Choose at least one item or category."); return; }
        if (targets.Count > MaxTargets) { Fail($"An offer can have at most {MaxTargets} items and categories."); return; }

        static bool Shaped(OfferTargetInput t) => t.TargetType switch
        {
            OfferTargetType.Product => t is { ProductId: not null, CategoryId: null, SubcategoryId: null },
            OfferTargetType.Category => t is { CategoryId: not null, ProductId: null, ProductUnitId: null, SubcategoryId: null },
            OfferTargetType.Subcategory => t is { SubcategoryId: not null, ProductId: null, ProductUnitId: null, CategoryId: null },
            _ => false,
        };
        if (targets.Any(t => !Shaped(t))) { Fail("Select valid items and categories."); return; }
        if (kind == OfferKind.LineAmount && targets.Any(t => t.ProductUnitId is null)) { Fail("A flat amount needs a product and the unit it is sold in."); return; } // BR3

        // The company filter makes another company's id simply unknown.
        var products = targets.Where(t => t.ProductId != null).Select(t => t.ProductId!.Value).Distinct().ToList();
        var units = targets.Where(t => t.ProductUnitId != null).Select(t => t.ProductUnitId!.Value).Distinct().ToList();
        var categories = targets.Where(t => t.CategoryId != null).Select(t => t.CategoryId!.Value).Distinct().ToList();
        var subcategories = targets.Where(t => t.SubcategoryId != null).Select(t => t.SubcategoryId!.Value).Distinct().ToList();
        var productOfUnit = units.Count == 0 ? [] : await db.ProductUnits.Where(u => units.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.ProductId, ct);
        if (await db.Products.CountAsync(p => products.Contains(p.Id), ct) != products.Count
            || await db.ProductCategories.CountAsync(c => categories.Contains(c.Id), ct) != categories.Count
            || await db.ProductSubcategories.CountAsync(s => subcategories.Contains(s.Id), ct) != subcategories.Count
            || targets.Any(t => t.ProductUnitId is { } u && productOfUnit.GetValueOrDefault(u) != t.ProductId))
        {
            Fail("Select valid items and categories.");
        }
    }

    // ---- audit (BR27) ----

    private void Audit(Offer o, string action, Guid userId, string? reason, object? before, bool deleted = false) =>
        AuditLog.Append(db, userId, null, action, AuditTargets.Offer, o.Id, reason, before, deleted ? null : Snapshot(o));

    private static object Snapshot(Offer o) => new { status = o.Status.ToString(), pausedByCompany = o.PausedByCompany, description = o.Description, terms = TermsOf(o) };

    /// <summary>What approval covers: everything a customer or the till sees. The internal description is not part of it.</summary>
    private static string Terms(Offer o) => JsonSerializer.Serialize(TermsOf(o));

    private static object TermsOf(Offer o) => new
    {
        name = o.Name, kind = o.Kind.ToString(), value = Plain(o.Value), maxDiscount = Plain(o.MaxDiscount), minBillAmount = Plain(o.MinBillAmount),
        startsAt = o.StartsAt.ToString("s"), endsAt = o.EndsAt.ToString("s"), weekdays = o.Weekdays, windowStart = o.WindowStart?.ToString("HH:mm:ss"), windowEnd = o.WindowEnd?.ToString("HH:mm:ss"),
        allBranches = o.AllBranches, allowBelowCost = o.AllowBelowCost,
        branchIds = o.Branches.Select(b => b.BranchId).Order().ToArray(),
        priceLevels = o.PriceLevels.Select(l => l.PriceLevel.ToString()).Order(StringComparer.Ordinal).ToArray(),
        targets = o.Targets.Select(t => $"{t.TargetType}:{t.ProductId ?? t.CategoryId ?? t.SubcategoryId}{(t.ProductUnitId is { } u ? ":" + u : "")}").Order(StringComparer.Ordinal).ToArray(),
    };

    // 10 and 10.0000 (as numeric(18,4) comes back) are the same term.
    private static string? Plain(decimal? value) => value?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}
