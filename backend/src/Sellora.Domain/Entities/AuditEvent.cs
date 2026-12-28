using Sellora.Domain.Abstractions;

namespace Sellora.Domain.Entities;

/// <summary>
/// Append-only audit record (Phase 5, arch §16). Written in the same transaction as the change it describes; never updated or
/// deleted (SelloraDbContext.SaveChanges rejects Modified/Deleted entries). Payloads must not contain secrets.
/// </summary>
public class AuditEvent : ICompanyOwned
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }

    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? ActorUserId { get; set; }

    /// <summary>See <see cref="AuditActions"/>.</summary>
    public required string Action { get; set; }
    public required string TargetType { get; set; }
    public Guid TargetId { get; set; }

    /// <summary>The user whose access/membership the event concerns, when applicable.</summary>
    public Guid? SubjectUserId { get; set; }
    public string? Reason { get; set; }

    /// <summary>JSON documents (jsonb) of the state before/after the change.</summary>
    public string? Before { get; set; }
    public string? After { get; set; }

    /// <summary>HttpContext.TraceIdentifier of the originating request, when any.</summary>
    public string? CorrelationId { get; set; }
}

/// <summary>Action codes written to <see cref="AuditEvent.Action"/> (Phase 5; later phases add their own).</summary>
public static class AuditActions
{
    public const string MembershipCreated = "membership.created";
    public const string MembershipScopeChanged = "membership.scope_changed";
    public const string MembershipStatusChanged = "membership.status_changed";
    public const string MembershipAccessMapped = "membership.access_mapped";
    public const string BranchAssignmentCreated = "branch_assignment.created";
    public const string BranchAssignmentEnded = "branch_assignment.ended";
    public const string BranchAssignmentPrimaryChanged = "branch_assignment.primary_changed";
    public const string AccessReassigned = "access.reassigned";

    // Phase 6 governance
    public const string GovernanceMemberAdded = "governance.member_added";
    public const string GovernanceMemberEnded = "governance.member_ended";
    public const string GovernanceMemberTitleChanged = "governance.member_title_changed";
    public const string GovernanceMemberPermissionsChanged = "governance.member_permissions_changed";
    public const string GovernanceOwnerMapped = "governance.owner_mapped";
    public const string GovernanceAdministratorGranted = "governance.administrator_granted";
    public const string GovernanceAdministratorRemoved = "governance.administrator_removed";

    // Phase 7: scoped roles.
    public const string RoleAssignmentMigrated = "role_assignment.migrated";
    public const string RoleAssignmentCreated = "role_assignment.created";
    public const string RoleAssignmentEnded = "role_assignment.ended";

    // Phase 9: stock transfers.
    public const string StockTransferCreated = "stock_transfer.created";
    public const string StockTransferUpdated = "stock_transfer.updated";
    public const string StockTransferSubmitted = "stock_transfer.submitted";
    public const string StockTransferApproved = "stock_transfer.approved";
    public const string StockTransferRequesterApproved = "stock_transfer.requester_approved"; // FI-D48 level 1
    public const string StockTransferRejected = "stock_transfer.rejected";
    public const string StockTransferCancelled = "stock_transfer.cancelled";
    public const string StockTransferDispatched = "stock_transfer.dispatched";
    public const string StockTransferReceived = "stock_transfer.received";
    public const string StockTransferResolved = "stock_transfer.resolved";
    // Phase 03 (FI-D26): the unfulfilled remainder of an approved request is closed (reason required).
    public const string StockTransferClosed = "stock_transfer.closed";

    // Phase 11a: location status changes (reason required).
    public const string BranchStatusChanged = "branch.status_changed";
    public const string WarehouseStatusChanged = "warehouse.status_changed";
    public const string VehicleStatusChanged = "vehicle.status_changed";

    // Phase 01 (FI-D14): user administration (payloads never carry passwords or hashes).
    public const string UserUpdated = "user.updated";
    public const string UserStatusChanged = "user.status_changed";
    public const string UserPasswordReset = "user.password_reset";

