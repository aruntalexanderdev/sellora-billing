using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// Stages a warning notification for the holders of <c>Payments.GatewayManage</c> (company level). The job and the webhook run without a signed-in member,
/// so this writes the rows directly (like the publisher, in the caller's unit of work, never SaveChanges) with no actor. A dedup key keeps a retried run quiet.
/// </summary>
internal static class GatewayNotifications
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const string Permission = "Payments.GatewayManage";

    public static async Task StageAsync(SelloraDbContext db, string type, Guid subjectId, string dedupKey, object payload, CancellationToken ct)
    {
        if (db.Notifications.Local.Any(n => n.DedupKey == dedupKey) || await db.Notifications.AnyAsync(n => n.DedupKey == dedupKey, ct)) return;
        var companyId = db.CompanyContext.RequireCompanyId();
        var now = DateTimeOffset.UtcNow;
        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Type = type,
            Category = NotificationCategories.Administration,
            Kind = NotificationKinds.Info,
            Priority = NotificationPriorities.Warning,
            SubjectType = "PaymentGateway",
            SubjectId = subjectId,
            Payload = JsonSerializer.Serialize(payload, Json),
            DedupKey = dedupKey,
            CreatedAt = now,
            PublishedAt = now,
        };
        notification.Audiences.Add(new NotificationAudience
        {
            CompanyId = companyId, NotificationId = notification.Id, AudienceKey = NotificationAudienceKeys.Company(Permission), PermissionCode = Permission, PublishedAt = now,
        });
        db.Notifications.Add(notification);
    }
}
