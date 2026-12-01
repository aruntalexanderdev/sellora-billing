using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Builders and null-safe wrappers for the notification hook points. Services take <see cref="INotificationPublisher"/> as an optional constructor
/// argument (null in unit tests that do not care), so a hook is <c>await notifications.PublishEventAsync(...)</c> before the existing SaveChanges.
/// Payloads are structured parameters only: never unit or average cost in Pay/Refund/Return events (NT-D52).
/// </summary>
internal static class NotificationHooks
{
    // Not named PublishAsync: the instance method would win over an extension and a null publisher (tests, tools) would throw.
    public static Task PublishEventAsync(this INotificationPublisher? publisher, NotificationEvent e, CancellationToken ct) =>
        publisher is null ? Task.CompletedTask : publisher.PublishAsync(e, ct);

    public static Task CloseAsync(this INotificationPublisher? publisher, Guid subjectId, CancellationToken ct, params string[] actionTypes) =>
        publisher is null ? Task.CompletedTask : publisher.CloseActionsAsync(subjectId, actionTypes, ct);

    /// <summary>An information item (read-only). Priority Info (blue) unless <paramref name="warning"/> (amber).</summary>
    public static NotificationEvent Fyi(
        string type, string category, string[] permissions, IEnumerable<Guid?> branches, Guid? labelBranch, NotificationDocument? document, object payload,
        bool warning = false, bool anyHolder = false, string? dedupKey = null, string? subjectType = null, Guid? subjectId = null) => new()
    {
        Type = type,
        Category = category,
        Kind = NotificationKinds.Info,
        Priority = warning ? NotificationPriorities.Warning : NotificationPriorities.Info,
        RequiredPermissions = permissions,
        AudienceBranches = branches.Distinct().ToList(),
        AnyHolder = anyHolder,
        LabelBranchId = labelBranch,
        Document = document,
        SubjectType = subjectType,
        SubjectId = subjectId,
        Payload = payload,
        DedupKey = dedupKey,
    };

    /// <summary>An action-needed item (red, or amber when <paramref name="warning"/>); open until <see cref="INotificationPublisher.CloseActionsAsync"/> closes it for everyone.</summary>
    public static NotificationEvent Action(
        string type, string category, string actionType, string[] permissions, IEnumerable<Guid?> branches, Guid? labelBranch, NotificationDocument? document,
        string subjectType, Guid subjectId, object payload, IEnumerable<Guid?>? excluded = null, bool warning = false) => new()
    {
        Type = type,
        Category = category,
        Kind = NotificationKinds.Action,
        Priority = warning ? NotificationPriorities.Warning : NotificationPriorities.Action,
        RequiredPermissions = permissions,
        AudienceBranches = branches.Distinct().ToList(),
        LabelBranchId = labelBranch,
        Document = document,
        SubjectType = subjectType,
        SubjectId = subjectId,
        ActionType = actionType,
        Payload = payload,
        ExcludedUserIds = (excluded ?? []).Where(u => u.HasValue).Select(u => u!.Value).Distinct().ToList(),
    };

    // ---- transfers

    public static NotificationDocument TransferDoc(StockTransfer t) => new(NotificationDocumentTypes.StockTransfer, t.Id, t.TransferNo);

    /// <summary>Source and destination branches of a transfer (a null entry = a company-level endpoint).</summary>
    public static Guid?[] TransferBranches(StockTransfer t) => [t.SourceBranchId, t.DestinationBranchId];

    public static object TransferPayload(StockTransfer t, string? reason = null, object? extra = null) => new
    {
        transferNo = t.TransferNo,
        status = t.Status.ToString(),
        sourceBranchId = t.SourceBranchId,
        destinationBranchId = t.DestinationBranchId,
        reason,
        extra,
    };

    // ---- consignments

    public static NotificationDocument ConsignmentDoc(Consignment c) => new(NotificationDocumentTypes.Consignment, c.Id, c.ConsignmentNo);

    public static object ConsignmentPayload(Shipment s, Consignment c, object? extra = null) => new
    {
        consignmentNo = c.ConsignmentNo,
        shipmentNo = s.ShipmentNo,
        shipmentId = s.Id,
        status = c.Status.ToString(),
        sourceBranchId = s.BranchId,
        destinationBranchId = c.DestinationBranchId,
        extra,
    };
}

/// <summary>Master-data events (tax, prices, products, categories): company-wide, visible to any holder of a required permission (NT-D47).</summary>
internal static class MasterNotifications
{
    public static readonly string[] Tax = ["Tax.View", "Tax.Manage"];
    public static readonly string[] Price = ["Sales.View", "Inventory.Price"];
    public static readonly string[] Product = ["Inventory.View"];

    public static Task PublishAsync(INotificationPublisher? publisher, string type, string[] permissions, string documentType, Guid? documentId, string? documentNo, object payload, CancellationToken ct)
    {
        var document = documentId is { } id ? new NotificationDocument(documentType, id, documentNo is { Length: > 50 } ? documentNo[..50] : documentNo) : null;
        return publisher.PublishEventAsync(NotificationHooks.Fyi(type, NotificationCategories.Masters, permissions, [], null, document, payload, anyHolder: true), ct);
    }

    /// <summary>old -> new pairs (BR14) for the fields that differ; empty when nothing changed.</summary>
    public static List<object> Changes(params (string Field, object? Old, object? New)[] fields) =>
        fields.Where(f => !Equals(f.Old, f.New)).Select(f => (object)new { field = f.Field, old = f.Old, @new = f.New }).ToList();
}
