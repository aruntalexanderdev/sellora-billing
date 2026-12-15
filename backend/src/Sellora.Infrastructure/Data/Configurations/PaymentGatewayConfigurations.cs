using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

// Payment gateway (docs/features/payment-gateway.md, Database design). CompanyId -> Companies (Restrict) and the "Company" query
// filter come from SelloraDbContext for every ICompanyOwned entity; the catalog is platform-level (no filter). Composite
// same-company FKs are navigation-less with explicit names (<= 63 bytes). User ids are snapshots without FKs unless stated.

public class PaymentGatewayCatalogItemConfiguration : IEntityTypeConfiguration<PaymentGatewayCatalogItem>
{
    public void Configure(EntityTypeBuilder<PaymentGatewayCatalogItem> builder)
    {
        builder.HasKey(c => c.Provider);
        builder.Property(c => c.Provider).HasConversion<string>().HasMaxLength(20).ValueGeneratedNever();
        builder.Property(c => c.IsOffered).HasDefaultValue(false);
        builder.Property(c => c.UpdatedAt).HasDefaultValueSql("now()");
        builder.ToTable(t => t.HasCheckConstraint("CK_PaymentGatewayCatalogItems_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')"));
    }
}

public class PaymentGatewayConnectionConfiguration : IEntityTypeConfiguration<PaymentGatewayConnection>
{
    public void Configure(EntityTypeBuilder<PaymentGatewayConnection> builder)
    {
        builder.HasKey(c => c.Id);
        builder.HasAlternateKey(c => new { c.CompanyId, c.Id });
        builder.Property(c => c.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Mode).HasConversion<string>().HasMaxLength(10).HasDefaultValue(GatewayConnectionMode.Test);
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(20).HasDefaultValue(GatewayConnectionStatus.Draft);
        builder.Property(c => c.KeyIdProtected).HasMaxLength(4096);
        builder.Property(c => c.KeySecretProtected).HasMaxLength(4096);
        builder.Property(c => c.WebhookSecretProtected).HasMaxLength(4096);
        builder.Property(c => c.KeyIdHint).HasMaxLength(8);
        builder.Property(c => c.KeySecretHint).HasMaxLength(8);
        builder.Property(c => c.WebhookSecretHint).HasMaxLength(8);
        builder.Property(c => c.QrValidityMinutes).HasDefaultValue(15);
        builder.Property(c => c.UseForPosUpi).HasDefaultValue(false);
        builder.Property(c => c.UseForPaymentLinks).HasDefaultValue(true);
        builder.Property(c => c.UseForCards).HasDefaultValue(true);
        builder.Property(c => c.LastTestResult).HasMaxLength(20);
        builder.Property(c => c.LastTestError).HasMaxLength(500);
        builder.Property(c => c.TestQrProviderId).HasMaxLength(64);
        builder.Property(c => c.TestQrStatus).HasMaxLength(20);
        builder.Property(c => c.LastWebhookError).HasMaxLength(200);
        builder.Property(c => c.Version).IsRowVersion();

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PaymentGatewayConnections_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
            t.HasCheckConstraint("CK_PaymentGatewayConnections_Mode", "\"Mode\" IN ('Test', 'Live')");
            t.HasCheckConstraint("CK_PaymentGatewayConnections_Status", "\"Status\" IN ('Draft', 'Enabled', 'Disabled')");
            t.HasCheckConstraint("CK_PaymentGatewayConnections_QrValidity", "\"QrValidityMinutes\" IN (5, 10, 15, 20, 30)");
            t.HasCheckConstraint("CK_PaymentGatewayConnections_LastTestResult", "\"LastTestResult\" IS NULL OR \"LastTestResult\" IN ('Success', 'Failed')");
            // PG-D20: a Test-mode connection is never Enabled; Enabled needs a successful test, a settlement account and all secrets.
            t.HasCheckConstraint("CK_PaymentGatewayConnections_Enabled",
                "\"Status\" <> 'Enabled' OR (\"Mode\" = 'Live' AND COALESCE(\"LastTestResult\", '') = 'Success' AND \"SettlementAccountId\" IS NOT NULL " +
                "AND \"KeyIdProtected\" IS NOT NULL AND \"KeySecretProtected\" IS NOT NULL AND \"WebhookSecretProtected\" IS NOT NULL)");
        });

        // PG-D9/D15: one connection per company in v1.
        builder.HasIndex(c => c.CompanyId, "IX_PaymentGatewayConnections_CompanyId_Unique").IsUnique();
        builder.HasIndex(c => new { c.CompanyId, c.SettlementAccountId }, "IX_PaymentGatewayConnections_CompanyId_SettlementAccountId");

        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(c => new { c.CompanyId, c.SettlementAccountId })
            .HasPrincipalKey(f => new { f.CompanyId, f.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PaymentGatewayConnections_FinancialAccounts_Settlement");
    }
}