    // Phase 07 (FI-D21): cash and bank postings.
    public const string CashFunded = "cash.funded";
    public const string CashTransferred = "cash.transferred";
    public const string CashReversed = "cash.reversed";
    // Phase 04 (FI-D31): shipments, consignments, allocations and reservations.
    public const string ShipmentCreated = "shipment.created";
    public const string ShipmentUpdated = "shipment.updated";
    public const string ShipmentCancelled = "shipment.cancelled";
    public const string ShipmentVehicleAdded = "shipment.vehicle_added";
    public const string ShipmentVehicleRemoved = "shipment.vehicle_removed";
    public const string ShipmentAllocated = "shipment.allocated";
    public const string ShipmentAllocationChanged = "shipment.allocation_changed";
    public const string ShipmentAllocationCancelled = "shipment.allocation_cancelled";
    public const string ShipmentAllocationMoved = "shipment.allocation_moved";
    public const string ShipmentReturnLegCreated = "shipment.return_leg_created";
    public const string ConsignmentCratesChanged = "consignment.crates_changed";
    public const string ConsignmentSentBack = "consignment.sent_back";
    public const string ConsignmentSendBackCancelled = "consignment.send_back_cancelled";
    public const string ConsignmentSendBackReceived = "consignment.send_back_received";
    public const string ShipmentVehicleAssigned = "shipment.vehicle_assigned";
    public const string ShipmentLoaded = "shipment.loaded";
    public const string ConsignmentCancelled = "consignment.cancelled";
    public const string ConsignmentArrived = "consignment.arrived";
    public const string ConsignmentEtaChanged = "consignment.eta_changed";
    public const string ShipmentVehicleUpdated = "shipment.vehicle_updated";
    public const string StockReservationReleased = "stock_reservation.released";
    // Phase 05 (FI-D34/D35).
    public const string ShipmentDispatched = "shipment.dispatched";
    public const string ConsignmentReceiptVerified = "consignment.receipt_verified";
    public const string ConsignmentReceiptPosted = "consignment.receipt_posted";
    // Phase 06 (FI-D39/D40).
    public const string ConsignmentReceiptApproved = "consignment.receipt_approved";
    public const string ConsignmentReceiptRejected = "consignment.receipt_rejected";
    public const string ConsignmentDispositioned = "consignment.dispositioned";
    public const string ReceiptPolicyChanged = "settings.receipt_policy_changed";
    // Products: hard delete of a product without history (the only product change audited so far).
    public const string ProductDeleted = "product.deleted";
    // AI assist (docs/features/ai-assist.md): one event per accepted field (flags only, never text) and company switch changes.
    public const string AiAssistAccepted = "ai.assist_accepted";
    public const string AiSettingsChanged = "ai.settings_changed";
    // Payment gateway (docs/features/payment-gateway.md): payloads are state snapshots, never secret values (only "changed" flags).
    public const string GatewayConnectionSaved = "payment.gateway_connection_saved";
    public const string GatewayConnectionTested = "payment.gateway_connection_tested";
    public const string GatewayConnectionEnabled = "payment.gateway_connection_enabled";
    public const string GatewayConnectionDisabled = "payment.gateway_connection_disabled";
    public const string GatewayAttemptCreated = "payment.gateway_attempt_created";
    public const string GatewayAttemptCancelled = "payment.gateway_attempt_cancelled";
    public const string GatewayAttemptExpired = "payment.gateway_attempt_expired";
    public const string GatewayAttemptConfirmed = "payment.gateway_attempt_confirmed";
    public const string GatewayAttemptNeedsReview = "payment.gateway_attempt_needs_review";
    public const string GatewayFallbackUsed = "payment.gateway_fallback_used";
    public const string GatewayLinkCreated = "payment.gateway_link_created";
    public const string GatewayLinkCancelled = "payment.gateway_link_cancelled";
    public const string GatewayLinkExpired = "payment.gateway_link_expired";
    public const string GatewayLinkPaid = "payment.gateway_link_paid";
    public const string GatewayPaymentMatched = "payment.gateway_payment_matched";
    public const string GatewayExcessCreated = "payment.gateway_excess_created";
    public const string GatewayExcessResolved = "payment.gateway_excess_resolved";
    public const string GatewayWebhookRejected = "payment.gateway_webhook_rejected";
    public const string GatewayWebhookDuplicate = "payment.gateway_webhook_duplicate";
    public const string GatewayWebhookUnmatched = "payment.gateway_webhook_unmatched";
    public const string GatewayRefundRequested = "payment.gateway_refund_requested";
    public const string GatewayRefundSucceeded = "payment.gateway_refund_succeeded";
    public const string GatewayRefundFailed = "payment.gateway_refund_failed";
    public const string GatewayRefundNeedsReview = "payment.gateway_refund_needs_review";
    public const string GatewayRefundRecordedManually = "payment.gateway_refund_recorded_manually";
}

