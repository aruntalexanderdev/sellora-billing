using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Notifications;

public sealed record NotificationBranchLabel(Guid Id, string Code, string Name);

/// <summary>A visible notification. <see cref="Payload"/> is the stored JSON text of structured parameters.</summary>
public sealed record NotificationItem(
    Guid Id, string Type, string Category, string Kind, string Priority, DateTimeOffset PublishedAt,
    string? ActorName, string? ActorBranchName, Guid? BranchId, IReadOnlyList<NotificationBranchLabel> Branches,
    string? DocumentType, Guid? DocumentId, string? DocumentNo, string GroupKey,
    string? ActionType, bool IsOpen, string Payload, short PayloadVersion);

public sealed record NotificationPage(IReadOnlyList<NotificationItem> Items, int Total, int Page, int PageSize);

/// <summary><see cref="Unread"/> is capped at 100 (the badge shows "99+").</summary>
public sealed record NotificationCounts(int Unread, int UnreadActions, DateTimeOffset? Latest);

public sealed record PendingActionItem(Guid NotificationId, string? DocumentType, Guid? DocumentId, string? DocumentNo, Guid? BranchId, string? BranchName, DateTimeOffset PublishedAt);

public sealed record PendingActionGroup(string ActionType, int Count, IReadOnlyList<PendingActionItem> Items);

public sealed record PendingActionsResult(int Total, IReadOnlyList<PendingActionGroup> Groups);

public enum NotificationTargetStatus { Ok, NotFound, NoAccess }

public sealed record NotificationTarget(NotificationTargetStatus Status, string? DocumentType, Guid? DocumentId, Guid? SwitchToBranchId);

public static class NotificationTabs
{
    public const string All = "all";
    public const string Action = "action";
    public const string Stock = "stock";
    public const string Purchase = "purchase";
    public const string Masters = "masters";
    public const string Announcements = "announcements";

    private static readonly string[] Known = [All, Action, Stock, Purchase, Masters, Announcements];

    /// <summary>Normalises the tab (null/empty = all); an unknown tab is a 400 on <c>tab</c>.</summary>
    public static string Parse(string? tab)
    {
        var t = string.IsNullOrWhiteSpace(tab) ? All : tab.Trim().ToLowerInvariant();
        if (!Known.Contains(t)) throw new DomainValidationException("tab", "Tab must be all, action, stock, purchase, masters or announcements.");
        return t;
    }
}