public class PaymentLinkConfiguration : IEntityTypeConfiguration<PaymentLink>
{
    public void Configure(EntityTypeBuilder<PaymentLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.HasAlternateKey(l => new { l.CompanyId, l.Id });
        builder.Property(l => l.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Amount).HasColumnType("numeric(18,2)");
        builder.Property(l => l.AllowedMethods).HasMaxLength(60).IsRequired();
        builder.Property(l => l.ProviderLinkId).HasMaxLength(64);
        builder.Property(l => l.ShortUrl).HasMaxLength(300);
        builder.Property(l => l.LastCheckError).HasMaxLength(500);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PaymentLinks_Status", "\"Status\" IN ('Creating', 'Active', 'Paid', 'Cancelled', 'Expired', 'Failed', 'NeedsReview')");
            t.HasCheckConstraint("CK_PaymentLinks_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
            t.HasCheckConstraint("CK_PaymentLinks_Amount_Positive", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_PaymentLinks_Paid", "(\"Status\" = 'Paid') = (\"PaidGatewayPaymentId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_PaymentLinks_Cancelled", "\"Status\" <> 'Cancelled' OR \"CancelledAt\" IS NOT NULL");
        });

        builder.HasIndex(l => new { l.ConnectionId, l.ProviderLinkId }, "IX_PaymentLinks_ConnectionId_ProviderLinkId").IsUnique().HasFilter("\"ProviderLinkId\" IS NOT NULL");
        builder.HasIndex(l => l.PaidGatewayPaymentId, "IX_PaymentLinks_PaidGatewayPaymentId").IsUnique();
        builder.HasIndex(l => new { l.CompanyId, l.SalesInvoiceId, l.CreatedAt }, "IX_PaymentLinks_CompanyId_SalesInvoiceId_CreatedAt");
        builder.HasIndex(l => l.NextCheckAt, "IX_PaymentLinks_NextCheckAt_Open").HasFilter("\"Status\" IN ('Creating', 'Active')");
        builder.HasIndex(l => new { l.CompanyId, l.ConnectionId }, "IX_PaymentLinks_CompanyId_ConnectionId");
        builder.HasIndex(l => new { l.CompanyId, l.CustomerId }, "IX_PaymentLinks_CompanyId_CustomerId");

        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(l => new { l.CompanyId, l.SalesInvoiceId })
            .HasPrincipalKey(i => new { i.CompanyId, i.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PaymentLinks_SalesInvoices_CompanyId_SalesInvoiceId");
        builder.HasOne<PaymentGatewayConnection>().WithMany().HasForeignKey(l => new { l.CompanyId, l.ConnectionId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PaymentLinks_PaymentGatewayConnections_ConnectionId");
        builder.HasOne<Customer>().WithMany().HasForeignKey(l => new { l.CompanyId, l.CustomerId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PaymentLinks_Customers_CompanyId_CustomerId");
        builder.HasOne<GatewayPayment>().WithMany().HasForeignKey(l => new { l.CompanyId, l.PaidGatewayPaymentId })
            .HasPrincipalKey(p => new { p.CompanyId, p.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_PaymentLinks_GatewayPayments_PaidGatewayPaymentId");
    }
}

public class GatewayPaymentConfiguration : IEntityTypeConfiguration<GatewayPayment>
{
    public void Configure(EntityTypeBuilder<GatewayPayment> builder)
    {
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.CompanyId, p.Id });
        builder.Property(p => p.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.ProviderPaymentId).HasMaxLength(64).IsRequired();
        builder.Property(p => p.Method).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Amount).HasColumnType("numeric(18,2)");
        builder.Property(p => p.Utr).HasMaxLength(50);
        builder.Property(p => p.CardNetwork).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.CardLast4).HasMaxLength(4).IsFixedLength();
        builder.Property(p => p.AppliedAmount).HasColumnType("numeric(18,2)").HasDefaultValue(0m);
        builder.Property(p => p.ExcessRefundedAmount).HasColumnType("numeric(18,2)").HasDefaultValue(0m);
        builder.Property(p => p.RefundedAmount).HasColumnType("numeric(18,2)").HasDefaultValue(0m);
        builder.Property(p => p.ReviewStatus).HasConversion<string>().HasMaxLength(20).HasDefaultValue(GatewayReviewStatus.None);
        builder.Property(p => p.CapturedVia).HasConversion<string>().HasMaxLength(10);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_GatewayPayments_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
            t.HasCheckConstraint("CK_GatewayPayments_Method", "\"Method\" IN ('Upi', 'Card', 'BankTransfer')");
            t.HasCheckConstraint("CK_GatewayPayments_Amount_Positive", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_GatewayPayments_Source", "num_nonnulls(\"UpiPaymentAttemptId\", \"PaymentLinkId\") = 1");
            t.HasCheckConstraint("CK_GatewayPayments_Applied", "\"AppliedAmount\" >= 0 AND \"ExcessRefundedAmount\" >= 0 AND \"RefundedAmount\" >= 0");
            t.HasCheckConstraint("CK_GatewayPayments_Split", "\"AppliedAmount\" + \"ExcessRefundedAmount\" <= \"Amount\"");
            t.HasCheckConstraint("CK_GatewayPayments_Refunded", "\"RefundedAmount\" <= \"Amount\"");
            t.HasCheckConstraint("CK_GatewayPayments_ReviewStatus", "\"ReviewStatus\" IN ('None', 'Open', 'Resolved')");
            t.HasCheckConstraint("CK_GatewayPayments_CapturedVia", "\"CapturedVia\" IN ('Webhook', 'Poll', 'FinalCheck')");
            t.HasCheckConstraint("CK_GatewayPayments_CardLast4", "\"CardLast4\" IS NULL OR \"CardLast4\" ~ '^[0-9]{4}$'");
            t.HasCheckConstraint("CK_GatewayPayments_CardNetwork", "\"CardNetwork\" IS NULL OR \"CardNetwork\" IN ('Visa','Mastercard','RuPay','Amex','Diners','Other')");
            t.HasCheckConstraint("CK_GatewayPayments_CardDetails", "(\"CardLast4\" IS NULL AND \"CardNetwork\" IS NULL) OR \"Method\" = 'Card'");
        });

        // PG-D18: the provider payment id is the unique key and the double-confirmation backstop.
        builder.HasIndex(p => new { p.CompanyId, p.Provider, p.ProviderPaymentId }, "IX_GatewayPayments_Provider_ProviderPaymentId").IsUnique();
        builder.HasIndex(p => new { p.CompanyId, p.ReviewStatus }, "IX_GatewayPayments_CompanyId_ReviewStatus_Open").HasFilter("\"ReviewStatus\" = 'Open'");
        builder.HasIndex(p => new { p.CompanyId, p.SalesInvoiceId }, "IX_GatewayPayments_CompanyId_SalesInvoiceId");
        builder.HasIndex(p => new { p.CompanyId, p.ConnectionId }, "IX_GatewayPayments_CompanyId_ConnectionId");
        builder.HasIndex(p => new { p.CompanyId, p.UpiPaymentAttemptId }, "IX_GatewayPayments_CompanyId_UpiPaymentAttemptId");
        builder.HasIndex(p => new { p.CompanyId, p.PaymentLinkId }, "IX_GatewayPayments_CompanyId_PaymentLinkId");
        builder.HasIndex(p => p.MatchedSalesPaymentId, "IX_GatewayPayments_MatchedSalesPaymentId");

        builder.HasOne<PaymentGatewayConnection>().WithMany().HasForeignKey(p => new { p.CompanyId, p.ConnectionId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayPayments_PaymentGatewayConnections_ConnectionId");
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(p => new { p.CompanyId, p.SalesInvoiceId })
            .HasPrincipalKey(i => new { i.CompanyId, i.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayPayments_SalesInvoices_CompanyId_SalesInvoiceId");
        builder.HasOne<UpiPaymentAttempt>().WithMany().HasForeignKey(p => new { p.CompanyId, p.UpiPaymentAttemptId })
            .HasPrincipalKey(a => new { a.CompanyId, a.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayPayments_UpiPaymentAttempts_AttemptId");
        builder.HasOne<PaymentLink>().WithMany().HasForeignKey(p => new { p.CompanyId, p.PaymentLinkId })
            .HasPrincipalKey(l => new { l.CompanyId, l.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayPayments_PaymentLinks_PaymentLinkId");
        builder.HasOne<SalesPayment>().WithMany().HasForeignKey(p => p.MatchedSalesPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}

public class GatewayRefundConfiguration : IEntityTypeConfiguration<GatewayRefund>
{
    public void Configure(EntityTypeBuilder<GatewayRefund> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Purpose).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Amount).HasColumnType("numeric(18,2)");
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.ProviderRefundId).HasMaxLength(64);
        builder.Property(r => r.Reason).HasMaxLength(500).IsRequired();
        builder.Property(r => r.ManualNote).HasMaxLength(500);
        builder.Property(r => r.FailureCode).HasMaxLength(50);
        builder.Property(r => r.FailureMessage).HasMaxLength(500);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_GatewayRefunds_Purpose", "\"Purpose\" IN ('SaleRefund', 'ReturnRefund', 'PaymentReversal', 'Excess')");
            t.HasCheckConstraint("CK_GatewayRefunds_Status", "\"Status\" IN ('Requested', 'Pending', 'Processed', 'Failed', 'NeedsReview', 'RecordedManually')");
            t.HasCheckConstraint("CK_GatewayRefunds_Amount_Positive", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_GatewayRefunds_LocalEntry", "NOT (\"Status\" IN ('Pending', 'Processed') AND \"Purpose\" <> 'Excess') OR \"RefundSalesPaymentId\" IS NOT NULL");
            t.HasCheckConstraint("CK_GatewayRefunds_ManualNote", "\"Status\" <> 'RecordedManually' OR (\"ManualNote\" IS NOT NULL AND btrim(\"ManualNote\") <> '')");
        });

        builder.HasIndex(r => new { r.ConnectionId, r.ProviderRefundId }, "IX_GatewayRefunds_ConnectionId_ProviderRefundId").IsUnique().HasFilter("\"ProviderRefundId\" IS NOT NULL");
        builder.HasIndex(r => r.RefundSalesPaymentId, "IX_GatewayRefunds_RefundSalesPaymentId").IsUnique();
        builder.HasIndex(r => new { r.CompanyId, r.GatewayPaymentId }, "IX_GatewayRefunds_CompanyId_GatewayPaymentId");
        builder.HasIndex(r => new { r.CompanyId, r.SalesInvoiceId }, "IX_GatewayRefunds_CompanyId_SalesInvoiceId");
        builder.HasIndex(r => new { r.CompanyId, r.ConnectionId }, "IX_GatewayRefunds_CompanyId_ConnectionId");
        builder.HasIndex(r => r.NextCheckAt, "IX_GatewayRefunds_NextCheckAt_Open").HasFilter("\"Status\" IN ('Requested', 'Pending')");
        builder.HasIndex(r => r.SalesReturnId, "IX_GatewayRefunds_SalesReturnId");

        builder.HasOne<GatewayPayment>().WithMany().HasForeignKey(r => new { r.CompanyId, r.GatewayPaymentId })
            .HasPrincipalKey(p => new { p.CompanyId, p.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayRefunds_GatewayPayments_GatewayPaymentId");
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(r => new { r.CompanyId, r.SalesInvoiceId })
            .HasPrincipalKey(i => new { i.CompanyId, i.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayRefunds_SalesInvoices_CompanyId_SalesInvoiceId");
        builder.HasOne<PaymentGatewayConnection>().WithMany().HasForeignKey(r => new { r.CompanyId, r.ConnectionId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayRefunds_PaymentGatewayConnections_ConnectionId");
        builder.HasOne<SalesPayment>().WithMany().HasForeignKey(r => r.RefundSalesPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesReturn>().WithMany().HasForeignKey(r => r.SalesReturnId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}

public class GatewayWebhookEventConfiguration : IEntityTypeConfiguration<GatewayWebhookEvent>
{
    public void Configure(EntityTypeBuilder<GatewayWebhookEvent> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.ProviderEventId).HasMaxLength(100).IsRequired();
        builder.Property(e => e.EventType).HasMaxLength(60).IsRequired();
        builder.Property(e => e.ProviderEntityId).HasMaxLength(64);
        builder.Property(e => e.PayloadSha256).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(e => e.PayloadRaw).HasColumnType("text");
        builder.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Error).HasMaxLength(500);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_GatewayWebhookEvents_Provider", "\"Provider\" IN ('Razorpay', 'Cashfree', 'PhonePe')");
            t.HasCheckConstraint("CK_GatewayWebhookEvents_Outcome", "\"Outcome\" IN ('Received', 'Applied', 'Duplicate', 'Matched', 'Unmatched', 'Ignored', 'TestIgnored', 'Failed')");
        });

        // PG-D13: the provider event id is the idempotency key.
        builder.HasIndex(e => new { e.ConnectionId, e.ProviderEventId }, "IX_GatewayWebhookEvents_ConnectionId_ProviderEventId").IsUnique();
        // PG-D28 purge and retry scans.
        builder.HasIndex(e => e.ReceivedAt, "IX_GatewayWebhookEvents_ReceivedAt_Purge").HasFilter("\"PayloadRaw\" IS NOT NULL");
        builder.HasIndex(e => new { e.Outcome, e.ReceivedAt }, "IX_GatewayWebhookEvents_Outcome_ReceivedAt_Retry").HasFilter("\"Outcome\" IN ('Received', 'Failed')");
        builder.HasIndex(e => e.GatewayPaymentId, "IX_GatewayWebhookEvents_GatewayPaymentId");
        builder.HasIndex(e => e.GatewayRefundId, "IX_GatewayWebhookEvents_GatewayRefundId");

        builder.HasOne<PaymentGatewayConnection>().WithMany().HasForeignKey(e => new { e.CompanyId, e.ConnectionId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_GatewayWebhookEvents_PaymentGatewayConnections_ConnectionId");
        builder.HasOne<GatewayPayment>().WithMany().HasForeignKey(e => e.GatewayPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GatewayRefund>().WithMany().HasForeignKey(e => e.GatewayRefundId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}
