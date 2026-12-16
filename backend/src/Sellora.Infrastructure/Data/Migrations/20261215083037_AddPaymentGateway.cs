using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentGateway : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "PayeeVpa",
                table: "UpiPaymentAttempts",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255);

            migrationBuilder.AlterColumn<string>(
                name: "PayeeName",
                table: "UpiPaymentAttempts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AddColumn<int>(
                name: "CheckFailures",
                table: "UpiPaymentAttempts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CloseReason",
                table: "UpiPaymentAttempts",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConnectionId",
                table: "UpiPaymentAttempts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "GatewayClosedAt",
                table: "UpiPaymentAttempts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastCheckError",
                table: "UpiPaymentAttempts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastCheckedAt",
                table: "UpiPaymentAttempts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextCheckAt",
                table: "UpiPaymentAttempts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderQrId",
                table: "UpiPaymentAttempts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QrImageUrl",
                table: "UpiPaymentAttempts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "QrPayload",
                table: "UpiPaymentAttempts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "GatewayPaymentId",
                table: "SalesPayments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "SalesPaymentId",
                table: "PaymentReferenceClaims",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "GatewayPaymentId",
                table: "PaymentReferenceClaims",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_UpiPaymentAttempts_CompanyId_Id",
                table: "UpiPaymentAttempts",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.CreateTable(
                name: "PaymentGatewayCatalogItems",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsOffered = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentGatewayCatalogItems", x => x.Provider);
                    table.CheckConstraint("CK_PaymentGatewayCatalogItems_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
                });

            migrationBuilder.CreateTable(
                name: "PaymentGatewayConnections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "Test"),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Draft"),
                    KeyIdProtected = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    KeySecretProtected = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    WebhookSecretProtected = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                    KeyIdHint = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    KeySecretHint = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    WebhookSecretHint = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    SettlementAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    QrValidityMinutes = table.Column<int>(type: "integer", nullable: false, defaultValue: 15),
                    UseForPosUpi = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    UseForPaymentLinks = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    UseForCards = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    LastTestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastTestResult = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    LastTestLatencyMs = table.Column<int>(type: "integer", nullable: true),
                    LastTestError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TestQrProviderId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TestQrStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    TestQrCreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastWebhookAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastWebhookFailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastWebhookError = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    EnabledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EnabledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DisabledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DisabledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentGatewayConnections", x => x.Id);
                    table.UniqueConstraint("AK_PaymentGatewayConnections_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentGatewayConnections_Enabled", "\"Status\" <> 'Enabled' OR (\"Mode\" = 'Live' AND \"LastTestResult\" = 'Success' AND \"SettlementAccountId\" IS NOT NULL AND \"KeyIdProtected\" IS NOT NULL AND \"KeySecretProtected\" IS NOT NULL AND \"WebhookSecretProtected\" IS NOT NULL)");
                    table.CheckConstraint("CK_PaymentGatewayConnections_LastTestResult", "\"LastTestResult\" IS NULL OR \"LastTestResult\" IN ('Success', 'Failed')");
                    table.CheckConstraint("CK_PaymentGatewayConnections_Mode", "\"Mode\" IN ('Test', 'Live')");
                    table.CheckConstraint("CK_PaymentGatewayConnections_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
                    table.CheckConstraint("CK_PaymentGatewayConnections_QrValidity", "\"QrValidityMinutes\" IN (5, 10, 15, 20, 30)");
                    table.CheckConstraint("CK_PaymentGatewayConnections_Status", "\"Status\" IN ('Draft', 'Enabled', 'Disabled')");
                    table.ForeignKey(
                        name: "FK_PaymentGatewayConnections_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentGatewayConnections_FinancialAccounts_Settlement",
                        columns: x => new { x.CompanyId, x.SettlementAccountId },
                        principalTable: "FinancialAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GatewayPayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProviderPaymentId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpiPaymentAttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaymentLinkId = table.Column<Guid>(type: "uuid", nullable: true),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Utr = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CardNetwork = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CardLast4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    AppliedAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    ExcessRefundedAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    RefundedAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false, defaultValue: 0m),
                    ReviewStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "None"),
                    MatchedSalesPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    PaidAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CapturedVia = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayPayments", x => x.Id);
                    table.UniqueConstraint("AK_GatewayPayments_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_GatewayPayments_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_GatewayPayments_Applied", "\"AppliedAmount\" >= 0 AND \"ExcessRefundedAmount\" >= 0 AND \"RefundedAmount\" >= 0");
                    table.CheckConstraint("CK_GatewayPayments_CapturedVia", "\"CapturedVia\" IN ('Webhook', 'Poll', 'FinalCheck')");
                    table.CheckConstraint("CK_GatewayPayments_CardDetails", "(\"CardLast4\" IS NULL AND \"CardNetwork\" IS NULL) OR \"Method\" = 'Card'");
                    table.CheckConstraint("CK_GatewayPayments_CardLast4", "\"CardLast4\" IS NULL OR \"CardLast4\" ~ '^[0-9]{4}$'");
                    table.CheckConstraint("CK_GatewayPayments_CardNetwork", "\"CardNetwork\" IS NULL OR \"CardNetwork\" IN ('Visa','Mastercard','RuPay','Amex','Diners','Other')");
                    table.CheckConstraint("CK_GatewayPayments_Method", "\"Method\" IN ('Upi', 'Card', 'BankTransfer')");
                    table.CheckConstraint("CK_GatewayPayments_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
                    table.CheckConstraint("CK_GatewayPayments_Refunded", "\"RefundedAmount\" <= \"Amount\"");
                    table.CheckConstraint("CK_GatewayPayments_ReviewStatus", "\"ReviewStatus\" IN ('None', 'Open', 'Resolved')");
                    table.CheckConstraint("CK_GatewayPayments_Source", "num_nonnulls(\"UpiPaymentAttemptId\", \"PaymentLinkId\") = 1");
                    table.CheckConstraint("CK_GatewayPayments_Split", "\"AppliedAmount\" + \"ExcessRefundedAmount\" <= \"Amount\"");
                    table.ForeignKey(
                        name: "FK_GatewayPayments_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayPayments_PaymentGatewayConnections_ConnectionId",
                        columns: x => new { x.CompanyId, x.ConnectionId },
                        principalTable: "PaymentGatewayConnections",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayPayments_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayPayments_SalesPayments_MatchedSalesPaymentId",
                        column: x => x.MatchedSalesPaymentId,
                        principalTable: "SalesPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayPayments_UpiPaymentAttempts_AttemptId",
                        columns: x => new { x.CompanyId, x.UpiPaymentAttemptId },
                        principalTable: "UpiPaymentAttempts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GatewayRefunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    GatewayPaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProviderRefundId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RefundSalesPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    SalesReturnId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ManualNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    FailureMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextCheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckFailures = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayRefunds", x => x.Id);
                    table.CheckConstraint("CK_GatewayRefunds_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_GatewayRefunds_LocalEntry", "NOT (\"Status\" IN ('Pending', 'Processed') AND \"Purpose\" <> 'Excess') OR \"RefundSalesPaymentId\" IS NOT NULL");
                    table.CheckConstraint("CK_GatewayRefunds_ManualNote", "\"Status\" <> 'RecordedManually' OR (\"ManualNote\" IS NOT NULL AND btrim(\"ManualNote\") <> '')");
                    table.CheckConstraint("CK_GatewayRefunds_Purpose", "\"Purpose\" IN ('SaleRefund', 'ReturnRefund', 'PaymentReversal', 'Excess')");
                    table.CheckConstraint("CK_GatewayRefunds_Status", "\"Status\" IN ('Requested', 'Pending', 'Processed', 'Failed', 'NeedsReview', 'RecordedManually')");
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_GatewayPayments_GatewayPaymentId",
                        columns: x => new { x.CompanyId, x.GatewayPaymentId },
                        principalTable: "GatewayPayments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_PaymentGatewayConnections_ConnectionId",
                        columns: x => new { x.CompanyId, x.ConnectionId },
                        principalTable: "PaymentGatewayConnections",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_SalesPayments_RefundSalesPaymentId",
                        column: x => x.RefundSalesPaymentId,
                        principalTable: "SalesPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayRefunds_SalesReturns_SalesReturnId",
                        column: x => x.SalesReturnId,
                        principalTable: "SalesReturns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    AllowedMethods = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ProviderLinkId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ShortUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PaidGatewayPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    CancelledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    GatewayClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextCheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckFailures = table.Column<int>(type: "integer", nullable: false),
                    LastCheckError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PaymentLinks", x => x.Id);
                    table.UniqueConstraint("AK_PaymentLinks_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentLinks_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentLinks_Cancelled", "\"Status\" <> 'Cancelled' OR \"CancelledAt\" IS NOT NULL");
                    table.CheckConstraint("CK_PaymentLinks_Paid", "(\"Status\" = 'Paid') = (\"PaidGatewayPaymentId\" IS NOT NULL)");
                    table.CheckConstraint("CK_PaymentLinks_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
                    table.CheckConstraint("CK_PaymentLinks_Status", "\"Status\" IN ('Creating', 'Active', 'Paid', 'Cancelled', 'Expired', 'Failed', 'NeedsReview')");
                    table.ForeignKey(
                        name: "FK_PaymentLinks_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentLinks_Customers_CompanyId_CustomerId",
                        columns: x => new { x.CompanyId, x.CustomerId },
                        principalTable: "Customers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentLinks_GatewayPayments_PaidGatewayPaymentId",
                        columns: x => new { x.CompanyId, x.PaidGatewayPaymentId },
                        principalTable: "GatewayPayments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentLinks_PaymentGatewayConnections_ConnectionId",
                        columns: x => new { x.CompanyId, x.ConnectionId },
                        principalTable: "PaymentGatewayConnections",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentLinks_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GatewayWebhookEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProviderEventId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    EventType = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ProviderEntityId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PayloadSha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    PayloadRaw = table.Column<string>(type: "text", nullable: true),
                    PayloadPurgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    GatewayPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    GatewayRefundId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GatewayWebhookEvents", x => x.Id);
                    table.CheckConstraint("CK_GatewayWebhookEvents_Outcome", "\"Outcome\" IN ('Received', 'Applied', 'Duplicate', 'Matched', 'Unmatched', 'Ignored', 'TestIgnored', 'Failed')");
                    table.CheckConstraint("CK_GatewayWebhookEvents_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
                    table.ForeignKey(
                        name: "FK_GatewayWebhookEvents_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayWebhookEvents_GatewayPayments_GatewayPaymentId",
                        column: x => x.GatewayPaymentId,
                        principalTable: "GatewayPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayWebhookEvents_GatewayRefunds_GatewayRefundId",
                        column: x => x.GatewayRefundId,
                        principalTable: "GatewayRefunds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_GatewayWebhookEvents_PaymentGatewayConnections_ConnectionId",
                        columns: x => new { x.CompanyId, x.ConnectionId },
                        principalTable: "PaymentGatewayConnections",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_CompanyId_ConnectionId",
                table: "UpiPaymentAttempts",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_ConnectionId_ProviderQrId",
                table: "UpiPaymentAttempts",
                columns: new[] { "ConnectionId", "ProviderQrId" },
                unique: true,
                filter: "\"ProviderQrId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_UpiPaymentAttempts_NextCheckAt_Gateway",
                table: "UpiPaymentAttempts",
                column: "NextCheckAt",
                filter: "\"Status\" = 'Pending' AND \"Provider\" <> 'Manual'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UpiPaymentAttempts_Connection",
                table: "UpiPaymentAttempts",
                sql: "(\"Provider\" = 'Manual') = (\"ConnectionId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UpiPaymentAttempts_Payee",
                table: "UpiPaymentAttempts",
                sql: "\"Provider\" <> 'Manual' OR (\"PayeeVpa\" IS NOT NULL AND \"PayeeName\" IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPayments_GatewayPaymentId",
                table: "SalesPayments",
                column: "GatewayPaymentId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesPayments_GatewayProvider",
                table: "SalesPayments",
                sql: "(\"GatewayPaymentId\" IS NULL) = (\"Provider\" IS NULL OR \"Provider\" = 'Manual')");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentReferenceClaims_GatewayPaymentId",
                table: "PaymentReferenceClaims",
                column: "GatewayPaymentId",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PaymentReferenceClaims_Owner",
                table: "PaymentReferenceClaims",
                sql: "num_nonnulls(\"SalesPaymentId\", \"GatewayPaymentId\") = 1");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_CompanyId_ConnectionId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_CompanyId_PaymentLinkId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "PaymentLinkId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_CompanyId_ReviewStatus_Open",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "ReviewStatus" },
                filter: "\"ReviewStatus\" = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_CompanyId_SalesInvoiceId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "SalesInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_CompanyId_UpiPaymentAttemptId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "UpiPaymentAttemptId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_MatchedSalesPaymentId",
                table: "GatewayPayments",
                column: "MatchedSalesPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayPayments_Provider_ProviderPaymentId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "Provider", "ProviderPaymentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_CompanyId_ConnectionId",
                table: "GatewayRefunds",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_CompanyId_GatewayPaymentId",
                table: "GatewayRefunds",
                columns: new[] { "CompanyId", "GatewayPaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_CompanyId_SalesInvoiceId",
                table: "GatewayRefunds",
                columns: new[] { "CompanyId", "SalesInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_ConnectionId_ProviderRefundId",
                table: "GatewayRefunds",
                columns: new[] { "ConnectionId", "ProviderRefundId" },
                unique: true,
                filter: "\"ProviderRefundId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_NextCheckAt_Open",
                table: "GatewayRefunds",
                column: "NextCheckAt",
                filter: "\"Status\" IN ('Requested', 'Pending')");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_RefundSalesPaymentId",
                table: "GatewayRefunds",
                column: "RefundSalesPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GatewayRefunds_SalesReturnId",
                table: "GatewayRefunds",
                column: "SalesReturnId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_CompanyId_ConnectionId",
                table: "GatewayWebhookEvents",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_ConnectionId_ProviderEventId",
                table: "GatewayWebhookEvents",
                columns: new[] { "ConnectionId", "ProviderEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_GatewayPaymentId",
                table: "GatewayWebhookEvents",
                column: "GatewayPaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_GatewayRefundId",
                table: "GatewayWebhookEvents",
                column: "GatewayRefundId");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_Outcome_ReceivedAt_Retry",
                table: "GatewayWebhookEvents",
                columns: new[] { "Outcome", "ReceivedAt" },
                filter: "\"Outcome\" IN ('Received', 'Failed')");

            migrationBuilder.CreateIndex(
                name: "IX_GatewayWebhookEvents_ReceivedAt_Purge",
                table: "GatewayWebhookEvents",
                column: "ReceivedAt",
                filter: "\"PayloadRaw\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentGatewayConnections_CompanyId_SettlementAccountId",
                table: "PaymentGatewayConnections",
                columns: new[] { "CompanyId", "SettlementAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentGatewayConnections_CompanyId_Unique",
                table: "PaymentGatewayConnections",
                column: "CompanyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_CompanyId_ConnectionId",
                table: "PaymentLinks",
                columns: new[] { "CompanyId", "ConnectionId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_CompanyId_CustomerId",
                table: "PaymentLinks",
                columns: new[] { "CompanyId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_CompanyId_PaidGatewayPaymentId",
                table: "PaymentLinks",
                columns: new[] { "CompanyId", "PaidGatewayPaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_CompanyId_SalesInvoiceId_CreatedAt",
                table: "PaymentLinks",
                columns: new[] { "CompanyId", "SalesInvoiceId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_ConnectionId_ProviderLinkId",
                table: "PaymentLinks",
                columns: new[] { "ConnectionId", "ProviderLinkId" },
                unique: true,
                filter: "\"ProviderLinkId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_NextCheckAt_Open",
                table: "PaymentLinks",
                column: "NextCheckAt",
                filter: "\"Status\" IN ('Creating', 'Active')");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentLinks_PaidGatewayPaymentId",
                table: "PaymentLinks",
                column: "PaidGatewayPaymentId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PaymentReferenceClaims_GatewayPayments_GatewayPaymentId",
                table: "PaymentReferenceClaims",
                column: "GatewayPaymentId",
                principalTable: "GatewayPayments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesPayments_GatewayPayments_GatewayPaymentId",
                table: "SalesPayments",
                column: "GatewayPaymentId",
                principalTable: "GatewayPayments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_UpiPaymentAttempts_PaymentGatewayConnections_ConnectionId",
                table: "UpiPaymentAttempts",
                columns: new[] { "CompanyId", "ConnectionId" },
                principalTable: "PaymentGatewayConnections",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_GatewayPayments_PaymentLinks_PaymentLinkId",
                table: "GatewayPayments",
                columns: new[] { "CompanyId", "PaymentLinkId" },
                principalTable: "PaymentLinks",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            // Seed (no backfill). Catalog: Razorpay is the first adapter (AC1); Cashfree and PhonePe are planned. The seeder adds the same permission
            // row on startup (ON CONFLICT keeps this id); Administrator holds every permission implicitly.
            migrationBuilder.Sql("""
                INSERT INTO "PaymentGatewayCatalogItems" ("Provider", "IsOffered", "UpdatedAt") VALUES
                  ('Razorpay', true, now()), ('Cashfree', false, now()), ('PhonePe', false, now())
                ON CONFLICT ("Provider") DO NOTHING;

                INSERT INTO "Permissions" ("Id", "Code", "Module", "Action", "Description") VALUES
                  (md5('perm:Payments.GatewayManage')::uuid, 'Payments.GatewayManage', 'Accounts', 'Manage gateway',
                   'Connect and manage the company''s payment gateway (merchant keys, mode, settlement account, switches).')
                ON CONFLICT ("Code") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses once any gateway data exists: the old model cannot represent it (restore the pre-deploy snapshot instead, D10).
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM "UpiPaymentAttempts" WHERE "Provider" <> 'Manual' OR "Status" = 'NeedsReview' OR "ConnectionId" IS NOT NULL)
                     OR EXISTS (SELECT 1 FROM "PaymentReferenceClaims" WHERE "GatewayPaymentId" IS NOT NULL OR "SalesPaymentId" IS NULL)
                     OR EXISTS (SELECT 1 FROM "SalesPayments" WHERE "GatewayPaymentId" IS NOT NULL)
                     OR EXISTS (SELECT 1 FROM "GatewayPayments")
                     OR EXISTS (SELECT 1 FROM "PaymentGatewayConnections") THEN
                    RAISE EXCEPTION 'AddPaymentGateway Down: gateway attempts, payments, claims or connections exist; restore the pre-deploy snapshot instead.';
                  END IF;
                END $$;

                DELETE FROM "RolePermissions" WHERE "PermissionId" IN (SELECT "Id" FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage');
                DELETE FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage';
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_PaymentReferenceClaims_GatewayPayments_GatewayPaymentId",
                table: "PaymentReferenceClaims");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesPayments_GatewayPayments_GatewayPaymentId",
                table: "SalesPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_UpiPaymentAttempts_PaymentGatewayConnections_ConnectionId",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropForeignKey(
                name: "FK_GatewayPayments_PaymentGatewayConnections_ConnectionId",
                table: "GatewayPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_PaymentLinks_PaymentGatewayConnections_ConnectionId",
                table: "PaymentLinks");

            migrationBuilder.DropForeignKey(
                name: "FK_GatewayPayments_PaymentLinks_PaymentLinkId",
                table: "GatewayPayments");

            migrationBuilder.DropTable(
                name: "GatewayWebhookEvents");

            migrationBuilder.DropTable(
                name: "PaymentGatewayCatalogItems");

            migrationBuilder.DropTable(
                name: "GatewayRefunds");

            migrationBuilder.DropTable(
                name: "PaymentGatewayConnections");

            migrationBuilder.DropTable(
                name: "PaymentLinks");

            migrationBuilder.DropTable(
                name: "GatewayPayments");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_UpiPaymentAttempts_CompanyId_Id",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropIndex(
                name: "IX_UpiPaymentAttempts_CompanyId_ConnectionId",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropIndex(
                name: "IX_UpiPaymentAttempts_ConnectionId_ProviderQrId",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropIndex(
                name: "IX_UpiPaymentAttempts_NextCheckAt_Gateway",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UpiPaymentAttempts_Connection",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UpiPaymentAttempts_Payee",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropIndex(
                name: "IX_SalesPayments_GatewayPaymentId",
                table: "SalesPayments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesPayments_GatewayProvider",
                table: "SalesPayments");

            migrationBuilder.DropIndex(
                name: "IX_PaymentReferenceClaims_GatewayPaymentId",
                table: "PaymentReferenceClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PaymentReferenceClaims_Owner",
                table: "PaymentReferenceClaims");

            migrationBuilder.DropColumn(
                name: "CheckFailures",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "CloseReason",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "ConnectionId",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "GatewayClosedAt",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "LastCheckError",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "LastCheckedAt",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "NextCheckAt",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "ProviderQrId",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "QrImageUrl",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "QrPayload",
                table: "UpiPaymentAttempts");

            migrationBuilder.DropColumn(
                name: "GatewayPaymentId",
                table: "SalesPayments");

            migrationBuilder.DropColumn(
                name: "GatewayPaymentId",
                table: "PaymentReferenceClaims");

            // No defaultValue: the guard at the top of Down refuses while gateway rows (NULL payee or claim owner) exist, and a default left behind
            // would make the schema differ from AddPrintSettingsShowPoweredBy.
            migrationBuilder.AlterColumn<string>(
                name: "PayeeVpa",
                table: "UpiPaymentAttempts",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PayeeName",
                table: "UpiPaymentAttempts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "SalesPaymentId",
                table: "PaymentReferenceClaims",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
