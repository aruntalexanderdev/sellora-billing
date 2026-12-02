using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Signals the real-time layer only after notification rows are committed (AC29, AC31, NT-D28). One instance per DbContext scope.
/// SavingChanges notes the companies of Added/Modified <see cref="Notification"/> rows; SavedChanges flushes them when no transaction is
/// ambient, otherwise they wait for TransactionCommitted (flush) or TransactionRolledBack / SaveChangesFailed (discard). Signalling never throws.
/// </summary>
public sealed class NotificationCommitInterceptor(INotificationSignal signal, ILogger<NotificationCommitInterceptor> logger)
    : SaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly HashSet<Guid> _staged = [];
    private readonly HashSet<Guid> _awaitingCommit = [];
    // N5: Added notifications that may be pushed (Action or Announcements); same stage -> commit -> flush path as the refresh signal.
    private readonly List<PushCandidate> _stagedPush = [];
    private readonly List<PushCandidate> _awaitingPush = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Note(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Saved(eventData.Context?.Database.CurrentTransaction is not null);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Saved(eventData.Context?.Database.CurrentTransaction is not null);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => ClearStaged();

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        ClearStaged();
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Committed();

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Committed();
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => RolledBack();

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        RolledBack();
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => RolledBack();

    public Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        RolledBack();
        return Task.CompletedTask;
    }

    internal void Note(DbContext? context)
    {
        try
        {
            if (context is null) return;
            foreach (var entry in context.ChangeTracker.Entries<Notification>())
            {
                if (entry.State is EntityState.Added or EntityState.Modified) _staged.Add(entry.Entity.CompanyId);
                var n = entry.Entity;
                if (entry.State == EntityState.Added && n.Id != Guid.Empty
                    && ((n.Kind == NotificationKinds.Action && n.IsOpen) || n.Category == NotificationCategories.Announcements))
                {
                    _stagedPush.Add(new PushCandidate(n.CompanyId, n.Id));
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not note notification changes for the real-time signal.");
        }
    }

    internal void Saved(bool inTransaction)
    {
        if (_staged.Count == 0 && _stagedPush.Count == 0) return;
        if (inTransaction)
        {
            _awaitingCommit.UnionWith(_staged);
            _awaitingPush.AddRange(_stagedPush);
            ClearStaged();
            return;
        }
        Flush(_staged);
        FlushPush(_stagedPush);
        ClearStaged();
    }

    internal void Committed()
    {
        Flush(_awaitingCommit);
        FlushPush(_awaitingPush);
        _awaitingCommit.Clear();
        _awaitingPush.Clear();
    }

    internal void RolledBack()
    {
        _awaitingCommit.Clear();
        _awaitingPush.Clear();
        ClearStaged();
    }

    private void ClearStaged()
    {
        _staged.Clear();
        _stagedPush.Clear();
    }

    private void FlushPush(List<PushCandidate> items)
    {
        foreach (var item in items)
        {
            try
            {
                signal.SignalPush(item.CompanyId, item.NotificationId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not queue the notification push signal.");
            }
        }
    }

    private void Flush(HashSet<Guid> companies)
    {
        foreach (var companyId in companies)
        {
            try
            {
                signal.Signal(companyId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not queue the notification refresh signal.");
            }
        }
    }
}
