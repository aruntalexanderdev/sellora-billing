using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Manual announcements (notifications spec N3). Create validates, refuses a 0-user audience (NT-D41), stores the announcement and its targets, and mirrors it into
/// one <see cref="Notification"/> (category Announcements, Info kind) whose audience keys are <c>a:branch:B</c> (branches only), <c>a:role:R</c> (roles only) or
/// <c>a:role:R:b:B</c> per pair (both, AC36). Who holds those keys is decided by <see cref="NotificationAccessService.AnnouncementKeys"/>; the recipient count uses
/// the same function for every active membership, so the preview equals the actual reach. Plain text only, no edit (NT-D53): recall and resend. The sender never
/// receives their own announcement (the publisher records them as the actor, BR5). Scheduled ones are visible at read time once <c>PublishedAt</c> passes.
/// </summary>
public sealed partial class AnnouncementService(
    SelloraDbContext db, IMembershipContext membership, IEffectivePermissionService permissions, INotificationPublisher publisher, IBranchContext branchAccess) : IAnnouncementService
{
    public const int TitleMax = 120;
    public const int MessageMax = 1000;
    public const int MaxPageSize = 100;
    public const string AnnounceCode = "Notifications.Announce";
    /// <summary>Per request: keeps role x branch audience keys (and the reader's key list) bounded (N3 review m3).</summary>
    public const int MaxTargets = 50;
    /// <summary>Tolerated client/server clock difference for a "send now"-ish scheduled time (N3 review m6).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

    // An HTML tag opener (<b, </b, <!--, <?) or a numeric character reference.
    [GeneratedRegex(@"<[/!?a-zA-Z]|&#", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();

    private sealed record Sender(Guid UserId, string Name);

    // ------------------------------------------------------------------ queries

    public async Task<AnnouncementPage> ListAsync(int page, int pageSize, CancellationToken ct = default)
    {
        if (page < 1) throw new DomainValidationException("page", "Page must be at least 1.");
        if (pageSize < 1 || pageSize > MaxPageSize) throw new DomainValidationException("pageSize", $"Page size must be between 1 and {MaxPageSize}.");

        var (sender, isAdmin) = await CallerAsync(ct);
        var query = db.Announcements.AsNoTracking().Where(a => isAdmin || a.SenderUserId == sender.UserId);
        var total = await query.CountAsync(ct);
        var rows = await query.Include(a => a.Targets)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        return new AnnouncementPage(rows.Select(a => ToItem(a, now)).ToList(), total, page, pageSize);
    }

    public async Task<AnnouncementItem?> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (sender, isAdmin) = await CallerAsync(ct);
        var row = await db.Announcements.AsNoTracking().Include(a => a.Targets).SingleOrDefaultAsync(a => a.Id == id, ct);
        return row is null || !(isAdmin || row.SenderUserId == sender.UserId) ? null : ToItem(row, DateTimeOffset.UtcNow);
    }

    public async Task<int> PreviewAsync(IReadOnlyList<Guid>? branchIds, IReadOnlyList<Guid>? roleIds, CancellationToken ct = default)
    {
        var branches = (branchIds ?? []).Distinct().ToArray();
        var roles = (roleIds ?? []).Distinct().ToArray();
        if (branches.Length == 0 && roles.Length == 0) return 0;

        var (sender, _) = await CallerAsync(ct);
        await ValidateTargetsAsync(branches, roles, ct);
        return await CountRecipientsAsync(branches, roles, DateTimeOffset.UtcNow, sender.UserId, ct);
    }

    // ------------------------------------------------------------------ create

    public async Task<AnnouncementItem> CreateAsync(CreateAnnouncementInput input, CancellationToken ct = default)
    {
        var (sender, _) = await CallerAsync(ct);
        AiAssistAudit.Validate(input.AiAssistedFields, AiAssistAudit.Message, AiAssistAudit.Title);

        await using var tx = await StockLocks.BeginAsync(db, ct);
        if (await Idempotency.FindAsync(db, sender.UserId, Idempotency.Announcement, input.IdempotencyKey, ct) is { } existingId)
        {
            return await GetAsync(existingId, ct) ?? throw new InvalidOperationException("The announcement of this idempotency key is gone.");
        }

        var now = DateTimeOffset.UtcNow;
        var title = RequireText(input.Title, "title", "Title", TitleMax);
        var message = RequireText(input.Message, "message", "Message", MessageMax);
        var priority = ParsePriority(input.Priority);
        var scheduledAt = input.ScheduledAt?.ToUniversalTime();
        var expiresAt = input.ExpiresAt?.ToUniversalTime();
        if (scheduledAt is { } s && s < now - ClockSkew) throw new DomainValidationException("scheduledAt", "The scheduled time cannot be in the past.");
        if (scheduledAt is { } past && past <= now) scheduledAt = null; // within the skew window: it is a "send now"
        var publishedAt = scheduledAt ?? now;
        if (expiresAt is { } e && e <= publishedAt) throw new DomainValidationException("expiresAt", "The expiry must be after the send time.");

        var branches = (input.BranchIds ?? []).Distinct().ToArray();
        var roles = (input.RoleIds ?? []).Distinct().ToArray();
        if (branches.Length == 0 && roles.Length == 0) throw new DomainValidationException("recipients", "Select at least one branch or role.");
        await ValidateTargetsAsync(branches, roles, ct);

        var recipients = await CountRecipientsAsync(branches, roles, publishedAt, sender.UserId, ct);
        if (recipients == 0) throw new DomainValidationException("recipients", "This announcement would reach nobody. Change the branches or roles.");

        var companyId = db.CompanyContext.RequireCompanyId();
        var announcement = new Announcement
        {
            Id = Guid.NewGuid(), CompanyId = companyId, NotificationId = Guid.NewGuid(),
            Title = title, Message = message, Priority = priority,
            SenderUserId = sender.UserId, SenderName = Trim(sender.Name, 200)!,
            ScheduledAt = scheduledAt, ExpiresAt = expiresAt, CreatedAt = now,
            SignalSentAt = scheduledAt is null ? now : null, // a scheduled one is signalled when released (N4); polling shows it meanwhile (NT-D56)
            RecipientCountAtSend = recipients,
        };
        foreach (var b in branches) announcement.Targets.Add(new AnnouncementTarget { Id = Guid.NewGuid(), CompanyId = companyId, AnnouncementId = announcement.Id, Kind = AnnouncementTargetKinds.Branch, BranchId = b });
        foreach (var r in roles) announcement.Targets.Add(new AnnouncementTarget { Id = Guid.NewGuid(), CompanyId = companyId, AnnouncementId = announcement.Id, Kind = AnnouncementTargetKinds.Role, RoleId = r });
        db.Announcements.Add(announcement);

        await publisher.PublishAsync(new NotificationEvent
        {
            Id = announcement.NotificationId,
            Type = NotificationTypes.Announcement,
            Category = NotificationCategories.Announcements,
            Kind = NotificationKinds.Info,
            Priority = priority,
            AudienceKeys = BuildAudienceKeys(branches, roles),
            AudienceBranches = branches.Select(b => (Guid?)b).ToList(), // related-branch labels only; AudienceKeys decide who sees it
            PublishedAt = publishedAt,
            ExpiresAt = expiresAt,
            SubjectType = AuditTargets.Announcement,
            SubjectId = announcement.Id,
            Payload = new { title, message },
        }, ct);

        AiAssistAudit.Append(db, sender.UserId, input.CorrelationId, input.AiAssistedFields, AuditTargets.Announcement, announcement.Id,
            f => f == AiAssistAudit.Title ? announcement.Title : announcement.Message);
        Idempotency.Record(db, sender.UserId, Idempotency.Announcement, input.IdempotencyKey, announcement.Id);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return ToItem(announcement, now);
    }

    // ------------------------------------------------------------------ recall

    public async Task<AnnouncementRecallResult> RecallAsync(Guid id, string? reason, string? correlationId = null, IReadOnlyList<Sellora.Domain.Ai.AiAssistedField>? aiAssistedFields = null, CancellationToken ct = default)
    {
        var (sender, isAdmin) = await CallerAsync(ct);
        AiAssistAudit.Validate(aiAssistedFields, AiAssistAudit.Reason);

        await using var tx = await StockLocks.BeginAsync(db, ct);
        if (db.Database.IsRelational())
        {
            var companyId = db.CompanyContext.RequireCompanyId();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({$"sellora:announcement-recall:{companyId}:{id}"}))", ct);
        }

        var a = await db.Announcements.Include(x => x.Targets).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return new AnnouncementRecallResult(AnnouncementRecallStatus.NotFound, null);
        if (!isAdmin && a.SenderUserId != sender.UserId) return new AnnouncementRecallResult(AnnouncementRecallStatus.Forbidden, null);

        var now = DateTimeOffset.UtcNow;
        if (a.RecalledAt is not null) return new AnnouncementRecallResult(AnnouncementRecallStatus.Recalled, ToItem(a, now)); // idempotent

        var note = AuditLog.RequireReason(reason);
        var before = StatusOf(a, now);
        a.RecalledAt = now;
        a.RecalledByUserId = sender.UserId;
        a.RecallReason = note;
        if (a.NotificationId is { } nid && await db.Notifications.SingleOrDefaultAsync(n => n.Id == nid, ct) is { } notification)
        {
            notification.RevokedAt = now; // gone for everyone, readers included (AC40); the commit interceptor signals the refresh
        }

        AuditLog.Append(db, sender.UserId, correlationId, "announcement.recalled", AuditTargets.Announcement, a.Id, note,
            new { status = before }, new { status = AnnouncementStatuses.Recalled, title = a.Title, recipientCountAtSend = a.RecipientCountAtSend });
        AiAssistAudit.Append(db, sender.UserId, correlationId, aiAssistedFields, AuditTargets.Announcement, a.Id, _ => note);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return new AnnouncementRecallResult(AnnouncementRecallStatus.Recalled, ToItem(a, now));
    }

    // ------------------------------------------------------------------ rules

    /// <summary>branches only -> a:branch:B; roles only -> a:role:R; both -> a:role:R:b:B per pair (AC36).</summary>
    internal static List<string> BuildAudienceKeys(IReadOnlyCollection<Guid> branches, IReadOnlyCollection<Guid> roles)
    {
        if (branches.Count > 0 && roles.Count > 0)
        {
            return roles.SelectMany(r => branches.Select(b => NotificationAudienceKeys.AnnouncementRoleAtBranch(r, b))).ToList();
        }
        return branches.Count > 0
            ? branches.Select(NotificationAudienceKeys.AnnouncementBranch).ToList()
            : roles.Select(NotificationAudienceKeys.AnnouncementRole).ToList();
    }

    /// <summary>Targets exist in the company; a branch-level holder (AC35) must name at least one branch and only branches where they hold the permission. A company-level holder may target anything.</summary>
    private async Task ValidateTargetsAsync(IReadOnlyCollection<Guid> branches, IReadOnlyCollection<Guid> roles, CancellationToken ct)
    {
        if (branches.Count > MaxTargets) throw new DomainValidationException("branchIds", $"Select at most {MaxTargets} branches.");
        if (roles.Count > MaxTargets) throw new DomainValidationException("roleIds", $"Select at most {MaxTargets} roles.");
        // PermittedBranches: null = a company-level grant, valid at every branch the membership may ACCESS (the caller must intersect, see
        // EffectivePermissionSet). A company role held by an AssignedBranches member is therefore limited to those branches, like a branch role (AC35).
        var permitted = (await permissions.GetCurrentAsync(ct)).PermittedBranches(AnnounceCode);
        var allowed = branchAccess.AllowedBranchIds;
        if (permitted is null) permitted = allowed;
        else if (allowed is not null) permitted = permitted.Where(allowed.Contains).ToHashSet();
        if (permitted is not null)
        {
            if (branches.Count == 0) throw new DomainValidationException("branchIds", "Select at least one of your branches.");
            if (branches.Any(b => !permitted.Contains(b))) throw new DomainValidationException("branchIds", "You can only announce to branches you are assigned to.");
        }

        if (branches.Count > 0)
        {
            var found = await db.Branches.Where(b => b.IsActive && branches.Contains(b.Id)).CountAsync(ct);
            if (found != branches.Count) throw new DomainValidationException("branchIds", "A selected branch does not exist or is inactive.");
        }
        if (roles.Count > 0)
        {
            var found = await db.Roles.Where(r => r.IsActive && roles.Contains(r.Id)).CountAsync(ct);
            if (found != roles.Count) throw new DomainValidationException("roleIds", "A selected role does not exist or is inactive.");
        }
    }

    /// <summary>
    /// Distinct users other than the sender with an active membership whose announcement keys (the very function the bell uses) include one of the audience keys
    /// at <paramref name="publishedAt"/>. Company-wide members and Administrators count for branch targets (NT-D48).
    /// </summary>
    private async Task<int> CountRecipientsAsync(IReadOnlyCollection<Guid> branches, IReadOnlyCollection<Guid> roles, DateTimeOffset publishedAt, Guid senderUserId, CancellationToken ct)
    {
        var companyId = db.CompanyContext.RequireCompanyId();
        var wanted = BuildAudienceKeys(branches, roles).ToHashSet(StringComparer.Ordinal);

        var members = await db.UserCompanyMemberships.AsNoTracking()
            .Where(m => m.CompanyId == companyId && m.Status == MembershipStatus.Active && m.UserId != senderUserId)
            .Select(m => new { m.Id, m.UserId, m.AccessScope, m.CreatedAt }).ToListAsync(ct);
        if (members.Count == 0) return 0;

        var assignments = (await (
            from a in db.UserRoleAssignments.AsNoTracking()
            join r in db.Roles.AsNoTracking() on a.RoleId equals r.Id
            where a.CompanyId == companyId && a.Status == AssignmentStatus.Active && r.CompanyId == companyId && r.IsActive
            select new { a.UserCompanyMembershipId, RoleId = r.Id, r.IsSystem, r.ScopeType, a.BranchId, a.StartAt })
            .ToListAsync(ct)).GroupBy(x => x.UserCompanyMembershipId).ToDictionary(g => g.Key, g => g.ToList());

        var activeBranches = await db.Branches.AsNoTracking().Where(b => b.CompanyId == companyId && b.IsActive).Select(b => b.Id).ToListAsync(ct);
        var activeBranchSet = activeBranches.ToHashSet();
        var allocations = (await db.UserBranchAssignments.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.Status == AssignmentStatus.Active)
            .Select(a => new { a.UserCompanyMembershipId, a.BranchId, a.StartAt }).ToListAsync(ct))
            .Where(a => activeBranchSet.Contains(a.BranchId)).GroupBy(a => a.UserCompanyMembershipId).ToDictionary(g => g.Key, g => g.ToList());

        var reached = new HashSet<Guid>();
        foreach (var m in members)
        {
            if (!assignments.TryGetValue(m.Id, out var mine)) continue;
            var allocationStart = new Dictionary<Guid, DateTimeOffset>();
            foreach (var a in allocations.TryGetValue(m.Id, out var list) ? list : [])
            {
                if (!allocationStart.TryGetValue(a.BranchId, out var s) || a.StartAt < s) allocationStart[a.BranchId] = a.StartAt;
            }
            var isWide = m.AccessScope == CompanyAccessScope.CompanyWide || mine.Any(r => r.IsSystem && r.ScopeType == RoleScope.Company);
            var keys = NotificationAccessService.AnnouncementKeys(
                m.CreatedAt, isWide, mine.Select(r => new NotificationAccessService.AnnouncementRole(r.RoleId, r.ScopeType, r.BranchId, r.StartAt)).ToList(),
                allocationStart, isWide ? activeBranches : []);
            if (keys.Any(kv => wanted.Contains(kv.Key) && publishedAt >= kv.Value)) reached.Add(m.UserId);
        }
        return reached.Count;
    }

    // ------------------------------------------------------------------ helpers

    private async Task<(Sender Sender, bool IsAdministrator)> CallerAsync(CancellationToken ct)
    {
        var membershipId = membership.RequireMembershipId();
        var row = await db.UserCompanyMemberships.AsNoTracking().Where(m => m.Id == membershipId)
            .Select(m => new { m.UserId, m.User.FirstName, m.User.LastName, m.User.Username }).SingleAsync(ct);
        var name = $"{row.FirstName} {row.LastName}".Trim();
        var perms = await permissions.GetCurrentAsync(ct);
        return (new Sender(row.UserId, name.Length > 0 ? name : row.Username), perms.IsAdministrator);
    }

    private static string RequireText(string? value, string field, string label, int max)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) throw new DomainValidationException(field, $"{label} is required.");
        if (text.Length > max) throw new DomainValidationException(field, $"{label} must be at most {max:N0} characters.");
        if (Markup().IsMatch(text)) throw new DomainValidationException(field, $"{label} must be plain text (no HTML).");
        return text;
    }

    private static string ParsePriority(string? value)
    {
        var p = value?.Trim();
        if (string.Equals(p, AnnouncementPriorities.Info, StringComparison.OrdinalIgnoreCase)) return AnnouncementPriorities.Info;
        if (string.Equals(p, AnnouncementPriorities.Warning, StringComparison.OrdinalIgnoreCase)) return AnnouncementPriorities.Warning;
        throw new DomainValidationException("priority", "Priority must be Info or Warning.");
    }

    private static string StatusOf(Announcement a, DateTimeOffset now) =>
        a.RecalledAt is not null ? AnnouncementStatuses.Recalled
        : a.ExpiresAt is { } e && e <= now ? AnnouncementStatuses.Expired
        : a.ScheduledAt is { } s && s > now ? AnnouncementStatuses.Scheduled
        : AnnouncementStatuses.Active;

    private static AnnouncementItem ToItem(Announcement a, DateTimeOffset now) => new(
        a.Id, a.Title, a.Message, a.Priority, a.SenderName,
        a.Targets.Where(t => t.BranchId != null).Select(t => t.BranchId!.Value).ToList(),
        a.Targets.Where(t => t.RoleId != null).Select(t => t.RoleId!.Value).ToList(),
        a.ScheduledAt, a.ExpiresAt, a.CreatedAt, a.RecalledAt, a.RecipientCountAtSend, StatusOf(a, now));

    private static string? Trim(string? value, int max) => value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}
