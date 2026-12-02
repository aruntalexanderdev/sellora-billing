namespace Sellora.Domain.Entities;

/// <summary>
/// Notifications N4 (NT-D32): last-run record of a background maintenance job. Global operational state: not company-owned,
/// no company filter. One row per job, keyed by name (e.g. "notifications-cleanup").
/// </summary>
public class MaintenanceJobRun
{
    public const string NotificationsCleanup = "notifications-cleanup";

    public required string JobName { get; set; }
    public DateTimeOffset? LastStartedAt { get; set; }
    public DateTimeOffset? LastCompletedAt { get; set; }
    public int LastDeletedCount { get; set; }
    public string? LastError { get; set; }
}
