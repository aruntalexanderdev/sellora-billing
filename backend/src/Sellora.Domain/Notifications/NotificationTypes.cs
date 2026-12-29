namespace Sellora.Domain.Notifications;

/// <summary>Event type strings of the notification catalogue (stored in <c>Notifications.Type</c>; strings so new types need no CHECK change).</summary>
public static class NotificationTypes
{
    // Stock transfers
    public const string TransferRequesterApprovalNeeded = "transfer.requester-approval-needed";
    public const string TransferRequested = "transfer.requested";
    public const string TransferRequesterApproved = "transfer.requester-approved";
    public const string TransferApproved = "transfer.approved";
    public const string TransferRejected = "transfer.rejected";
    public const string TransferCancelled = "transfer.cancelled";
    public const string TransferDispatchNeeded = "transfer.dispatch-needed";
    public const string TransferClosed = "transfer.closed";
    public const string TransferPartiallyReceived = "transfer.partially-received";
    public const string TransferReceived = "transfer.received";
    public const string TransferShortage = "transfer.shortage";
    public const string TransferShortageWrittenOff = "transfer.shortage-written-off";

    // Shipments and consignments
    public const string ShipmentPlanned = "shipment.planned";
    public const string ShipmentVehicleAssigned = "shipment.vehicle-assigned";
    public const string ConsignmentLoaded = "consignment.loaded";
    public const string ShipmentDispatched = "shipment.dispatched";
    public const string ConsignmentArrived = "consignment.arrived";
    public const string ReceiptRecorded = "receipt.recorded";
    public const string ReceiptApproved = "receipt.approved";
    public const string ReceiptRejected = "receipt.rejected";
    public const string SendBackCreated = "sendback.created";
    public const string SendBackReceiveNeeded = "sendback.receive-needed";
    public const string SendBackReceived = "sendback.received";
    public const string SendBackCancelled = "sendback.cancelled";

    // Purchases
    public const string PurchaseCreated = "purchase.created";
    public const string PurchaseEdited = "purchase.edited";
    public const string PurchaseCancelled = "purchase.cancelled";
    public const string PurchasePaymentPartial = "purchase.payment-partial";
    public const string PurchasePaymentPaid = "purchase.payment-paid";
    public const string PurchasePaymentReversed = "purchase.payment-reversed";
    public const string PurchaseRefund = "purchase.refund";
    public const string PurchaseReturn = "purchase.return";

    // Masters and stock details
    public const string TaxComponentCreated = "tax.component.created";
    public const string TaxComponentUpdated = "tax.component.updated";
    public const string TaxComponentStatusChanged = "tax.component.status-changed";
    public const string TaxProfileCreated = "tax.profile.created";
    public const string TaxProfileUpdated = "tax.profile.updated";
    public const string TaxProfileStatusChanged = "tax.profile.status-changed";
    public const string TaxProfileVersionAdded = "tax.profile.version-added";
    public const string TaxAssignmentChanged = "tax.assignment.changed";
    public const string TaxAssignmentOverridesCleared = "tax.assignment.overrides-cleared";
    public const string PriceChanged = "price.changed";
    public const string PriceBulkChanged = "price.bulk-changed";
    public const string ProductCreated = "product.created";
    public const string ProductUpdated = "product.updated";
    public const string ProductStatusChanged = "product.status-changed";
    public const string CategoryCreated = "category.created";
    public const string CategoryUpdated = "category.updated";
    public const string CategoryStatusChanged = "category.status-changed";

    // Offers (R5a)
    public const string OfferApprovalNeeded = "offer.approval-needed";
    public const string OfferApproved = "offer.approved";
    public const string OfferRejected = "offer.rejected";

    // Announcements (N3)
    public const string Announcement = "announcement";

    // Administration (forgot-password step 1)
    public const string PasswordResetRequested = "user.password-reset-requested";
    // Payment gateway: attempts/links/refunds that need a person (Payments.GatewayManage holders).
    public const string PaymentGatewayReview = "payment.gateway-review";
    public const string PaymentGatewayExcess = "payment.gateway-excess";
}

/// <summary>Action-needed item types (<c>Notifications.ActionType</c>); an open action is unique per (ActionType, SubjectId) and closes for everyone (NT-D10).</summary>
public static class NotificationActionTypes
{
    public const string TransferApproveRequest = "transfer.approve-request";
    public const string TransferApprove = "transfer.approve";
    public const string TransferDispatch = "transfer.dispatch";
    public const string ConsignmentReceive = "consignment.receive";
    public const string ReceiptApprove = "receipt.approve";
    public const string ShortageResolve = "shortage.resolve";
    public const string SendBackReceive = "sendback.receive";
    public const string UserResetPassword = "user.reset-password";
    public const string OfferApprove = "offer.approve";
}

/// <summary>Document types a notification deep-links to (<c>Notifications.DocumentType</c>).</summary>
public static class NotificationDocumentTypes
{
    public const string StockTransfer = "StockTransfer";
    public const string Shipment = "Shipment";
    public const string Consignment = "Consignment";
    public const string Purchase = "Purchase";
    public const string TaxComponent = "TaxComponent";
    public const string TaxProfile = "TaxProfile";
    public const string Product = "Product";
    public const string ProductCategory = "ProductCategory";
    public const string User = "User";
    public const string Offer = "Offer";
}

/// <summary>Permission codes the notification catalogue references; the access service evaluates exactly these.</summary>
public static class NotificationPermissionCodes
{
    public static readonly IReadOnlyList<string> All =
    [
        "StockTransfers.View", "StockTransfers.ApproveRequest", "StockTransfers.Approve", "StockTransfers.Dispatch", "StockTransfers.Receive",
        "StockTransfers.ApproveReceipt", "StockTransfers.Resolve",
        "Shipments.View", "Shipments.Plan",
        "Purchase.View", "Purchase.Pay", "Purchase.Refund", "Purchase.Return",
        "Tax.View", "Tax.Manage",
        "Sales.View", "Inventory.Price", "Inventory.View",
        "Users.ResetPassword", "Branch.Users.ResetPassword",
        "Payments.GatewayManage",
        "Offers.Manage", "Offers.Approve",
    ];
}
