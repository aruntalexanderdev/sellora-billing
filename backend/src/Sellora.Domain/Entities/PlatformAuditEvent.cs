namespace Sellora.Domain.Entities;

/// <summary>
/// Append-only audit record of a platform operation (Phase 6 D12). Platform-owned: <see cref="CompanyId"/> is optional (the
/// company the operation concerns, when any) so AuditEvents keeps its NOT NULL company. Never updated or deleted: the SaveChanges
/// guard rejects it and database triggers reject UPDATE, DELETE and TRUNCATE. Payloads must not contain secrets.
/// </summary>
public class PlatformAuditEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ActorUserId { get; set; }

    /// <summary>See <see cref="PlatformAuditActions"/>.</summary>
    public required string Action { get; set; }
    public required string TargetType { get; set; }
    public Guid TargetId { get; set; }

    /// <summary>The company the event concerns, when any (no navigation: platform rows are not filtered by company).</summary>
    public Guid? CompanyId { get; set; }
    public string? Reason { get; set; }

    /// <summary>JSON documents (jsonb) of the state before/after.</summary>
    public string? Before { get; set; }
    public string? After { get; set; }
    public string? CorrelationId { get; set; }
}

/// <summary>Action codes written to <see cref="PlatformAuditEvent.Action"/>.</summary>
public static class PlatformAuditActions
{
    public const string Login = "platform.login";
    public const string LoginFailed = "platform.login_failed";
    public const string CompanyCreated = "platform.company_created";
    public const string CompanyStatusChanged = "platform.company_status_changed";
    public const string AdminGranted = "platform.admin_granted";
    public const string AdminRevoked = "platform.admin_revoked";
    public const string UnitCreated = "platform.unit_created";
    public const string UnitUpdated = "platform.unit_updated";
    public const string UnitStatusChanged = "platform.unit_status_changed";
    public const string CurrencyCreated = "platform.currency_created";
    public const string CurrencyUpdated = "platform.currency_updated";
    public const string CurrencyStatusChanged = "platform.currency_status_changed";
    public const string CountryCreated = "country.create";
    public const string CountryUpdated = "country.update";
    public const string CountryActivated = "country.activate";
    public const string CountryDeactivated = "country.deactivate";
    public const string StateCreated = "state.create";
    public const string StateUpdated = "state.update";
    public const string StateActivated = "state.activate";
    public const string StateDeactivated = "state.deactivate";
    public const string DbReleaseRetryRequested = "platform.db_release_retry_requested";
    public const string DbReleaseRetryFailed = "platform.db_release_retry_failed";
    public const string CompanyFeatureChanged = "platform.company_feature_changed";
    // AI assist connections (payloads never carry the API key; apiKeyChanged flag only).
    public const string AiConnectionCreated = "platform.ai_connection_created";
    public const string AiConnectionUpdated = "platform.ai_connection_updated";
    public const string AiConnectionDefaultChanged = "platform.ai_connection_default_changed";
    public const string AiConnectionTested = "platform.ai_connection_tested";
    // Payment gateway catalogue (payment-gateway PG-D12).
    public const string PaymentGatewayOfferedChanged = "platform.payment_gateway_offered_changed";
}

/// <summary>Values of <see cref="PlatformAuditEvent.TargetType"/>.</summary>
public static class PlatformAuditTargets
{
    public const string User = "User";
    public const string Company = "Company";
    public const string PlatformAdministrator = "PlatformAdministrator";
    public const string Unit = "Unit";
    public const string Currency = "Currency";
    public const string Country = "Country";
    public const string State = "State";
    public const string DbReleaseRun = "DbReleaseRun";
    public const string AiProviderConnection = "AiProviderConnection";
    public const string PaymentGatewayCatalogItem = "PaymentGatewayCatalogItem";
}
