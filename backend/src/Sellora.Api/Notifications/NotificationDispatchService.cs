using Microsoft.AspNetCore.SignalR;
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
    TimeSpan? window = null) : BackgroundService
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(2);

    private readonly TimeSpan _window = window ?? DefaultWindow;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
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
