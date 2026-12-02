using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Sends the push for committed notifications (N5; AC50-AC52, NT-D51, NT-D52). Runs on the API's hosted dispatcher, after commit, never in a request.
/// Pushed: open Action items and announcements already published (a scheduled one is skipped until the N4 release enqueues it again).
/// Recipients are resolved at send time: only users who HAVE a subscription in the company are evaluated, with the same access rules as the bell
/// (<see cref="NotificationAccessService.LoadAsync"/>: audience keys / wide codes with their "since"), minus the actor and <see cref="Notification.ExcludedUserIds"/>.
/// Delivery: bounded concurrency, per-send timeout; Gone (404/410) deletes the row; other failures count per dispatch cycle and the row is deleted after
/// <see cref="MaxConsecutiveFailures"/> consecutive failed cycles. Never throws.
/// </summary>
public sealed class NotificationPushDispatcher(
    IServiceScopeFactory scopes, IEnumerable<IPushSender> senders, TimeProvider time, ILogger<NotificationPushDispatcher> logger) : INotificationPushDispatcher
{
    public const int MaxConsecutiveFailures = 5;
    public const int MaxConcurrency = 8;
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<IPushSender> _senders = senders.ToList();

    public bool IsEnabled => _senders.Any(s => s.IsEnabled);

    public async Task DispatchAsync(IReadOnlyCollection<PushCandidate> committed, CancellationToken ct)
    {
        if (!IsEnabled || committed.Count == 0) return;
        foreach (var group in committed.GroupBy(c => c.CompanyId))
        {
            try
            {
                await DispatchCompanyAsync(group.Key, group.Select(c => c.NotificationId).Distinct().ToList(), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not send push notifications for a company.");
            }
        }
    }

    private async Task DispatchCompanyAsync(Guid companyId, List<Guid> ids, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<CompanyContext>().Set(companyId);
        sp.GetRequiredService<BranchContext>().Set(null, null); // platform-side evaluation: every branch
        var db = sp.GetRequiredService<SelloraDbContext>();

        var channels = _senders.Where(s => s.IsEnabled).Select(s => s.Channel).ToArray();
        var subscriptions = await db.PushSubscriptions.Where(p => channels.Contains(p.Channel)).ToListAsync(ct);
        if (subscriptions.Count == 0) return;

        var now = time.GetUtcNow();
        var notifications = await db.Notifications.AsNoTracking().Include(n => n.Audiences)
            .Where(n => ids.Contains(n.Id) && n.PublishedAt <= now && n.RevokedAt == null && (n.ExpiresAt == null || n.ExpiresAt > now)
                && ((n.Kind == NotificationKinds.Action && n.IsOpen) || n.Category == NotificationCategories.Announcements))
            .ToListAsync(ct);
        if (notifications.Count == 0) return;

        var userIds = subscriptions.Select(s => s.UserId).Distinct().ToList();
        var memberships = await db.UserCompanyMemberships.AsNoTracking()
            .Where(m => userIds.Contains(m.UserId) && m.Status == MembershipStatus.Active && m.User.Status != UserStatus.Disabled)
            .Select(m => new { m.Id, m.UserId }).ToListAsync(ct);
        var access = new Dictionary<Guid, NotificationAccess>();
        foreach (var m in memberships)
        {
            var a = await NotificationAccessService.LoadAsync(db, m.Id, ct);
            if (!a.IsEmpty) access[m.UserId] = a;
        }

        // Work list per subscription: its payloads, in notification order.
        var work = new List<(PushSubscription Subscription, List<PushPayload> Payloads)>();
        foreach (var sub in subscriptions)
        {
            if (!access.TryGetValue(sub.UserId, out var a)) continue;
            var payloads = notifications.Where(n => Recipient(n, sub.UserId, a)).OrderBy(n => n.PublishedAt).Select(Payload).ToList();
            if (payloads.Count > 0) work.Add((sub, payloads));
        }
        if (work.Count == 0) return;

        using var gate = new SemaphoreSlim(MaxConcurrency);
        var outcomes = await Task.WhenAll(work.Select(async w =>
        {
            await gate.WaitAsync(ct);
            try { return (w.Subscription, Result: await SendAllAsync(w.Subscription, w.Payloads, ct)); }
            finally { gate.Release(); }
        }));

        foreach (var (sub, result) in outcomes)
        {
            switch (result)
            {
                case PushSendResult.Sent:
                    sub.LastSuccessAt = now;
                    sub.FailureCount = 0;
                    break;
                case PushSendResult.Gone:
                    db.PushSubscriptions.Remove(sub);
                    break;
                default:
                    sub.LastFailureAt = now;
                    sub.FailureCount++;
                    if (sub.FailureCount >= MaxConsecutiveFailures) db.PushSubscriptions.Remove(sub);
                    break;
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateException)
        {
            logger.LogWarning(ex, "Could not record push delivery results (a subscription changed meanwhile).");
        }
    }

    /// <summary>One subscription, its payloads in order. Gone stops at once; otherwise Sent when any went through, else Failed.</summary>
    private async Task<PushSendResult> SendAllAsync(PushSubscription sub, List<PushPayload> payloads, CancellationToken ct)
    {
        var sender = _senders.FirstOrDefault(s => s.IsEnabled && s.Channel == sub.Channel);
        if (sender is null) return PushSendResult.Failed;
        var sent = false;
        foreach (var payload in payloads)
        {
            PushSendResult r;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(SendTimeout);
                r = await sender.SendAsync(sub, payload, timeout.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                r = PushSendResult.Failed; // includes the per-send timeout
            }
            if (r == PushSendResult.Gone) return PushSendResult.Gone;
            if (r == PushSendResult.Sent) sent = true;
        }
        return sent ? PushSendResult.Sent : PushSendResult.Failed;
    }

    /// <summary>The user is not the actor, not excluded, and their access matches an audience row of the notification (wide code by permission code, or key), published at or after "since".</summary>
    internal static bool Recipient(Notification n, Guid userId, NotificationAccess access)
    {
        if (n.ActorUserId == userId || n.ExcludedUserIds.Contains(userId)) return false;
        foreach (var row in n.Audiences)
        {
            if (row.PermissionCode is { } code && access.WideCodes.TryGetValue(code, out var wide) && row.PublishedAt >= wide) return true;
            if (access.Keys.TryGetValue(row.AudienceKey, out var since) && row.PublishedAt >= since) return true;
        }
        return false;
    }

    /// <summary>Generic lock-screen text by type (NT-D51/52): no amounts, document numbers, product names or announcement text. Deep link = <c>/?notification={id}</c> (relative).</summary>
    internal static PushPayload Payload(Notification n)
    {
        var body = n.Category == NotificationCategories.Announcements
            ? $"New announcement from {(string.IsNullOrWhiteSpace(n.ActorBranchName) ? "your company" : n.ActorBranchName.Trim())}"
            : n.ActionType switch
            {
                NotificationActionTypes.TransferApproveRequest => "A transfer request needs your approval",
                NotificationActionTypes.TransferApprove => "A transfer needs your approval",
                NotificationActionTypes.TransferDispatch => "A transfer is ready to dispatch",
                NotificationActionTypes.ConsignmentReceive => "A consignment is ready to receive",
                NotificationActionTypes.ReceiptApprove => "A receipt needs your approval",
                NotificationActionTypes.ShortageResolve => "A transfer shortage needs resolving",
                NotificationActionTypes.SendBackReceive => "A send-back is ready to receive",
                _ => "An item needs your action",
            };
        return new PushPayload("Sellora", body, $"/?notification={n.Id}", n.Id.ToString());
    }
}
