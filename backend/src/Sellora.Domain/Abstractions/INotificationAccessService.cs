namespace Sellora.Domain.Abstractions;

/// <summary>
/// What a membership may see in the notification bell (NT-D4, BR1): audience keys with the instant each became effective. Mirrors
/// <c>EffectivePermissionService.LoadAsync</c> but keeps the dates (role assignment, grant, allocation). Cached by (membershipId, accessVersion).
/// </summary>
public interface INotificationAccessService
{
    /// <summary>Access of the current request's membership; <see cref="NotificationAccess.None"/> when the scope has no membership.</summary>
    Task<NotificationAccess> GetCurrentAsync(CancellationToken ct = default);

    Task<NotificationAccess> GetAsync(Guid membershipId, long accessVersion, CancellationToken ct = default);
}

/// <summary>
/// <see cref="WideCodes"/>: permission codes held company-wide (CompanyWide membership with a company role, or Administrator), matched on the audience
/// <c>PermissionCode</c> whatever the key. <see cref="Keys"/>: <c>p:{Code}:b:{BranchId}</c> and <c>p:{Code}:any</c> keys of branch holders. Values are the
/// "since" instants (earliest wins for duplicates): an item only counts when its audience row was published at or after that instant.
/// </summary>
public sealed class NotificationAccess
{
    public static readonly NotificationAccess None = new(Guid.Empty, Guid.Empty, Guid.Empty, new Dictionary<string, DateTimeOffset>(), new Dictionary<string, DateTimeOffset>());

    public NotificationAccess(Guid membershipId, Guid userId, Guid companyId,
        IReadOnlyDictionary<string, DateTimeOffset> wideCodes, IReadOnlyDictionary<string, DateTimeOffset> keys)
    {
        MembershipId = membershipId;
        UserId = userId;
        CompanyId = companyId;
        WideCodes = wideCodes;
        Keys = keys;
    }

    public Guid MembershipId { get; }
    public Guid UserId { get; }
    public Guid CompanyId { get; }
    public IReadOnlyDictionary<string, DateTimeOffset> WideCodes { get; }
    public IReadOnlyDictionary<string, DateTimeOffset> Keys { get; }

    public bool IsEmpty => WideCodes.Count == 0 && Keys.Count == 0;

    /// <summary>The wide codes grouped by "since" (typically 1-5 buckets), for the bucketed visibility predicate.</summary>
    public IReadOnlyList<(string[] Items, DateTimeOffset Since)> WideBuckets => Bucket(WideCodes);

    public IReadOnlyList<(string[] Items, DateTimeOffset Since)> KeyBuckets => Bucket(Keys);

    private static List<(string[] Items, DateTimeOffset Since)> Bucket(IReadOnlyDictionary<string, DateTimeOffset> source) =>
        source.GroupBy(kv => kv.Value).OrderBy(g => g.Key).Select(g => (g.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray(), g.Key)).ToList();

    /// <summary>
    /// True when this access shows an event that requires any of <paramref name="codes"/> at <paramref name="branchId"/> (null = the company-level endpoint),
    /// published at <paramref name="publishedAt"/>. The in-memory twin of the SQL predicate, used by the parity test against <c>EffectivePermissionSet.HasAtBranch</c>.
    /// </summary>
    public bool Sees(IEnumerable<string> codes, Guid? branchId, DateTimeOffset publishedAt, bool anyHolder = false)
    {
        foreach (var code in codes)
        {
            if (WideCodes.TryGetValue(code, out var wide) && publishedAt >= wide) return true;
            if (branchId is { } b && Keys.TryGetValue(NotificationAudienceKeys.Branch(code, b), out var since) && publishedAt >= since) return true;
            if (anyHolder && Keys.TryGetValue(NotificationAudienceKeys.Any(code), out var any) && publishedAt >= any) return true;
        }
        return false;
    }
}

/// <summary>Audience key formats (<c>NotificationAudiences.AudienceKey</c>).</summary>
public static class NotificationAudienceKeys
{
    public static string Branch(string code, Guid branchId) => $"p:{code}:b:{branchId}";
    public static string Company(string code) => $"p:{code}:company";
    public static string Any(string code) => $"p:{code}:any";

    // Announcement audiences (N3, NT-D48): no permission code; matched purely on the key and the holder's "since".
    public static string AnnouncementBranch(Guid branchId) => $"a:branch:{branchId}";
    public static string AnnouncementRole(Guid roleId) => $"a:role:{roleId}";
    public static string AnnouncementRoleAtBranch(Guid roleId, Guid branchId) => $"a:role:{roleId}:b:{branchId}";
}
