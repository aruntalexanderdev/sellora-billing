using Sellora.Infrastructure.Services;

namespace Sellora.Api.Notifications;

/// <summary>
/// The first hosted job (notifications N4). Three triggers, none of which needs the process to stay up (App Service F1 sleeps, no Always On):
/// an hourly cleanup tick, a 1-minute tick that releases due scheduled announcements, and the poke from <see cref="NotificationMaintenancePokeMiddleware"/>
/// (first request after wake-up). Every attempt is exception-safe; the loop only ends on shutdown.
/// </summary>
public sealed class NotificationMaintenanceService(NotificationMaintenanceJob job, NotificationMaintenancePoke poke, TimeProvider time, ILogger<NotificationMaintenanceService> logger) : BackgroundService
{
    public static readonly TimeSpan CleanupPeriod = TimeSpan.FromHours(1);
    public static readonly TimeSpan ReleasePeriod = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Guarded(CleanupLoop, stoppingToken), Guarded(ReleaseLoop, stoppingToken), Guarded(PokeLoop, stoppingToken));

    private async Task Guarded(Func<CancellationToken, Task> loop, CancellationToken ct)
    {
        try { await loop(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogError(ex, "A notification maintenance loop stopped unexpectedly."); }
    }

    private async Task CleanupLoop(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(CleanupPeriod, time);
        while (await timer.WaitForNextTickAsync(ct)) await job.RunCleanupAsync(MaintenanceTrigger.Timer, ct);
    }

    private async Task ReleaseLoop(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ReleasePeriod, time);
        while (await timer.WaitForNextTickAsync(ct)) await job.ReleaseScheduledAsync(ct);
    }

    private async Task PokeLoop(CancellationToken ct)
    {
        while (await poke.Reader.WaitToReadAsync(ct))
        {
            while (poke.Reader.TryRead(out _)) { }
            await job.RunCleanupAsync(MaintenanceTrigger.Poke, ct);
            await job.ReleaseScheduledAsync(ct);
        }
    }
}

/// <summary>After authentication: arms the maintenance poke for authenticated requests and continues at once; the job runs on the hosted service, never in the request (AC45).</summary>
public sealed class NotificationMaintenancePokeMiddleware(RequestDelegate next, NotificationMaintenancePoke poke)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true) poke.Poke();
        return next(context);
    }
}
