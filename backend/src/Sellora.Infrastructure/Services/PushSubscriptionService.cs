using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Own-user push subscriptions (AC49, BR24). A browser endpoint belongs to exactly one user in one company: registering it removes any row of the same
/// endpoint held by another user or company (shared terminal; the lookup bypasses only the Company filter), and the caller keeps at most
/// <see cref="PushOptions.MaxSubscriptionsPerUser"/> rows per company (the oldest is dropped). Delete touches the caller's own rows only (another user's endpoint is "not found").
/// </summary>
public sealed partial class PushSubscriptionService(SelloraDbContext db, IMembershipContext membership, TimeProvider time, IOptions<PushOptions> options) : IPushSubscriptionService
{
    public const int MaxEndpointLength = 2000;
    public const int MaxKeyLength = 200;
    public const int MaxAuthLength = 100;
    public const int MaxUserAgentLength = 300;

    [GeneratedRegex("^[A-Za-z0-9_\\-+/=]+$")]
    private static partial Regex KeyChars();

    public async Task UpsertAsync(PushSubscriptionInput input, CancellationToken ct = default)
    {
        var endpoint = Validate(input, options.Value, out var p256dh, out var auth);
        var userAgent = string.IsNullOrWhiteSpace(input.UserAgent) ? null : Truncate(input.UserAgent.Trim(), MaxUserAgentLength);
        var userId = await CurrentUserIdAsync(ct);
        var companyId = db.CompanyContext.RequireCompanyId();

        for (var attempt = 0; ; attempt++)
        {
            // Company filter bypassed on purpose: the endpoint may be registered in another company on the same browser. Only deletes happen across companies.
            var existing = await db.PushSubscriptions.IgnoreQueryFilters([CompanyQueryFilter.Name]).Where(p => p.Endpoint == endpoint).ToListAsync(ct);
            var stale = existing.Where(p => p.CompanyId != companyId || p.UserId != userId).ToList();
            if (stale.Count > 0)
            {
                db.PushSubscriptions.RemoveRange(stale);
                await db.SaveChangesAsync(ct);
            }

            var row = existing.FirstOrDefault(p => p.CompanyId == companyId && p.UserId == userId);
            if (row is null)
            {
                var others = await db.PushSubscriptions.Where(p => p.UserId == userId).ToListAsync(ct);
                var surplus = others.Count - (PushOptions.MaxSubscriptionsPerUser - 1);
                if (surplus > 0) db.PushSubscriptions.RemoveRange(others.OrderBy(p => p.LastSuccessAt ?? p.CreatedAt).Take(surplus));
                db.PushSubscriptions.Add(new PushSubscription
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, UserId = userId, Channel = PushChannels.WebPush, Endpoint = endpoint,
                    P256dh = p256dh, Auth = auth, UserAgent = userAgent, CreatedAt = time.GetUtcNow(),
                });
            }
            else
            {
                // Re-registration (key rotation): new keys and a clean failure history.
                row.Channel = PushChannels.WebPush;
                row.P256dh = p256dh;
                row.Auth = auth;
                row.UserAgent = userAgent;
                row.FailureCount = 0;
                row.LastFailureAt = null;
            }

            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // A parallel registration of the same endpoint won the unique index: re-read and update it instead.
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<bool> DeleteAsync(string? endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) throw new DomainValidationException("endpoint", "Endpoint is required.");
        var e = endpoint.Trim();
        var userId = await CurrentUserIdAsync(ct);
        var rows = await db.PushSubscriptions.Where(p => p.Endpoint == e && p.UserId == userId).ToListAsync(ct);
        if (rows.Count == 0) return false;
        db.PushSubscriptions.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<Guid> CurrentUserIdAsync(CancellationToken ct)
    {
        var membershipId = membership.RequireMembershipId();
        return await db.UserCompanyMemberships.Where(m => m.Id == membershipId).Select(m => m.UserId).SingleAsync(ct);
    }

    private static string Validate(PushSubscriptionInput input, PushOptions options, out string p256dh, out string auth)
    {
        var endpoint = input.Endpoint?.Trim();
        if (string.IsNullOrEmpty(endpoint)) throw new DomainValidationException("endpoint", "Endpoint is required.");
        if (endpoint.Length > MaxEndpointLength) throw new DomainValidationException("endpoint", $"Endpoint must be at most {MaxEndpointLength} characters.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host))
        {
            throw new DomainValidationException("endpoint", "Endpoint must be an https:// URL.");
        }
        if (!options.IsEndpointAllowed(uri)) throw new DomainValidationException("endpoint", "This browser's push service is not supported.");

        p256dh = Key("p256dh", input.P256dh, MaxKeyLength);
        auth = Key("auth", input.Auth, MaxAuthLength);
        return endpoint;
    }

    private static string Key(string field, string? value, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) throw new DomainValidationException(field, $"{field} is required.");
        if (v.Length > max) throw new DomainValidationException(field, $"{field} must be at most {max} characters.");
        if (!KeyChars().IsMatch(v)) throw new DomainValidationException(field, $"{field} must be a base64url key.");
        return v;
    }

    private static string Truncate(string v, int max) => v.Length <= max ? v : v[..max];
}
