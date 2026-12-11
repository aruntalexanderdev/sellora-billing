using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Forgot-password step 1 (docs/features/forgot-password.md). The request is anonymous, so the user and their single active membership are
/// resolved without a company context; the notification is then published in a fresh DI scope bound to that company and membership, so the
/// normal publisher (audience keys, actor snapshot, open-action dedup, commit signal) applies unchanged. The requester is the actor and
/// therefore never sees it (NT-D5).
/// </summary>
public sealed class PasswordResetRequestService(SelloraDbContext db, IServiceScopeFactory scopes, ILogger<PasswordResetRequestService> logger)
    : IPasswordResetRequestService
{
    private static readonly string[] CompanyFilter = [CompanyQueryFilter.Name];

    public async Task<PasswordResetRequestOutcome> RequestAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        // The unique index on Email is case-sensitive: two rows differing only by case are ambiguous, so neither gets a request.
        var users = await db.Users.AsNoTracking()
            .Where(u => u.Email.ToLower() == normalized && u.Status != UserStatus.Disabled)
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username })
            .Take(2)
            .ToListAsync(ct);
        if (users.Count != 1) return PasswordResetRequestOutcome.UnknownOrInactive;
        var user = users[0];

        var memberships = await db.UserCompanyMemberships.AsNoTracking()
            .Where(m => m.UserId == user.Id && m.Status == MembershipStatus.Active && m.Company.IsActive)
            .Select(m => new { m.Id, m.CompanyId, m.AccessVersion })
            .Take(2)
            .ToListAsync(ct);
        if (memberships.Count != 1)
        {
            logger.LogInformation("Forgot-password request for user {UserId} not raised: {Count} active company memberships.", user.Id, memberships.Count);
            return PasswordResetRequestOutcome.NotSingleCompany;
        }
        var membership = memberships[0];

        // No company context yet: explicit membership + company predicates (same documented bypass as the company-context middleware).
        var branches = await db.UserBranchAssignments.IgnoreQueryFilters(CompanyFilter).AsNoTracking()
            .Where(a => a.CompanyId == membership.CompanyId && a.UserCompanyMembershipId == membership.Id && a.Status == AssignmentStatus.Active)
            .Select(a => new { a.BranchId, a.IsPrimary })
            .ToListAsync(ct);

        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<CompanyContext>().Set(membership.CompanyId);
        sp.GetRequiredService<MembershipContext>().Set(membership.Id, membership.AccessVersion);
        sp.GetRequiredService<BranchContext>().Set(null, null);
        var scopedDb = sp.GetRequiredService<SelloraDbContext>();
        var publisher = sp.GetRequiredService<INotificationPublisher>();

        // FP-D3: every reset-permission holder at once - branch holders of the user's branches, company-wide holders (null = company endpoint)
        // and Administrators (they hold every code company-wide).
        var audience = branches.Select(b => (Guid?)b.BranchId).Distinct().Append(null).ToList();
        var name = $"{user.FirstName} {user.LastName}".Trim();
        await publisher.PublishAsync(new NotificationEvent
        {
            Type = NotificationTypes.PasswordResetRequested,
            Category = NotificationCategories.Administration,
            Kind = NotificationKinds.Action,
            Priority = NotificationPriorities.Action,
            RequiredPermissions = ["Branch.Users.ResetPassword", "Users.ResetPassword"],
            AudienceBranches = audience,
            LabelBranchId = branches.FirstOrDefault(b => b.IsPrimary)?.BranchId ?? branches.FirstOrDefault()?.BranchId,
            Document = new NotificationDocument(NotificationDocumentTypes.User, user.Id, user.Username),
            SubjectType = NotificationDocumentTypes.User,
            SubjectId = user.Id,
            ActionType = NotificationActionTypes.UserResetPassword,
            Payload = new { userId = user.Id, displayName = name.Length > 0 ? name : user.Username, username = user.Username },
        }, ct);

        if (!scopedDb.ChangeTracker.HasChanges()) return PasswordResetRequestOutcome.AlreadyOpen; // BR4: the publisher skipped an open duplicate

        try
        {
            await scopedDb.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // A concurrent request won the open-action unique index: same outcome as the dedup above.
            logger.LogInformation(ex, "Forgot-password request for user {UserId} lost a concurrent insert; treating as already open.", user.Id);
            return PasswordResetRequestOutcome.AlreadyOpen;
        }
        return PasswordResetRequestOutcome.Requested;
    }
}
