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

public record MarkReadRequest([property: Required, MaxLength(200)] Guid[] Ids);

public record ReadAllRequest(DateTimeOffset? UpTo);

public record PendingActionItemDto(Guid NotificationId, string? DocumentType, Guid? DocumentId, string? DocumentNo, Guid? BranchId, string? BranchName, DateTimeOffset PublishedAt);

public record PendingActionGroupDto(string ActionType, int Count, IReadOnlyList<PendingActionItemDto> Items);

public record PendingActionsDto(int Total, IReadOnlyList<PendingActionGroupDto> Groups);

/// <summary><see cref="Status"/> is Ok, NotFound or NoAccess; always HTTP 200 so the UI shows the friendly message (BR17).</summary>
public record NotificationTargetDto(string Status, string? DocumentType, Guid? DocumentId, Guid? SwitchToBranchId);
