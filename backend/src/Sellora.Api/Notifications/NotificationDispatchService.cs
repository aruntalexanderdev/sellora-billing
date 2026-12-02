using Microsoft.AspNetCore.SignalR;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Services;

namespace Sellora.Api.Notifications;

/// <summary>Sends the argument-less "refresh" to one company group. A seam so the dispatcher is testable without a SignalR host.</summary>
public interface INotificationBroadcaster
{
    Task SendRefreshAsync(Guid companyId, CancellationToken ct);
}

public sealed class SignalRNotificationBroadcaster(IHubContext<NotificationsHub> hub) : INotificationBroadcaster
{
    public Task SendRefreshAsync(Guid companyId, CancellationToken ct) =>
        hub.Clients.Group(NotificationsHub.GroupName(companyId)).SendAsync(NotificationsHub.RefreshMethod, ct);
}

/// <summary>
/// Reads committed-notification signals and sends at most one <c>refresh()</c> per company per coalescing window (about 2 s, AC29).
/// A failed send is logged and never stops the loop; the client's polling fallback covers it.
/// </summary>
public sealed class NotificationDispatchService(
    NotificationSignalQueue queue,
    INotificationBroadcaster broadcaster,
    ILogger<NotificationDispatchService> logger,
    TimeProvider timeProvider,
    TimeSpan? window = null,
    INotificationPushDispatcher? push = null) : BackgroundService
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(2);

    private readonly TimeSpan _window = window ?? DefaultWindow;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        push is { IsEnabled: true } ? Task.WhenAll(RefreshLoopAsync(stoppingToken), PushLoopAsync(push, stoppingToken)) : RefreshLoopAsync(stoppingToken);

    /// <summary>
    /// N5: reads which notifications committed and pushes them, in its own loop so a slow push service never delays the refresh signal. One window of
    /// collection (like the refresh), then one dispatch; failures are logged inside the dispatcher and never stop the loop.
    /// </summary>
    private async Task PushLoopAsync(INotificationPushDispatcher dispatcher, CancellationToken stoppingToken)
    {
        var reader = queue.PushReader;
        var batch = new List<PushCandidate>();
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                await Task.Delay(_window, timeProvider, stoppingToken);
                while (reader.TryRead(out var item)) batch.Add(item);
                try
                {
                    await dispatcher.DispatchAsync(batch, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not send push notifications.");
                }
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RefreshLoopAsync(CancellationToken stoppingToken)
    {
        var reader = queue.Reader;
        var batch = new HashSet<Guid>();
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                // Collect everything arriving during the window; each company is notified once per window.
                await Task.Delay(_window, timeProvider, stoppingToken);
                while (reader.TryRead(out var companyId)) batch.Add(companyId);

                foreach (var companyId in batch)
                {
                    try
                    {
                        await broadcaster.SendRefreshAsync(companyId, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Could not send the notification refresh signal.");
                    }
                }
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
