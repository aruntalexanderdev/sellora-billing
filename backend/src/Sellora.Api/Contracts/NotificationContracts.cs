using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Sellora.Api.Contracts;

public record BranchLabelDto(Guid Id, string Code, string Name);

/// <summary>One bell item. <see cref="Payload"/> is the structured parameters (type + params); the frontend renders the text (NT-D15). <see cref="GroupKey"/> = DocumentType:DocumentId (BR12).</summary>
public record NotificationDto(
    Guid Id, string Type, string Category, string Kind, string Priority, DateTimeOffset PublishedAt,
    string? ActorName, string? ActorBranchName, Guid? BranchId, IReadOnlyList<BranchLabelDto> Branches,
    string? DocumentType, Guid? DocumentId, string? DocumentNo, string GroupKey,
    string? ActionType, bool IsOpen, JsonElement Payload, short PayloadVersion);

/// <summary><see cref="Unread"/> is capped at 100 (badge "99+").</summary>
public record NotificationCountDto(int Unread, int UnreadActions, DateTimeOffset? Latest);

/// <summary>Ids are validated by the service (1..200, field "ids"); no attributes on a positional record (ASP.NET rejects property-targeted validation there).</summary>
public record MarkReadRequest(Guid[]? Ids);

public record ReadAllRequest(DateTimeOffset? UpTo);

public record PendingActionItemDto(Guid NotificationId, string? DocumentType, Guid? DocumentId, string? DocumentNo, Guid? BranchId, string? BranchName, DateTimeOffset PublishedAt);

public record PendingActionGroupDto(string ActionType, int Count, IReadOnlyList<PendingActionItemDto> Items);

public record PendingActionsDto(int Total, IReadOnlyList<PendingActionGroupDto> Groups);

/// <summary><see cref="Status"/> is Ok, NotFound or NoAccess; always HTTP 200 so the UI shows the friendly message (BR17).</summary>
public record NotificationTargetDto(string Status, string? DocumentType, Guid? DocumentId, Guid? SwitchToBranchId);

// ---- Announcements (N3). Validation lives in AnnouncementService (field names title, message, priority, branchIds, roleIds, scheduledAt, expiresAt, recipients, reason),
// so these positional records carry no attributes and a missing property surfaces as the same field-level 400.

public record AnnouncementTargetsRequest(Guid[]? BranchIds, Guid[]? RoleIds);

public record AnnouncementPreviewDto(int RecipientCount);

public record CreateAnnouncementRequest(
    string? Title, string? Message, string? Priority, Guid[]? BranchIds, Guid[]? RoleIds, DateTimeOffset? ScheduledAt, DateTimeOffset? ExpiresAt,
    [MaxLength(2)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null); // message (D16) + title (D17)

public record RecallRequest(string? Reason, [MaxLength(1)] IReadOnlyList<AiAssistedFieldRequest>? AiAssistedFields = null);

/// <summary><see cref="Status"/> is Scheduled, Active, Expired or Recalled (computed at read time).</summary>
public record AnnouncementDto(
    Guid Id, string Title, string Message, string Priority, string SenderName,
    IReadOnlyList<Guid> BranchIds, IReadOnlyList<Guid> RoleIds,
    DateTimeOffset? ScheduledAt, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt,
    DateTimeOffset? RecalledAt, int? RecipientCountAtSend, string Status);

/// <summary>Web Push subscription of the current browser (N5). Validated by the service (fields <c>endpoint</c>, <c>p256dh</c>, <c>auth</c>); nullable so a missing field is a field error, not a model-state key.</summary>
public record PushSubscriptionRequest(string? Endpoint, string? P256dh, string? Auth, string? UserAgent);

public record VapidPublicKeyDto(string PublicKey);
