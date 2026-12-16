using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Payments;

/// <summary>Rules other services apply to open gateway items of an invoice. Stages changes in the caller's unit of work; the gateway-side close is done by the job (GatewayClosedAt stays null).</summary>
internal static class GatewayLifecycle
{
    /// <summary>Sale cancelled or returned: open gateway QRs and payment links are cancelled locally (edge cases: later money becomes excess, PG-D5). Manual (Level 1) attempts are untouched.</summary>
    public static async Task CancelOpenForInvoiceAsync(SelloraDbContext db, Guid salesInvoiceId, Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var attempts = await db.UpiPaymentAttempts
            .Where(a => a.SalesInvoiceId == salesInvoiceId && a.Provider != PaymentProvider.Manual && a.Status == UpiPaymentAttemptStatus.Pending).ToListAsync(ct);
        foreach (var attempt in attempts)
        {
            PaymentGatewayService.CloseAttempt(attempt, now, userId, "SaleCancelled");
            GatewaySupport.Audit(db, AuditActions.GatewayAttemptCancelled, AuditTargets.UpiPaymentAttempt, attempt.Id, userId, null, null, new { Reason = "SaleCancelled" });
        }
        var links = await db.PaymentLinks
            .Where(l => l.SalesInvoiceId == salesInvoiceId && (l.Status == PaymentLinkStatus.Active || l.Status == PaymentLinkStatus.Creating)).ToListAsync(ct);
        foreach (var link in links)
        {
            link.Status = PaymentLinkStatus.Cancelled;
            link.CancelledAt = now;
            link.CancelledByUserId = userId;
            link.NextCheckAt = null;
            GatewaySupport.Audit(db, AuditActions.GatewayLinkCancelled, AuditTargets.PaymentLink, link.Id, userId, null, null, new { Reason = "SaleCancelled" });
        }
    }
}
