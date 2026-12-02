using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Services;

/// <summary>
/// Own-user push subscriptions (AC49, BR24). One row per (company, endpoint): the company query filter scopes every read, and an endpoint that another
/// user of the company registers (shared POS terminal) moves to the caller. Delete touches the caller's own rows only (another user's endpoint is simply "not found").
/// </summary>
public sealed partial class PushSubscriptionService(SelloraDbContext db, IMembershipContext membership, TimeProvider time) : IPushSubscriptionService
{
    public const int MaxEndpointLength = 2000;
    public const int MaxKeyLength = 200;
    public const int MaxAuthLength = 100;
    public const int MaxUserAgentLength = 300;

    [GeneratedRegex("^[A-Za-z0-9_\\-+/=]+$")]
    private static partial Regex KeyChars();

    public async Task UpsertAsync(PushSubscriptionInput input, CancellationToken ct = default)
    {
        var endpoint = Validate(input, out var p256dh, out var auth);
        var userAgent = string.IsNullOrWhiteSpace(input.UserAgent) ? null : Truncate(input.UserAgent.Trim(), MaxUserAgentLength);
        var userId = await CurrentUserIdAsync(ct);
        var companyId = db.CompanyContext.RequireCompanyId();

        for (var attempt = 0; ; attempt++)
        {
            var row = await db.PushSubscriptions.FirstOrDefaultAsync(p => p.Endpoint == endpoint, ct);
            if (row is null)
            {
                db.PushSubscriptions.Add(new PushSubscription
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, UserId = userId, Channel = PushChannels.WebPush, Endpoint = endpoint,
                    P256dh = p256dh, Auth = auth, UserAgent = userAgent, CreatedAt = time.GetUtcNow(),
                });
            }
            else
            {
                // Re-registration (key rotation, shared terminal): new owner and keys, and a clean failure history.
                row.UserId = userId;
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

    private static string Validate(PushSubscriptionInput input, out string p256dh, out string auth)
    {
        var endpoint = input.Endpoint?.Trim();
        if (string.IsNullOrEmpty(endpoint)) throw new DomainValidationException("endpoint", "Endpoint is required.");
        if (endpoint.Length > MaxEndpointLength) throw new DomainValidationException("endpoint", $"Endpoint must be at most {MaxEndpointLength} characters.");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host))
        {
            throw new DomainValidationException("endpoint", "Endpoint must be an https:// URL.");
        }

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
