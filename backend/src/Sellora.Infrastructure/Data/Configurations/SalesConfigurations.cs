using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data.Configurations;

public class SalesInvoiceConfiguration : IEntityTypeConfiguration<SalesInvoice>
{
    public void Configure(EntityTypeBuilder<SalesInvoice> builder)
    {
        builder.HasKey(i => i.Id);
        builder.Property(i => i.InvoiceNo).HasMaxLength(30).IsRequired();
        builder.Property(i => i.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
        // PD-D29 party snapshot (lengths follow Customers.Name/Phone/Address, States.Name, GSTIN 15).
        builder.Property(i => i.CustomerName).HasMaxLength(150);
        builder.Property(i => i.CustomerPhone).HasMaxLength(20);
        builder.Property(i => i.CustomerAddress).HasMaxLength(250);
        builder.Property(i => i.CustomerStateName).HasMaxLength(100);
        builder.Property(i => i.CustomerGstin).HasMaxLength(15);

        foreach (var money in new[] { nameof(SalesInvoice.PaidAmount), nameof(SalesInvoice.ReturnedAmount), nameof(SalesInvoice.Subtotal), nameof(SalesInvoice.TaxTotal), nameof(SalesInvoice.DiscountTotal), nameof(SalesInvoice.GrandTotal) })
        {
            builder.Property(money).HasColumnType("numeric(18,2)");
        }

        // TP-4 tax snapshot: the new header money columns are numeric(18,4); the existing numeric(18,2) ones are untouched. DB defaults keep the previous build able to insert.
        builder.Property(i => i.BillDiscountPercent).HasColumnType("numeric(9,4)");
        foreach (var money in new[] { nameof(SalesInvoice.BillDiscountAmount), nameof(SalesInvoice.BillCharges) })
        {
            builder.Property(money).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        }
        // R5a bill offer snapshot; the DB default keeps the previous build able to insert.
        builder.Property(i => i.BillOfferName).HasMaxLength(80);
        builder.Property(i => i.BillOfferKind).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.BillOfferValue).HasColumnType("numeric(18,4)");
        builder.Property(i => i.BillOfferMinAmount).HasColumnType("numeric(18,4)");
        builder.Property(i => i.BillOfferAmount).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        builder.HasOne<Offer>().WithMany().HasForeignKey(i => new { i.CompanyId, i.BillOfferId }).HasPrincipalKey(o => new { o.CompanyId, o.Id })
            .IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_SalesInvoices_Offers_CompanyId_BillOfferId");
        builder.HasIndex(i => new { i.CompanyId, i.BillOfferId }, "IX_SalesInvoices_CompanyId_BillOfferId").HasFilter("\"BillOfferId\" IS NOT NULL");
        builder.Property(i => i.TaxableTotal).HasColumnType("numeric(18,4)");
        builder.Property(i => i.PlaceOfSupply).HasConversion<string>().HasMaxLength(20);
        builder.Property(i => i.PriceLevel).HasConversion<string>().HasMaxLength(16); // R3b; NULL on pre-R3b invoices
        builder.Property(i => i.PartyTaxStatus).HasConversion<string>().HasMaxLength(20).HasDefaultValue(PartyTaxStatus.Unspecified);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalesInvoices_PlaceOfSupply", PurchaseTaxValues.PlaceOfSupplyOrNull);
            t.HasCheckConstraint("CK_SalesInvoices_PartyTaxStatus", "\"PartyTaxStatus\" IN ('Unspecified')");
            t.HasCheckConstraint("CK_SalesInvoices_BillDiscountPercent_Range", "\"BillDiscountPercent\" IS NULL OR (\"BillDiscountPercent\" >= 0 AND \"BillDiscountPercent\" <= 100)");
            t.HasCheckConstraint("CK_SalesInvoices_BillAmounts_NonNegative", "\"BillDiscountAmount\" >= 0 AND \"BillCharges\" >= 0");
            t.HasCheckConstraint("CK_SalesInvoices_BillOffer_Snapshot", OfferCheck.BillSnapshot);
            t.HasCheckConstraint("CK_SalesInvoices_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel", nullable: true));
        });
        // States are global masters: simple FKs (the state the supply was placed in = the buyer's, and the seller's own). The migrations add them NOT VALID, then validate.
        builder.HasOne<State>().WithMany().HasForeignKey(i => i.PlaceOfSupplyStateId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesInvoices_States_PlaceOfSupplyStateId");
        builder.HasOne<State>().WithMany().HasForeignKey(i => i.SellerStateId).IsRequired(false).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesInvoices_States_SellerStateId");
        builder.HasIndex(i => i.PlaceOfSupplyStateId, "IX_SalesInvoices_PlaceOfSupplyStateId");
        builder.HasIndex(i => i.SellerStateId, "IX_SalesInvoices_SellerStateId");

        builder.Ignore(i => i.NetTotal);
        builder.Ignore(i => i.DueAmount);
        builder.Ignore(i => i.RefundableAmount);
        builder.Ignore(i => i.PaymentStatus);

        builder.HasAlternateKey(i => new { i.CompanyId, i.Id });
        builder.HasIndex(i => new { i.CompanyId, i.InvoiceNo }, "IX_SalesInvoices_CompanyId_InvoiceNo").IsUnique();
        builder.HasIndex(i => new { i.CompanyId, i.BranchId, i.InvoiceDate }, "IX_SalesInvoices_CompanyId_BranchId_InvoiceDate");
        // Same-company branch: (CompanyId, BranchId) -> Branches (CompanyId, Id). Navigation-less (no filtered required navigation, Phase 1 section 8).
        builder.HasOne<Branch>().WithMany().HasForeignKey(i => new { i.CompanyId, i.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesInvoices_Branches_CompanyId_BranchId");
        // Phase 8: the one location this document moves stock at. Same-company composite FK, navigation-less; FK index leads with CompanyId.
        builder.HasOne<StockLocation>().WithMany().HasForeignKey(i => new { i.CompanyId, i.StockLocationId })
            .HasPrincipalKey(l => new { l.CompanyId, l.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesInvoices_StockLocations_CompanyId_StockLocationId");
        builder.HasIndex(i => new { i.CompanyId, i.StockLocationId }, "IX_SalesInvoices_CompanyId_StockLocationId");

        builder.HasOne(i => i.Customer).WithMany().HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.Restrict);
        // Same-company guarantee: the customer belongs to the invoice's company.
        builder.HasOne<Customer>().WithMany().HasForeignKey(i => new { i.CompanyId, i.CustomerId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(i => i.CreatedByUser).WithMany().HasForeignKey(i => i.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(i => i.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class SalesPaymentConfiguration : IEntityTypeConfiguration<SalesPayment>
{
    public void Configure(EntityTypeBuilder<SalesPayment> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Amount).HasColumnType("numeric(18,2)");
        builder.Property(p => p.ExchangeRateToBase).HasColumnType("numeric(18,6)");
        builder.Property(p => p.BaseAmount).HasColumnType("numeric(18,2)");
        builder.Property(p => p.PaymentMethod).HasConversion<string>().HasMaxLength(20);

        builder.Property(p => p.Kind).HasConversion<string>().HasMaxLength(10).HasDefaultValue(PaymentEntryKind.Payment);
        builder.Property(p => p.Reason).HasMaxLength(200);
        builder.Property(p => p.Reference).HasMaxLength(50);
        builder.Property(p => p.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.UpiVpa).HasMaxLength(255);
        builder.Property(p => p.UpiPayeeName).HasMaxLength(100);
        builder.Property(p => p.CardLast4).HasMaxLength(4).IsFixedLength();
        builder.Property(p => p.CardNetwork).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.ReceivedOn).HasColumnType("date");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalesPayments_Amount_Positive", "\"Amount\" > 0");
            // Card and bank transfer payments (CB-D2, CB-D4, CB-D11): reference shape per method; old rows keep NULL.
            t.HasCheckConstraint("CK_SalesPayments_BankTransferUtr", "\"PaymentMethod\" <> 'BankTransfer' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[A-Z0-9]{6,22}$'");
            t.HasCheckConstraint("CK_SalesPayments_CardReference", "\"PaymentMethod\" <> 'Card' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[A-Z0-9]{4,12}$'");
            t.HasCheckConstraint("CK_SalesPayments_CardDetails", "(\"CardLast4\" IS NULL AND \"CardNetwork\" IS NULL) OR (\"PaymentMethod\" = 'Card' AND \"Kind\" = 'Payment')");
            t.HasCheckConstraint("CK_SalesPayments_CardLast4", "\"CardLast4\" IS NULL OR \"CardLast4\" ~ '^[0-9]{4}$'");
            t.HasCheckConstraint("CK_SalesPayments_CardNetwork", "\"CardNetwork\" IS NULL OR \"CardNetwork\" IN ('Visa','Mastercard','RuPay','Amex','Diners','Other')");
            t.HasCheckConstraint("CK_SalesPayments_ReceivedOn", "\"ReceivedOn\" IS NULL OR (\"PaymentMethod\" = 'BankTransfer' AND \"Kind\" = 'Payment')");
            // UPI payments (not refunds/reversals, UPI-D10) carry a 12-digit UTR. Rows that predate the feature keep a NULL reference (AC20); the validation script checks new ones.
            t.HasCheckConstraint("CK_SalesPayments_UpiUtr", "\"PaymentMethod\" <> 'Upi' OR \"Kind\" <> 'Payment' OR \"Reference\" IS NULL OR \"Reference\" ~ '^[0-9]{12}$'");
            // QR snapshot: VPA and payee together, UPI only.
            t.HasCheckConstraint("CK_SalesPayments_UpiSnapshot", "(\"UpiVpa\" IS NULL) = (\"UpiPayeeName\" IS NULL) AND (\"UpiVpa\" IS NULL OR \"PaymentMethod\" = 'Upi')");
            // Only a reversal names the payment it undoes.
            t.HasCheckConstraint("CK_SalesPayments_ReversalLink", "(\"Kind\" = 'Reversal') = (\"ReversesPaymentId\" IS NOT NULL)");
            // PG-D18: a gateway-applied entry names its GatewayPayment; manual and legacy entries never do.
            t.HasCheckConstraint("CK_SalesPayments_GatewayProvider", "(\"GatewayPaymentId\" IS NULL) = (\"Provider\" IS NULL OR \"Provider\" = 'Manual')");
        });
        // A payment can be reversed at most once.
        builder.HasIndex(p => p.ReversesPaymentId).IsUnique();
        builder.HasIndex(p => p.SalesReturnId);
        builder.HasIndex(p => new { p.SalesInvoiceId, p.CreatedAt });
        // UPI-D11: UTR search on the sales payment list.
        builder.HasIndex(p => p.Reference);
        builder.HasIndex(p => p.GatewayPaymentId);

        builder.HasOne(p => p.SalesInvoice).WithMany(i => i.Payments).HasForeignKey(p => p.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.ReversesPayment).WithMany().HasForeignKey(p => p.ReversesPaymentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.SalesReturn).WithMany().HasForeignKey(p => p.SalesReturnId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.CreatedByUser).WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GatewayPayment>().WithMany().HasForeignKey(p => p.GatewayPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}

public class SalesReturnConfiguration : IEntityTypeConfiguration<SalesReturn>
{
    public void Configure(EntityTypeBuilder<SalesReturn> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.ReturnNo).HasMaxLength(30).IsRequired();
        builder.Property(r => r.Reason).HasMaxLength(300);
        foreach (var money in new[] { nameof(SalesReturn.TaxableTotal), nameof(SalesReturn.TaxTotal), nameof(SalesReturn.Total) })
        {
            builder.Property(money).HasColumnType("numeric(18,2)");
        }

        builder.ToTable(t => t.HasCheckConstraint("CK_SalesReturns_Total_Positive", "\"Total\" >= 0"));
        builder.HasIndex(r => new { r.CompanyId, r.ReturnNo }, "IX_SalesReturns_CompanyId_ReturnNo").IsUnique();
        builder.HasIndex(r => new { r.CompanyId, r.BranchId, r.ReturnDate }, "IX_SalesReturns_CompanyId_BranchId_ReturnDate");
        // Same-company branch: (CompanyId, BranchId) -> Branches (CompanyId, Id). Navigation-less (no filtered required navigation, Phase 1 section 8).
        builder.HasOne<Branch>().WithMany().HasForeignKey(r => new { r.CompanyId, r.BranchId })
            .HasPrincipalKey(b => new { b.CompanyId, b.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesReturns_Branches_CompanyId_BranchId");
        // Phase 8: the one location this document moves stock at. Same-company composite FK, navigation-less; FK index leads with CompanyId.
        builder.HasOne<StockLocation>().WithMany().HasForeignKey(r => new { r.CompanyId, r.StockLocationId })
            .HasPrincipalKey(l => new { l.CompanyId, l.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_SalesReturns_StockLocations_CompanyId_StockLocationId");
        builder.HasIndex(r => new { r.CompanyId, r.StockLocationId }, "IX_SalesReturns_CompanyId_StockLocationId");
        builder.HasIndex(r => new { r.SalesInvoiceId, r.CreatedAt });

        builder.HasOne(r => r.SalesInvoice).WithMany(i => i.Returns).HasForeignKey(r => r.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        // Same-company guarantee: a return and its invoice share the company.
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(r => new { r.CompanyId, r.SalesInvoiceId })
            .HasPrincipalKey(i => new { i.CompanyId, i.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(r => r.CreatedByUser).WithMany().HasForeignKey(r => r.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class SalesReturnLineConfiguration : IEntityTypeConfiguration<SalesReturnLine>
{
    public void Configure(EntityTypeBuilder<SalesReturnLine> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Qty).HasColumnType("numeric(18,3)");
        builder.Property(l => l.ConversionFactorToBase).HasColumnType("numeric(28,10)");
        builder.Property(l => l.UnitCode).HasMaxLength(10).IsRequired();
        builder.Property(l => l.BaseQty).HasColumnType("numeric(18,3)");
        builder.Property(l => l.Mrp).HasColumnType("numeric(18,4)"); // R3a
        foreach (var money in new[] { nameof(SalesReturnLine.TaxableValue), nameof(SalesReturnLine.TaxAmount), nameof(SalesReturnLine.LineTotal), nameof(SalesReturnLine.CostRestored) })
        {
            builder.Property(money).HasColumnType("numeric(18,4)");
        }

        builder.Property(l => l.PlaceOfSupply).HasConversion<string>().HasMaxLength(20);
        PurchaseTaxValues.MapProfileLink<SalesReturnLine>(builder, "SalesReturnLines");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalesReturnLines_PlaceOfSupply", PurchaseTaxValues.PlaceOfSupplyOrNull);
            t.HasCheckConstraint("CK_SalesReturnLines_TaxProfile_VersionNeedsProfile", PurchaseTaxValues.VersionNeedsProfile);
            t.HasCheckConstraint("CK_SalesReturnLines_Mrp_Positive", "\"Mrp\" IS NULL OR \"Mrp\" > 0");
            t.HasCheckConstraint("CK_SalesReturnLines_Qty_Positive", "\"Qty\" > 0");
            t.HasCheckConstraint("CK_SalesReturnLines_Factor_Positive", "\"ConversionFactorToBase\" > 0");
            t.HasCheckConstraint("CK_SalesReturnLines_UnitCode_NotEmpty", "char_length(\"UnitCode\") > 0");
            t.HasCheckConstraint("CK_SalesReturnLines_BaseQty_Arithmetic", "\"Qty\" * \"ConversionFactorToBase\" = \"BaseQty\"");
        });
        builder.HasIndex(l => l.SalesInvoiceLineId);

        builder.HasOne(l => l.SalesReturn).WithMany(r => r.Lines).HasForeignKey(l => l.SalesReturnId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(l => l.SalesInvoiceLine).WithMany().HasForeignKey(l => l.SalesInvoiceLineId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        // (ProductId, ProductUnitId) -> ProductUnits (ProductId, Id): the return unit must belong to the returned product.
        builder.HasOne(l => l.ProductUnit).WithMany()
            .HasForeignKey(l => new { l.ProductId, l.ProductUnitId })
            .HasPrincipalKey(u => new { u.ProductId, u.Id })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(l => l.Unit).WithMany().HasForeignKey(l => l.UnitId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class SalesInvoiceLineConfiguration : IEntityTypeConfiguration<SalesInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLine> builder)
    {
        builder.HasKey(l => l.Id);

        builder.Property(l => l.Qty).HasColumnType("numeric(18,3)");
        builder.Property(l => l.ConversionFactorToBase).HasColumnType("numeric(28,10)");
        builder.Property(l => l.UnitCode).HasMaxLength(10).IsRequired();
        builder.Property(l => l.ProductName).HasMaxLength(150); // PD-D29: snapshot of Products.Name
        builder.Property(l => l.ListUnitPrice).HasColumnType("numeric(18,4)");
        builder.Property(l => l.PriceOverridden).HasDefaultValue(false);
        // R3a MRP snapshot. DB defaults keep the previous build able to insert.
        builder.Property(l => l.Mrp).HasColumnType("numeric(18,4)");
        builder.Property(l => l.MrpCheckUnitPrice).HasColumnType("numeric(18,4)");
        builder.Property(l => l.AboveMrp).HasDefaultValue(false);
        builder.Property(l => l.AboveMrpReason).HasMaxLength(200);
        builder.Property(l => l.PriceSource).HasConversion<string>().HasMaxLength(16);
        builder.Property(l => l.PriceLevel).HasConversion<string>().HasMaxLength(16); // R3b
        builder.Property(l => l.PriceScope).HasConversion<string>().HasMaxLength(16); // R3b
        // Keep the conventional FK index explicitly: a second index on the same column would otherwise replace it.
        builder.HasIndex(l => l.SalesInvoiceId, "IX_SalesInvoiceLines_SalesInvoiceId");
        builder.HasIndex(l => l.SalesInvoiceId, "IX_SalesInvoiceLines_AboveMrp").HasFilter("\"AboveMrp\"");
        builder.Property(l => l.BaseQty).HasColumnType("numeric(18,3)");
        builder.Property(l => l.TaxRatePercent).HasColumnType("numeric(6,3)");

        // TP-4 tax snapshot. DB defaults (false / 0) keep the previous build able to insert.
        builder.Property(l => l.PlaceOfSupply).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.HsnCode).HasMaxLength(8);
        builder.Property(l => l.PriceIncludesTax).HasDefaultValue(false);
        builder.Property(l => l.BillDiscountShare).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        builder.Property(l => l.BillChargeShare).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        // R5a offer snapshot; the DB defaults keep the previous build able to insert.
        builder.Property(l => l.OfferName).HasMaxLength(80);
        builder.Property(l => l.OfferKind).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.OfferValue).HasColumnType("numeric(18,4)");
        builder.Property(l => l.OfferDiscount).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        builder.Property(l => l.BillOfferShare).HasColumnType("numeric(18,4)").HasDefaultValue(0m);
        builder.HasOne<Offer>().WithMany().HasForeignKey(l => l.OfferId).IsRequired(false).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_SalesInvoiceLines_Offers_OfferId");
        builder.HasIndex(l => l.OfferId, "IX_SalesInvoiceLines_OfferId").HasFilter("\"OfferId\" IS NOT NULL");
        PurchaseTaxValues.MapProfileLink<SalesInvoiceLine>(builder, "SalesInvoiceLines", partialIndexes: true);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalesInvoiceLines_PlaceOfSupply", PurchaseTaxValues.PlaceOfSupplyOrNull);
            t.HasCheckConstraint("CK_SalesInvoiceLines_TaxProfile_VersionNeedsProfile", PurchaseTaxValues.VersionNeedsProfile);
            t.HasCheckConstraint("CK_SalesInvoiceLines_HsnCode_Format", TaxValues.HsnFormat);
            t.HasCheckConstraint("CK_SalesInvoiceLines_BillShares_NonNegative", "\"BillDiscountShare\" >= 0 AND \"BillChargeShare\" >= 0");
            t.HasCheckConstraint("CK_SalesInvoiceLines_Qty_Positive", "\"Qty\" > 0");
            t.HasCheckConstraint("CK_SalesInvoiceLines_Factor_Positive", "\"ConversionFactorToBase\" > 0");
            t.HasCheckConstraint("CK_SalesInvoiceLines_UnitCode_NotEmpty", "char_length(\"UnitCode\") > 0");
            t.HasCheckConstraint("CK_SalesInvoiceLines_BaseQty_Arithmetic", "\"Qty\" * \"ConversionFactorToBase\" = \"BaseQty\"");
            t.HasCheckConstraint("CK_SalesInvoiceLines_Mrp_Positive", "\"Mrp\" IS NULL OR \"Mrp\" > 0");
            t.HasCheckConstraint("CK_SalesInvoiceLines_MrpCheckUnitPrice_HasMrp", "\"MrpCheckUnitPrice\" IS NULL OR \"Mrp\" IS NOT NULL");
            t.HasCheckConstraint("CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason", "NOT \"AboveMrp\" OR (\"Mrp\" IS NOT NULL AND \"AboveMrpReason\" IS NOT NULL)");
            t.HasCheckConstraint("CK_SalesInvoiceLines_AboveMrpReason_NeedsFlag", "\"AboveMrpReason\" IS NULL OR \"AboveMrp\"");
            t.HasCheckConstraint("CK_SalesInvoiceLines_PriceSource_Valid", "\"PriceSource\" IS NULL OR \"PriceSource\" IN ('List', 'Mrp', 'Manual')");
            t.HasCheckConstraint("CK_SalesInvoiceLines_PriceLevel_Valid", PrintCheck.In<PriceLevel>("PriceLevel", nullable: true));
            t.HasCheckConstraint("CK_SalesInvoiceLines_PriceScope_Valid", PrintCheck.In<PriceScope>("PriceScope", nullable: true));
            t.HasCheckConstraint("CK_SalesInvoiceLines_PriceLevel_PairsScope", "(\"PriceLevel\" IS NULL) = (\"PriceScope\" IS NULL)");
            t.HasCheckConstraint("CK_SalesInvoiceLines_PriceScope_IsList", "\"PriceScope\" IS NULL OR (\"PriceSource\" = 'List' AND \"ListUnitPrice\" IS NOT NULL)");
            t.HasCheckConstraint("CK_SalesInvoiceLines_Override_HasList", "NOT \"PriceOverridden\" OR \"ListUnitPrice\" IS NOT NULL");
            t.HasCheckConstraint("CK_SalesInvoiceLines_Price_MatchesList", "\"PriceOverridden\" OR \"ListUnitPrice\" IS NULL OR \"UnitPrice\" = \"ListUnitPrice\"");
            t.HasCheckConstraint("CK_SalesInvoiceLines_OfferAmounts_NonNegative", OfferCheck.LineAmounts);
            t.HasCheckConstraint("CK_SalesInvoiceLines_Discounts_WithinGross", OfferCheck.LineWithinGross);
            t.HasCheckConstraint("CK_SalesInvoiceLines_Offer_Snapshot", OfferCheck.LineSnapshot);
            t.HasCheckConstraint("CK_SalesInvoiceLines_Discount_WithinGross", "\"Discount\" >= 0 AND \"Discount\" <= \"Qty\" * \"UnitPrice\"");
        });

        foreach (var money in new[] { nameof(SalesInvoiceLine.UnitPrice), nameof(SalesInvoiceLine.Discount), nameof(SalesInvoiceLine.TaxableValue), nameof(SalesInvoiceLine.TaxAmount), nameof(SalesInvoiceLine.LineTotal), nameof(SalesInvoiceLine.CostOfGoodsSold) })
        {
            builder.Property(money).HasColumnType("numeric(18,4)");
        }

        builder.HasOne(l => l.SalesInvoice).WithMany(i => i.Lines).HasForeignKey(l => l.SalesInvoiceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        // (ProductId, ProductUnitId) -> ProductUnits (ProductId, Id) via AK_ProductUnits_ProductId_Id: same-product guaranteed by the DB.
        builder.HasOne(l => l.ProductUnit).WithMany()
            .HasForeignKey(l => new { l.ProductId, l.ProductUnitId })
            .HasPrincipalKey(u => new { u.ProductId, u.Id })
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(l => l.Unit).WithMany().HasForeignKey(l => l.UnitId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(l => l.Tax).WithMany().HasForeignKey(l => l.TaxId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class SalesInvoiceLineBatchConsumptionConfiguration : IEntityTypeConfiguration<SalesInvoiceLineBatchConsumption>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLineBatchConsumption> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.QtyBaseUnits).HasColumnType("numeric(18,3)");
        builder.Property(c => c.ReturnedQtyBaseUnits).HasColumnType("numeric(18,3)");
        builder.ToTable(t => t.HasCheckConstraint("CK_SalesConsumption_ReturnedWithinConsumed", "\"ReturnedQtyBaseUnits\" >= 0 AND \"ReturnedQtyBaseUnits\" <= \"QtyBaseUnits\""));
        builder.Property(c => c.UnitCost).HasColumnType("numeric(18,6)");

        builder.HasOne(c => c.SalesInvoiceLine).WithMany(l => l.BatchConsumptions).HasForeignKey(c => c.SalesInvoiceLineId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(c => c.PurchaseBatch).WithMany().HasForeignKey(c => c.PurchaseBatchId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => c.PurchaseBatchId);
    }
}

public class SalesInvoiceLineTaxConfiguration : IEntityTypeConfiguration<SalesInvoiceLineTax>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLineTax> builder)
    {
        LineTaxMapping.Apply(builder, "SalesInvoiceLineTaxes", "SalesInvoiceLineId");
        builder.HasOne(r => r.Line).WithMany(l => l.Taxes).HasForeignKey(r => r.SalesInvoiceLineId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_SalesInvoiceLineTaxes_SalesInvoiceLines");
    }
}

public class SalesReturnLineTaxConfiguration : IEntityTypeConfiguration<SalesReturnLineTax>
{
    public void Configure(EntityTypeBuilder<SalesReturnLineTax> builder)
    {
        LineTaxMapping.Apply(builder, "SalesReturnLineTaxes", "SalesReturnLineId");
        builder.HasOne(r => r.Line).WithMany(l => l.Taxes).HasForeignKey(r => r.SalesReturnLineId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("FK_SalesReturnLineTaxes_SalesReturnLines");
    }
}

public class UpiPaymentAttemptConfiguration : IEntityTypeConfiguration<UpiPaymentAttempt>
{
    public void Configure(EntityTypeBuilder<UpiPaymentAttempt> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Provider).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(a => a.Amount).HasColumnType("numeric(18,2)");
        builder.Property(a => a.PayeeVpa).HasMaxLength(255);
        builder.Property(a => a.PayeeName).HasMaxLength(100);
        builder.Property(a => a.ProviderQrId).HasMaxLength(64);
        builder.Property(a => a.QrImageUrl).HasMaxLength(500);
        builder.Property(a => a.QrPayload).HasMaxLength(1000);
        builder.Property(a => a.CheckFailures).HasDefaultValue(0);
        builder.Property(a => a.LastCheckError).HasMaxLength(500);
        builder.Property(a => a.CloseReason).HasMaxLength(30);

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_UpiPaymentAttempts_Amount_Positive", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_UpiPaymentAttempts_Confirmed", "(\"Status\" = 'Confirmed') = (\"ConfirmedSalesPaymentId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_UpiPaymentAttempts_Closed", "(\"Status\" IN ('Cancelled', 'Expired')) = (\"ClosedAt\" IS NOT NULL)");
            // Payment gateway: manual QRs carry the payee snapshot; gateway QRs carry a connection instead.
            t.HasCheckConstraint("CK_UpiPaymentAttempts_Payee", "\"Provider\" <> 'Manual' OR (\"PayeeVpa\" IS NOT NULL AND \"PayeeName\" IS NOT NULL)");
            t.HasCheckConstraint("CK_UpiPaymentAttempts_Connection", "(\"Provider\" = 'Manual') = (\"ConnectionId\" IS NULL)");
        });

        // UPI-D8: at most one Pending attempt per sale.
        builder.HasIndex(a => a.SalesInvoiceId, "IX_UpiPaymentAttempts_SalesInvoiceId_Pending").IsUnique().HasFilter("\"Status\" = 'Pending'");
        builder.HasIndex(a => a.ConfirmedSalesPaymentId).IsUnique();
        builder.HasAlternateKey(a => new { a.CompanyId, a.Id });
        builder.HasIndex(a => new { a.ConnectionId, a.ProviderQrId }, "IX_UpiPaymentAttempts_ConnectionId_ProviderQrId").IsUnique().HasFilter("\"ProviderQrId\" IS NOT NULL");
        builder.HasIndex(a => a.NextCheckAt, "IX_UpiPaymentAttempts_NextCheckAt_Gateway").HasFilter("\"Status\" = 'Pending' AND \"Provider\" <> 'Manual'");
        builder.HasIndex(a => new { a.CompanyId, a.SalesInvoiceId, a.CreatedAt }, "IX_UpiPaymentAttempts_CompanyId_SalesInvoiceId_CreatedAt");
        builder.HasIndex(a => new { a.CompanyId, a.AccountId }, "IX_UpiPaymentAttempts_CompanyId_AccountId");

        // Same-company composite FKs, navigation-less (the invoice is branch-filtered; attempts carry no BranchId).
        builder.HasOne<SalesInvoice>().WithMany().HasForeignKey(a => new { a.CompanyId, a.SalesInvoiceId })
            .HasPrincipalKey(i => new { i.CompanyId, i.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_UpiPaymentAttempts_SalesInvoices_CompanyId_SalesInvoiceId");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(a => new { a.CompanyId, a.AccountId })
            .HasPrincipalKey(f => new { f.CompanyId, f.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_UpiPaymentAttempts_FinancialAccounts_CompanyId_AccountId");
        builder.HasOne<PaymentGatewayConnection>().WithMany().HasForeignKey(a => new { a.CompanyId, a.ConnectionId })
            .HasPrincipalKey(c => new { c.CompanyId, c.Id }).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_UpiPaymentAttempts_PaymentGatewayConnections_ConnectionId");
        builder.HasOne<SalesPayment>().WithMany().HasForeignKey(a => a.ConfirmedSalesPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ConfirmedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.ClosedByUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}

public class PaymentReferenceClaimConfiguration : IEntityTypeConfiguration<PaymentReferenceClaim>
{
    public void Configure(EntityTypeBuilder<PaymentReferenceClaim> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Reference).HasMaxLength(50).IsRequired();

        // UPI-D28: a claim is released together with the reversal entry that released it, never half.
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PaymentReferenceClaims_Released", "(\"ReleasedAt\" IS NULL) = (\"ReleasedBySalesPaymentId\" IS NULL)");
            // Payment gateway: a claim is owned by exactly one of a payment entry or a gateway payment.
            t.HasCheckConstraint("CK_PaymentReferenceClaims_Owner", "num_nonnulls(\"SalesPaymentId\", \"GatewayPaymentId\") = 1");
        });

        // UPI-D3/D13: one active claim per (company, method, reference); a released claim frees the reference.
        builder.HasIndex(c => new { c.CompanyId, c.PaymentMethod, c.Reference }, "IX_PaymentReferenceClaims_Active")
            .IsUnique().HasFilter("\"ReleasedAt\" IS NULL");
        builder.HasIndex(c => c.SalesPaymentId).IsUnique();
        builder.HasIndex(c => c.ReleasedBySalesPaymentId);
        builder.HasIndex(c => c.GatewayPaymentId).IsUnique();

        builder.HasOne<SalesPayment>().WithMany().HasForeignKey(c => c.SalesPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GatewayPayment>().WithMany().HasForeignKey(c => c.GatewayPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalesPayment>().WithMany().HasForeignKey(c => c.ReleasedBySalesPaymentId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
    }
}
