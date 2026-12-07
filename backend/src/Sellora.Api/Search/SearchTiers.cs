using Sellora.Api.Contracts;

namespace Sellora.Api.Search;

/// <summary>
/// GS-D22 tiered matching: (1) exact ILIKE, (2) prefix, (3) contains only when the term has at least <see cref="ContainsMinLength"/> characters.
/// Each tier is a separate query limited to what is still missing of <see cref="Fetch"/> (6) rows and excludes rows already collected; the
/// run stops once 6 are collected. 5 are shown, <c>HasMore</c> = the 6th exists.
/// </summary>
internal static class SearchTiers
{
    public const int Show = 5;
    public const int Fetch = 6;
    public const int ContainsMinLength = 3;

    /// <param name="minLength">1 for document numbers / SKU (exact lookup only at one character), 2 for names.</param>
    /// <param name="fetch">(pattern, ids already collected, rows to take) → rows ordered deterministically.</param>
    public static async Task<SearchGroup> CollectAsync(
        SearchQuery query, int minLength,
        Func<string, IReadOnlyCollection<Guid>, int, CancellationToken, Task<List<SearchItemDto>>> fetch, CancellationToken ct)
    {
        if (query.Length < minLength) return SearchGroup.Empty;

        var patterns = new List<string> { query.ExactPattern };
        if (query.Length >= 2) patterns.Add(query.PrefixPattern);
        if (query.Length >= ContainsMinLength) patterns.Add(query.ContainsPattern);

        var items = new List<SearchItemDto>();
        foreach (var pattern in patterns)
        {
            ct.ThrowIfCancellationRequested();
            var rows = await fetch(pattern, items.Select(i => i.Id).ToList(), Fetch - items.Count, ct);
            items.AddRange(rows);
            if (items.Count >= Fetch) break;
        }
        return new SearchGroup(items.Take(Show).ToList(), items.Count > Show);
    }
}
