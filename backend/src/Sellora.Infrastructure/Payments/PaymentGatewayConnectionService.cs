using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Payments;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure.Payments;

/// <summary>
/// The company's gateway connection (rules 3-6, PG-D12, PG-D20, PG-D30). Keys are encrypted with <see cref="IGatewaySecretProtector"/>, a blank secret keeps the
/// stored one, nothing secret is returned, logged or audited (flags only). Key, mode or provider changes reset the tested state and are blocked while
/// attempts, links or refunds are open; Disable and webhook-secret rotation are always allowed.
/// </summary>
public sealed class PaymentGatewayConnectionService(
    SelloraDbContext db, PaymentGatewayRegistry registry, IGatewaySecretProtector protector, IOptions<PaymentGatewayOptions> options, TimeProvider? clock = null)
    : IPaymentGatewayConnectionService
{
    public static readonly int[] AllowedQrValidity = [5, 10, 15, 20, 30];
    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task<GatewayConnectionView?> GetAsync(CancellationToken ct = default)
    {
        var c = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(ct);
        return c is null ? null : await ToViewAsync(c, ct);
    }

    public async Task<GatewayConnectionView> SaveAsync(SaveGatewayConnectionInput input, Guid userId, string? correlationId, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(input.Provider) || input.Provider == PaymentProvider.Manual || !registry.IsImplemented(input.Provider))
        {
            throw new DomainValidationException("Provider", "Select an available payment gateway.");
        }
        if (!await db.PaymentGatewayCatalogItems.AsNoTracking().AnyAsync(i => i.Provider == input.Provider && i.IsOffered, ct))
        {
            throw new DomainValidationException("Provider", $"{input.Provider} is not offered for your company.");
        }
        if (!Enum.IsDefined(input.Mode)) throw new DomainValidationException("Mode", "Select Test or Live.");
        if (!AllowedQrValidity.Contains(input.QrValidityMinutes))
        {
            throw new DomainValidationException("QrValidityMinutes", "QR validity must be 5, 10, 15, 20 or 30 minutes.");
        }

        await using var tx = await StockLocks.BeginAsync(db, ct);
        var c = await db.PaymentGatewayConnections.SingleOrDefaultAsync(ct);
        var isNew = c is null;
        c ??= new PaymentGatewayConnection { Id = Guid.NewGuid(), CompanyId = db.CompanyContext.RequireCompanyId(), CreatedByUserId = userId, CreatedAt = Now };
        if (!isNew && input.Version is { } version) db.Entry(c).Property(x => x.Version).OriginalValue = version;

        var keyId = Clean(input.KeyId);
        var secret = Clean(input.KeySecret);
        var webhook = Clean(input.WebhookSecret);

        // Effective key id (new or stored) must match the mode prefix.
        string? effectiveKeyId = keyId;
        if (effectiveKeyId is null && c.KeyIdProtected is not null && protector.TryUnprotect(c.KeyIdProtected, out var storedKeyId)) effectiveKeyId = storedKeyId;
        if (effectiveKeyId is null) throw new DomainValidationException("KeyId", "Enter the Key ID.");
        var prefix = registry.Get(input.Provider).KeyIdPrefix(input.Mode);
        if (prefix is not null && !effectiveKeyId.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new DomainValidationException("KeyId", $"A {input.Mode} connection needs a Key ID starting with {prefix}.");
        }
        if (secret is null && c.KeySecretProtected is null) throw new DomainValidationException("KeySecret", "Enter the Key secret.");
        if (secret is { Length: < 8 }) throw new DomainValidationException("KeySecret", "The Key secret looks too short.");
        if (webhook is { Length: < 8 }) throw new DomainValidationException("WebhookSecret", "The webhook secret must be at least 8 characters.");

        if (input.SettlementAccountId is { } accountId)
        {
            var account = await db.FinancialAccounts.IgnoreQueryFilters([BranchQueryFilter.Name]).AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct);
            // PG-D15: one company-level settlement account in v1, so a branch account is refused.
            if (account is null || account.Kind != FinancialAccountKind.Bank || !account.IsActive || account.BranchId is not null)
            {
                throw new DomainValidationException("SettlementAccountId", "Select an active company-level bank account (not a branch account).");
            }
        }

        var keyChanged = !isNew && ((keyId is not null && keyId != Decrypt(c.KeyIdProtected)) || (secret is not null && secret != Decrypt(c.KeySecretProtected)));
        var modeChanged = !isNew && c.Mode != input.Mode;
        var providerChanged = !isNew && c.Provider != input.Provider;
        var identityChanged = isNew || keyChanged || modeChanged || providerChanged;
        if (!isNew && (keyChanged || modeChanged || providerChanged))
        {
            var open = await GatewaySupport.CountOpenItemsAsync(db, c.Id, false, ct);
            if (open.Total > 0)
            {
                throw new GatewayProblemException(409, GatewayCodes.OpenItems,
                    "Keys, mode or gateway cannot change while payments are open. Wait for them to finish or cancel them.",
                    new Dictionary<string, object?> { ["attempts"] = open.Attempts, ["links"] = open.Links, ["refunds"] = open.Refunds });
            }
        }

        var before = isNew ? null : Snapshot(c);
        var webhookChanged = webhook is not null && (isNew || webhook != Decrypt(c.WebhookSecretProtected));

        c.Provider = input.Provider;
        c.Mode = input.Mode;
        if (keyId is not null) { c.KeyIdProtected = protector.Protect(keyId); c.KeyIdHint = GatewaySecretProtector.Hint(keyId); }
        if (secret is not null) { c.KeySecretProtected = protector.Protect(secret); c.KeySecretHint = GatewaySecretProtector.Hint(secret); }
        if (webhook is not null) { c.WebhookSecretProtected = protector.Protect(webhook); c.WebhookSecretHint = GatewaySecretProtector.Hint(webhook); }
        c.SettlementAccountId = input.SettlementAccountId;
        c.QrValidityMinutes = input.QrValidityMinutes;
        c.UseForPosUpi = input.UseForPosUpi;
        c.UseForPaymentLinks = input.UseForPaymentLinks;
        c.UseForCards = input.UseForCards;
        c.UpdatedAt = Now;
        c.UpdatedByUserId = userId;

        if (identityChanged)
        {
            // Changing keys, mode or provider resets the tested state (rule 5); an Enabled connection cannot stay enabled without it.
            c.LastTestedAt = null; c.LastTestResult = null; c.LastTestLatencyMs = null; c.LastTestError = null;
            c.TestQrProviderId = null; c.TestQrStatus = null; c.TestQrCreatedAt = null;
        }
        if (c.Status == GatewayConnectionStatus.Enabled && (identityChanged || c.SettlementAccountId is null))
        {
            c.Status = GatewayConnectionStatus.Disabled;
            c.DisabledAt = Now;
            c.DisabledByUserId = userId;
        }

        if (isNew) db.PaymentGatewayConnections.Add(c);
        GatewaySupport.Audit(db, AuditActions.GatewayConnectionSaved, AuditTargets.PaymentGatewayConnection, c.Id, userId, null, before,
            new
            {
                Snapshot = Snapshot(c),
                KeyIdChanged = keyId is not null, KeySecretChanged = secret is not null, WebhookSecretChanged = webhookChanged,
            }, correlationId);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ToViewAsync(c, ct);
    }

    public async Task<GatewayTestOutcome> TestAsync(Guid userId, string? correlationId, CancellationToken ct = default)
    {
        var c = await db.PaymentGatewayConnections.AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("KeyId", "Save the gateway keys first.");
        var credentials = GatewaySupport.Credentials(protector, c)
            ?? throw new DomainValidationException("KeyId", "No readable keys are stored. Enter the Key ID and Key secret again.");

        GatewayTestResult result;
        try
        {
            result = await registry.Get(c.Provider).TestAsync(credentials, ct);
        }
        catch (GatewayException ex)
        {
            result = new GatewayTestResult(false, 0, ex.Message);
        }

        // Record only if the keys, mode and provider are still the ones that were tested.
        var current = await db.PaymentGatewayConnections.SingleAsync(ct);
        if (current.KeyIdProtected == c.KeyIdProtected && current.KeySecretProtected == c.KeySecretProtected && current.Mode == c.Mode && current.Provider == c.Provider)
        {
            current.LastTestedAt = Now;
            current.LastTestResult = result.Ok ? "Success" : "Failed";
            current.LastTestLatencyMs = result.LatencyMs;
            current.LastTestError = result.Ok ? null : GatewaySupport.Sanitize(result.Error, 500);
            GatewaySupport.Audit(db, AuditActions.GatewayConnectionTested, AuditTargets.PaymentGatewayConnection, current.Id, userId, null, null,
                new { Result = current.LastTestResult, current.LastTestLatencyMs, Error = current.LastTestError }, correlationId);
            await db.SaveChangesAsync(ct);
        }
        return new GatewayTestOutcome(result.Ok, result.LatencyMs, result.Ok ? null : GatewaySupport.Sanitize(result.Error, 500));
    }

    public async Task<GatewayConnectionView> EnableAsync(Guid userId, string? correlationId, CancellationToken ct = default)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var c = await db.PaymentGatewayConnections.SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("Status", "Save the gateway settings first.");
        if (!await db.PaymentGatewayCatalogItems.AsNoTracking().AnyAsync(i => i.Provider == c.Provider && i.IsOffered, ct) || !registry.IsImplemented(c.Provider))
        {
            throw GatewayProblemException.Unavailable($"{c.Provider} is not offered for your company.");
        }
        if (!options.Value.IsWebhookBaseConfigured)
        {
            throw new DomainValidationException("Status", "The public webhook address is not configured on the server. Ask your administrator.");
        }
        if (c.Mode != GatewayConnectionMode.Live) throw new DomainValidationException("Status", "A connection in Test mode cannot be enabled. Switch to Live keys, save and test them first.");
        if (c.KeyIdProtected is null || c.KeySecretProtected is null || c.WebhookSecretProtected is null)
        {
            throw new DomainValidationException("Status", "Enter the Key ID, Key secret and webhook secret first.");
        }
        if (c.LastTestResult != "Success") throw new DomainValidationException("Status", "Run Test connection successfully for the current keys before enabling.");
        if (c.SettlementAccountId is null) throw new DomainValidationException("Status", "Select the settlement bank account first.");
        if (!await db.FinancialAccounts.IgnoreQueryFilters([BranchQueryFilter.Name]).AnyAsync(a => a.Id == c.SettlementAccountId && a.IsActive && a.Kind == FinancialAccountKind.Bank && a.BranchId == null, ct))
        {
            throw new DomainValidationException("Status", "The settlement account is no longer an active bank account.");
        }

        var before = c.Status;
        c.Status = GatewayConnectionStatus.Enabled;
        c.EnabledAt = Now;
        c.EnabledByUserId = userId;
        GatewaySupport.Audit(db, AuditActions.GatewayConnectionEnabled, AuditTargets.PaymentGatewayConnection, c.Id, userId, null, new { Status = before }, new { c.Status }, correlationId);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await ToViewAsync(c, ct);
    }

    public async Task<GatewayConnectionView> DisableAsync(Guid userId, string? correlationId, CancellationToken ct = default)
    {
        await using var tx = await StockLocks.BeginAsync(db, ct);
        var c = await db.PaymentGatewayConnections.SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("Status", "No gateway is set up.");
        if (c.Status != GatewayConnectionStatus.Disabled)
        {
            var before = c.Status;
            c.Status = GatewayConnectionStatus.Disabled;
            c.DisabledAt = Now;
            c.DisabledByUserId = userId;
            GatewaySupport.Audit(db, AuditActions.GatewayConnectionDisabled, AuditTargets.PaymentGatewayConnection, c.Id, userId, null, new { Status = before }, new { c.Status }, correlationId);
            await db.SaveChangesAsync(ct);
        }
        if (tx is not null) await tx.CommitAsync(ct);
        return await ToViewAsync(c, ct);
    }

    public async Task<GatewayTestQrView> CreateTestQrAsync(Guid userId, CancellationToken ct = default)
    {
        var c = await db.PaymentGatewayConnections.SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("Status", "Save the gateway keys first.");
        if (c.Mode != GatewayConnectionMode.Test) throw new DomainValidationException("Status", "The test QR is only available for a connection in Test mode.");
        var credentials = GatewaySupport.Credentials(protector, c)
            ?? throw new DomainValidationException("KeyId", "No readable keys are stored. Enter the Key ID and Key secret again.");
        var gateway = registry.Get(c.Provider);
        var limits = gateway.GetLimits();
        try
        {
            var qr = await gateway.CreateUpiQrAsync(credentials, new GatewayQrRequest($"test-{c.Id:N}", limits.MinAmount, "Sellora test QR", Now.AddMinutes(10)), ct);
            c.TestQrProviderId = qr.ProviderQrId;
            c.TestQrStatus = "Active";
            c.TestQrCreatedAt = Now;
            await db.SaveChangesAsync(ct);
            return new GatewayTestQrView(qr.Payload, qr.ImageUrl, "Active", "TEST");
        }
        catch (GatewayException ex)
        {
            throw new GatewayProblemException(502, GatewayCodes.GatewayError, ex.Message);
        }
    }

    public async Task<GatewayTestQrView> GetTestQrAsync(CancellationToken ct = default)
    {
        var c = await db.PaymentGatewayConnections.SingleOrDefaultAsync(ct)
            ?? throw new DomainValidationException("Status", "Save the gateway keys first.");
        if (c.Mode != GatewayConnectionMode.Test) throw new DomainValidationException("Status", "The test QR is only available for a connection in Test mode.");
        if (c.TestQrProviderId is null) return new GatewayTestQrView(null, null, "None", "TEST");
        var credentials = GatewaySupport.Credentials(protector, c)
            ?? throw new DomainValidationException("KeyId", "No readable keys are stored. Enter the Key ID and Key secret again.");
        try
        {
            var state = await registry.Get(c.Provider).GetQrAsync(credentials, c.TestQrProviderId, ct);
            c.TestQrStatus = state.Payments.Any(p => p.Status == GatewayPaymentStatus.Captured) ? "Paid" : state.IsClosed ? "Closed" : "Active";
            await db.SaveChangesAsync(ct);
            return new GatewayTestQrView(null, null, c.TestQrStatus, "TEST");
        }
        catch (GatewayException ex)
        {
            throw new GatewayProblemException(502, GatewayCodes.GatewayError, ex.Message);
        }
    }

    // ---------------------------------------------------------------- helpers

    private async Task<GatewayConnectionView> ToViewAsync(PaymentGatewayConnection c, CancellationToken ct)
    {
        var open = await GatewaySupport.CountOpenItemsAsync(db, c.Id, false, ct);
        var offered = (await db.PaymentGatewayCatalogItems.AsNoTracking().Where(i => i.IsOffered).Select(i => i.Provider).ToListAsync(ct))
            .Where(registry.IsImplemented).ToList();
        var o = options.Value;
        return new GatewayConnectionView(
            c.Id, c.Provider, c.Mode, c.Status, c.KeyIdHint, c.KeySecretHint, c.WebhookSecretHint,
            c.KeyIdProtected is not null && c.KeySecretProtected is not null,
            o.IsWebhookBaseConfigured ? o.WebhookUrl(c.Provider.ToString(), c.Id) : null, o.IsWebhookBaseConfigured,
            c.SettlementAccountId, c.QrValidityMinutes, c.UseForPosUpi, c.UseForPaymentLinks, c.UseForCards,
            c.LastTestedAt, c.LastTestResult, c.LastTestLatencyMs, c.LastTestError, c.LastWebhookAt, c.LastWebhookFailedAt, c.LastWebhookError,
            open.Total, offered, c.Version);
    }

    private static object Snapshot(PaymentGatewayConnection c) => new
    {
        c.Provider, c.Mode, c.Status, c.SettlementAccountId, c.QrValidityMinutes, c.UseForPosUpi, c.UseForPaymentLinks, c.UseForCards,
    };

    private string? Decrypt(string? payload) => payload is not null && protector.TryUnprotect(payload, out var plain) ? plain : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
