using Sellora.Infrastructure.Payments;

namespace Sellora.Api.Payments;

/// <summary>
/// Hosts <see cref="PaymentGatewayJob"/> (docs/features/payment-gateway.md, Background job): a 15 s tick that checks Pending gateway QRs and open links, closes cancelled
/// ones at the gateway, reconciles refunds, re-processes stored webhook events and purges old raw payloads. Safe on several instances (the job claims rows with SKIP LOCKED).
/// A tick never throws; the loop only ends on shutdown. <c>PaymentGateway:JobEnabled=false</c> turns it off. The POS also drives the same check on demand (GET attempt),
/// so confirmation works even when the host sleeps.
/// </summary>
public sealed class PaymentGatewayMaintenanceService(PaymentGatewayJob job, TimeProvider time, ILogger<PaymentGatewayMaintenanceService> logger) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Tick, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await job.RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The payment gateway maintenance loop stopped unexpectedly.");
        }
    }
}