/// <summary>Values of <see cref="AuditEvent.TargetType"/>.</summary>
public static class AuditTargets
{
    public const string Membership = "UserCompanyMembership";
    public const string BranchAssignment = "UserBranchAssignment";
    public const string GovernanceMember = "CompanyGovernanceMember";
    public const string RoleAssignment = "UserRoleAssignment";
    public const string StockTransfer = "StockTransfer";
    public const string Announcement = "Announcement";
    public const string Branch = "Branch";
    public const string Warehouse = "Warehouse";
    public const string Vehicle = "Vehicle";
    public const string User = "User";
    public const string FinancialTransaction = "FinancialTransaction";
    public const string Product = "Product";
    public const string Shipment = "Shipment";
    public const string Consignment = "Consignment";
    public const string StockReservation = "StockReservation";
    public const string BusinessSettings = "BusinessSettings";
    public const string CompanyAiSettings = "CompanyAiSettings";
    public const string StockAdjustment = "StockAdjustment";
    public const string SalesReturn = "SalesReturn";
    public const string PurchaseReturn = "PurchaseReturn";
    public const string SalesPayment = "SalesPayment";
    public const string PurchasePayment = "PurchasePayment";
    public const string PurchaseOrder = "PurchaseOrder";
    public const string Expense = "Expense";
    public const string StockTransferReceipt = "StockTransferReceipt";
    public const string ConsignmentReceipt = "ConsignmentReceipt";
    public const string ConsignmentSendBack = "ConsignmentSendBack";
    public const string PrintSettings = "PrintSettings";
    public const string Offer = "Offer";
    public const string Role = "Role";
    public const string SalesInvoice = "SalesInvoice";
    public const string PurchaseBatch = "PurchaseBatch";
    public const string PaymentGatewayConnection = "PaymentGatewayConnection";
    public const string UpiPaymentAttempt = "UpiPaymentAttempt";
    public const string PaymentLink = "PaymentLink";
    public const string GatewayPayment = "GatewayPayment";
    public const string GatewayRefund = "GatewayRefund";
    public const string GatewayWebhookEvent = "GatewayWebhookEvent";
}

/// <summary>R2: actions written for role definition changes (target <see cref="AuditTargets.Role"/>); read by the role History tab.</summary>
public static class RoleAuditActions
{
    public const string Prefix = "role.";
    public const string Created = "role.created";
    public const string Updated = "role.updated";
    public const string Duplicated = "role.duplicated";
    public const string Deactivated = "role.deactivated";
    public const string Reactivated = "role.reactivated";
}

/// <summary>R3a: MRP audit actions. <c>sales.above_mrp</c> targets <see cref="AuditTargets.SalesInvoice"/>; <c>purchase_batch.mrp_corrected</c> targets <see cref="AuditTargets.PurchaseBatch"/>;
/// <c>settings.mrp_policy_changed</c> targets <see cref="AuditTargets.BusinessSettings"/>.</summary>
public static class MrpAuditActions
{
    public const string SalesAboveMrp = "sales.above_mrp";
    public const string BatchMrpCorrected = "purchase_batch.mrp_corrected";
    public const string MrpPolicyChanged = "settings.mrp_policy_changed";
}

/// <summary>R5a: offer audit actions, all with target <see cref="AuditTargets.Offer"/> (before / after = status and terms).</summary>
public static class OfferAuditActions
{
    public const string Created = "offer.created";
    public const string Updated = "offer.updated";
    public const string Deleted = "offer.deleted";
    public const string Submitted = "offer.submitted";
    public const string Approved = "offer.approved";
    public const string Rejected = "offer.rejected";
    public const string Paused = "offer.paused";
    public const string Resumed = "offer.resumed";
    public const string Ended = "offer.ended";
}

/// <summary>R3c: margin tool audit actions. <c>markup_rule.*</c> target <see cref="MarginAuditTargets.MarkupRule"/>, <c>price_change_batch.applied</c> targets <see cref="MarginAuditTargets.PriceChangeBatch"/>,
/// <c>purchase_cost_adjustment.*</c> target <see cref="MarginAuditTargets.PurchaseCostAdjustment"/>.</summary>
public static class MarginAuditActions
{
    public const string MarkupRuleCreated = "markup_rule.created";
    public const string MarkupRuleUpdated = "markup_rule.updated";
    public const string MarkupRuleDeactivated = "markup_rule.deactivated";
    public const string PriceChangeBatchApplied = "price_change_batch.applied";
    public const string CostAdjustmentPosted = "purchase_cost_adjustment.posted";
    public const string CostAdjustmentReversed = "purchase_cost_adjustment.reversed";
}

public static class MarginAuditTargets
{
    public const string MarkupRule = "MarkupRule";
    public const string PriceChangeBatch = "PriceChangeBatch";
    public const string PurchaseCostAdjustment = "PurchaseCostAdjustment";
}

/// <summary>R3b: price audit actions, all with target <see cref="AuditTargets.Product"/> (payload <c>{productUnitId, level, branchId, price}</c> before/after).</summary>
public static class PriceAuditActions
{
    public const string Changed = "selling_price.changed";
    public const string Cleared = "selling_price.cleared";
    /// <summary>Per-branch product settings (reorder level), target <see cref="AuditTargets.Product"/>.</summary>
    public const string BranchSettingChanged = "product_branch_setting.changed";
}
