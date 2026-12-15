namespace Sellora.Domain.Entities;

// Payment gateway (docs/features/payment-gateway.md, Database design). All persist as strings with CK lists.

public enum GatewayConnectionMode { Test, Live }

public enum GatewayConnectionStatus { Draft, Enabled, Disabled }

public enum PaymentLinkStatus { Creating, Active, Paid, Cancelled, Expired, Failed, NeedsReview }

/// <summary>How a gateway payment reached Sellora.</summary>
public enum GatewayCapturedVia { Webhook, Poll, FinalCheck }

/// <summary>None = fully applied/refunded; Open = unapplied excess awaits the user (PG-D5); Resolved = excess handled.</summary>
public enum GatewayReviewStatus { None, Open, Resolved }

public enum GatewayRefundPurpose { SaleRefund, ReturnRefund, PaymentReversal, Excess }

public enum GatewayRefundStatus { Requested, Pending, Processed, Failed, NeedsReview, RecordedManually }

public enum GatewayWebhookOutcome { Received, Applied, Duplicate, Matched, Unmatched, Ignored, TestIgnored, Failed }
