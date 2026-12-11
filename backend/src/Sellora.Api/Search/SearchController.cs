using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Features;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Search;

/// <summary>
/// Global search (GS-D5, GS-D19..D24). No permission policy (a policy would narrow the branch scope to one code): the permission set is loaded once and
/// each type needs its own view permission (BR2, hard wall: a disallowed provider is never invoked). Branch view = the active branch; <c>?scope=company</c>
/// widens the branch context only for types held company-level (BR4, FI-D11 constants of <see cref="CompanyScopeReadAttribute"/>). Providers run one after
/// another on the request's DbContext, each within <see cref="SearchOptions.ProviderTimeoutMs"/> and a shared <see cref="SearchOptions.TotalBudgetMs"/>;
/// a timeout or failure flags that group <c>Failed</c> and the response <c>Partial</c>. Logging never contains the term (OQ8).
/// </summary>
[ApiController]
[Route("api/v1/search")]
[Authorize]
[RequireCompanyFeature(CompanyFeatureCatalog.GlobalSearch)]
[EnableRateLimiting(SearchRateLimit.PolicyName)]
public class SearchController(
    IEnumerable<ISearchProvider> providers, IEffectivePermissionService effectivePermissions, BranchContext branchContext,
    IOptions<SearchOptions> options, ILogger<SearchController> logger, TimeProvider clock) : ControllerBase
{
    public const string TypesDeniedCode = "search_types_denied";

    [HttpGet]
    public async Task<ActionResult<SearchResponse>> Search(
        [FromQuery] string? q, [FromQuery] string? types, [FromQuery] string? scope, CancellationToken ct)
    {
        var started = clock.GetTimestamp();

        if (!SearchQuery.TryCreate(q, out var query, out var queryError))
        {
            ModelState.AddModelError("q", queryError!);
            return ValidationProblem(ModelState);
        }

        var companyView = false;
        if (Request.Query.TryGetValue(CompanyScopeReadAttribute.ScopeParameter, out var scopeValues) && scopeValues.Count > 0 && !string.IsNullOrEmpty(scopeValues[0]))
        {
            if (scopeValues.Count != 1 || !string.Equals(scopeValues[0], CompanyScopeReadAttribute.CompanyScope, StringComparison.Ordinal))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The scope parameter must be 'company' or omitted.",
                    extensions: new Dictionary<string, object?> { ["code"] = CompanyScopeReadAttribute.InvalidCode });
            }
            companyView = true;
        }

        var byType = providers.GroupBy(p => p.Type).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var explicitTypes = false;
        var requested = new List<string>();
        if (!string.IsNullOrWhiteSpace(types))
        {
            explicitTypes = true;
            foreach (var raw in types.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var type = raw.ToLowerInvariant();
                if (!SearchTypes.All.Contains(type, StringComparer.Ordinal))
                {
                    ModelState.AddModelError("types", $"Unknown search type '{(raw.Length > 40 ? raw[..40] : raw)}'.");
                    return ValidationProblem(ModelState);
                }
                if (!requested.Contains(type)) requested.Add(type);
            }
            if (requested.Count == 0) explicitTypes = false;
        }
        if (!explicitTypes) requested = [.. SearchTypes.All];

        // BR2: one permission set; a type the caller cannot view is dropped before any query exists.
        var set = await effectivePermissions.GetCurrentAsync(ct);
        var active = branchContext.ActiveBranchId;
        var typeOrder = SearchTypes.All.Select((t, i) => (t, i)).ToDictionary(x => x.t, x => x.i, StringComparer.Ordinal);
        var allowed = requested
            .Where(byType.ContainsKey)
            .Select(t => byType[t])
            .Where(p => IsAllowed(set, p, companyView, active))
            .OrderBy(p => typeOrder[p.Type])
            .ToList();

        if (companyView)
        {
            if (allowed.Count == 0)
            {
                return Problem(statusCode: StatusCodes.Status403Forbidden, title: "The company view requires the permission at company level.",
                    extensions: new Dictionary<string, object?> { ["code"] = CompanyScopeReadAttribute.DeniedCode });
            }
            branchContext.WidenToCompanyScope();
        }
        else if (allowed.Count == 0 && explicitTypes)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "You cannot search the requested types.",
                extensions: new Dictionary<string, object?> { ["code"] = TypesDeniedCode });
        }

        var searchScope = new SearchScope(companyView, active, set.PermittedBranches("Customers.View") is not { Count: 0 });
        var settings = options.Value;
        var budget = TimeSpan.FromMilliseconds(settings.TotalBudgetMs);
        var perProvider = TimeSpan.FromMilliseconds(settings.ProviderTimeoutMs);
        var groups = new List<SearchGroupDto>();
        Guid? barcodeProductId = null;
        var partial = false;

        foreach (var provider in allowed)
        {
            var remaining = budget - clock.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                groups.Add(new SearchGroupDto(provider.Type, [], false, true));
                partial = true;
                continue;
            }

            // Budget and timeout run on the same clock, so the remaining-budget check and the cut-off always agree.
            using var timeout = new CancellationTokenSource(remaining < perProvider ? remaining : perProvider, clock);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                var group = await provider.SearchAsync(query!, searchScope, cts.Token);
                if (group.BarcodeProductId is { } barcode) barcodeProductId = barcode;
                if (group.Items.Count > 0) groups.Add(new SearchGroupDto(provider.Type, group.Items.ToArray(), group.HasMore, false));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Timeout (our linked token) or a provider failure: the other groups still answer. Only the exception type is logged (no term, no parameters).
                logger.LogWarning("Global search provider {Type} failed ({Reason}).", provider.Type, ex is OperationCanceledException ? "timeout" : ex.GetType().Name);
                groups.Add(new SearchGroupDto(provider.Type, [], false, true));
                partial = true;
            }
        }

        logger.LogInformation(
            "Global search: queryLength={QueryLength} companyView={CompanyView} types={Types} counts={Counts} partial={Partial} elapsedMs={ElapsedMs}",
            query!.Length, companyView, string.Join(',', allowed.Select(p => p.Type)),
            string.Join(',', groups.Select(g => $"{g.Type}:{g.Items.Length}")), partial, (long)clock.GetElapsedTime(started).TotalMilliseconds);

        return Ok(new SearchResponse(groups.ToArray(), partial, barcodeProductId));
    }

    /// <summary>BR2/BR4: company view needs the code company-level; branch view needs it at the active branch (branch-scoped types) or anywhere (company-wide types).</summary>
    private static bool IsAllowed(EffectivePermissionSet set, ISearchProvider provider, bool companyView, Guid? activeBranchId)
    {
        foreach (var code in provider.RequiredPermissions)
        {
            if (companyView)
            {
                if (set.HasCompanyLevel(code)) return true;
            }
            else if (provider.PermissionScope == SearchPermissionScope.BranchScoped)
            {
                if (activeBranchId is { } branch ? set.HasAtBranch(code, branch) : set.HasCompanyLevel(code)) return true;
            }
            else if (set.PermittedBranches(code) is not { Count: 0 })
            {
                return true;
            }
        }
        return false;
    }
}
