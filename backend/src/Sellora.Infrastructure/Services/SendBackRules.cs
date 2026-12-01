using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>FI-D58 earmark bookkeeping shared by the receiving and shipment services.</summary>
internal static class SendBackRules
{
    /// <summary>Cancels a Planned send-back and gives its quantity back to the open discrepancy of each consignment line.</summary>
    public static async Task ReleaseAsync(SelloraDbContext db, ConsignmentSendBack sendBack, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        if (sendBack.Status != SendBackStatus.Planned) throw new InvalidOperationException($"Send-back {sendBack.Id} is {sendBack.Status}; only a planned one can be released.");
        if (sendBack.Lines.Count == 0) await db.Entry(sendBack).Collection(b => b.Lines).LoadAsync(ct);
        await ReleaseEarmarksAsync(db, sendBack, ct);
        sendBack.Status = SendBackStatus.Cancelled;
        sendBack.CancelledAt = now;
        sendBack.CancelledByUserId = userId;
    }

    /// <summary>Removes the send-back's quantities from the lines' pending earmarks (cancel, or once the warehouse has counted it).</summary>
    public static async Task ReleaseEarmarksAsync(SelloraDbContext db, ConsignmentSendBack sendBack, CancellationToken ct)
    {
        var ids = sendBack.Lines.Select(l => l.ConsignmentLineId).Distinct().ToList();
        var lines = await db.ConsignmentLines.Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        foreach (var l in sendBack.Lines)
        {
            var line = lines[l.ConsignmentLineId];
            if (l.Bucket == DispositionBucket.Damaged) line.SendBackPendingDamagedBaseQty -= l.BaseQty;
            else line.SendBackPendingRejectedBaseQty -= l.BaseQty;
        }
    }

    public static decimal Pending(ConsignmentLine line, DispositionBucket bucket) => bucket switch
    {
        DispositionBucket.Damaged => line.SendBackPendingDamagedBaseQty,
        DispositionBucket.Rejected => line.SendBackPendingRejectedBaseQty,
        _ => 0m,
    };
}
