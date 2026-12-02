using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Stages <see cref="Notification"/> + <see cref="NotificationAudience"/> rows in the caller's unit of work, like <see cref="AuditLog"/>: never SaveChanges,
/// so a rollback leaves nothing (NT-D16, E18). No-op when the scope has no membership (seeder, startup migrations, jobs, platform reset - AC20).
/// The actor name and branch are snapshotted (BR6, NT-D6); the actor is always excluded (NT-D5). An open action / DedupKey that already exists is skipped
/// so a retry never hits the unique-index backstop.
/// </summary>
public sealed class NotificationPublisher(SelloraDbContext db, IMembershipContext membership, IBranchContext branches) : INotificationPublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Actor(Guid UserId, string Name, string? BranchName);

    private Actor? _actor;

    public async Task PublishAsync(NotificationEvent e, CancellationToken ct = default)
    {
        if (membership.MembershipId is null) return;
        Validate(e);

        var audience = BuildAudienceKeys(e);
        if (audience.Count == 0) return; // nobody could ever see it

        var actor = await ResolveActorAsync(ct);

        if (e.DedupKey is { } dedup)
        {
            if (db.Notifications.Local.Any(n => n.DedupKey == dedup)) return;
            if (await db.Notifications.AnyAsync(n => n.DedupKey == dedup, ct)) return;
        }
        if (e.ActionType is { } actionType && e.SubjectId is { } subjectId && await OpenActionExistsAsync(actionType, subjectId, ct)) return;

        var companyId = db.CompanyContext.RequireCompanyId();
        var now = DateTimeOffset.UtcNow;
        var publishedAt = e.PublishedAt ?? now;
        var excluded = e.ExcludedUserIds.Append(actor.UserId).Distinct().ToArray();
        var related = e.AudienceBranches.Where(b => b.HasValue).Select(b => b!.Value)
            .Concat(e.LabelBranchId is { } l ? [l] : []).Distinct().ToArray();

        var notification = new Notification
        {
            Id = e.Id ?? Guid.NewGuid(),
            CompanyId = companyId,
            Type = e.Type,
            Category = e.Category,
            Kind = e.Kind,
            Priority = e.Priority,
            ActorUserId = actor.UserId,
            ActorName = Trim(actor.Name, 200),
            ActorBranchName = Trim(actor.BranchName, 200),
            ExcludedUserIds = excluded,
            BranchId = e.LabelBranchId,
            RelatedBranchIds = related,
            DocumentType = e.Document?.Type,
            DocumentId = e.Document?.Id,
            DocumentNo = e.Document?.No,
            SubjectType = e.SubjectType,
            SubjectId = e.SubjectId,
            ActionType = e.ActionType,
            IsOpen = e.Kind == NotificationKinds.Action,
            Payload = JsonSerializer.Serialize(e.Payload ?? new { }, Json),
            DedupKey = e.DedupKey,
            CreatedAt = now,
            PublishedAt = publishedAt,
            ExpiresAt = e.ExpiresAt,
        };
        foreach (var (key, code) in audience) // code is null for explicit (announcement) keys
        {
            notification.Audiences.Add(new NotificationAudience
            {
                CompanyId = companyId, NotificationId = notification.Id, AudienceKey = key, PermissionCode = code, PublishedAt = publishedAt,
            });
        }
        db.Notifications.Add(notification);
    }

    public async Task CloseActionsAsync(Guid subjectId, IReadOnlyCollection<string> actionTypes, CancellationToken ct = default)
    {
        if (membership.MembershipId is null || actionTypes.Count == 0) return;
        var actor = await ResolveActorAsync(ct);
        var types = actionTypes.ToArray();

        // Tracked updates (InMemory cannot ExecuteUpdate). Staged-but-unsaved rows of this unit of work are closed too.
        var rows = await db.Notifications.Where(n => n.IsOpen && n.SubjectId == subjectId && n.ActionType != null && types.Contains(n.ActionType)).ToListAsync(ct);
        foreach (var local in db.Notifications.Local.Where(n => n.IsOpen && n.SubjectId == subjectId && n.ActionType != null && types.Contains(n.ActionType)))
        {
            if (!rows.Contains(local)) rows.Add(local);
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var n in rows)
        {
            n.IsOpen = false;
            n.ClosedAt = now;
            n.ClosedByUserId = actor.UserId;
        }
    }

    private async Task<bool> OpenActionExistsAsync(string actionType, Guid subjectId, CancellationToken ct)
    {
        if (db.Notifications.Local.Any(n => n.IsOpen && n.ActionType == actionType && n.SubjectId == subjectId)) return true;
        var ids = await db.Notifications.Where(n => n.IsOpen && n.ActionType == actionType && n.SubjectId == subjectId).Select(n => n.Id).ToListAsync(ct);
        if (ids.Count == 0) return false;
        // A row closed earlier in this unit of work still reads IsOpen in the database until SaveChanges.
        var closedHere = db.Notifications.Local.Where(n => !n.IsOpen).Select(n => n.Id).ToHashSet();
        return ids.Any(id => !closedHere.Contains(id));
    }

    // (AudienceKey, PermissionCode) pairs: required permissions (any-of) x audience branches, plus the any-holder key per code.
    private static List<(string Key, string? Code)> BuildAudienceKeys(NotificationEvent e)
    {
        if (e.AudienceKeys.Count > 0) return e.AudienceKeys.Distinct().Select(k => (k, (string?)null)).ToList();
        var rows = new List<(string, string?)>();
        foreach (var code in e.RequiredPermissions.Distinct())
        {
            foreach (var branch in e.AudienceBranches.Distinct())
            {
                rows.Add((branch is { } b ? NotificationAudienceKeys.Branch(code, b) : NotificationAudienceKeys.Company(code), code));
            }
            if (e.AnyHolder) rows.Add((NotificationAudienceKeys.Any(code), code));
        }
        return rows.Distinct().ToList();
    }

    private static void Validate(NotificationEvent e)
    {
        var isAction = e.Kind == NotificationKinds.Action;
        if (isAction != (e.ActionType is not null) || (isAction && e.SubjectId is null))
        {
            throw new ArgumentException("An Action notification needs an ActionType and a SubjectId; an Info notification must have neither.", nameof(e));
        }
        if (e.RequiredPermissions.Count == 0 && e.AudienceKeys.Count == 0) throw new ArgumentException("A notification needs at least one required permission or audience key.", nameof(e));
    }

    private async Task<Actor> ResolveActorAsync(CancellationToken ct)
    {
        if (_actor is not null) return _actor;
        var row = await db.UserCompanyMemberships.AsNoTracking()
            .Where(m => m.Id == membership.RequireMembershipId())
            .Select(m => new { m.UserId, m.User.FirstName, m.User.LastName, m.User.Username })
            .SingleAsync(ct);
        var name = $"{row.FirstName} {row.LastName}".Trim();
        string? branchName = null;
        if (branches.ActiveBranchId is { } branchId)
        {
            branchName = await db.Branches.AsNoTracking().Where(b => b.Id == branchId).Select(b => b.Name).FirstOrDefaultAsync(ct);
        }
        return _actor = new Actor(row.UserId, name.Length > 0 ? name : row.Username, branchName);
    }

    private static string? Trim(string? value, int max) => value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}
