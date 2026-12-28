using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;

namespace Sellora.Infrastructure.Data;

public class SelloraDbContext(DbContextOptions<SelloraDbContext> options, ICompanyContext companyContext, IBranchContext branchContext) : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>The company this context instance operates in. Query filters and SaveChanges stamping read it.</summary>
    public ICompanyContext CompanyContext { get; } = companyContext;

    /// <summary>The branch scope of this context instance (Phase 2). Services resolve the working branch from it; the "Branch" query filter (Phase 5, D6) narrows branch documents to its allowed set.</summary>
    public IBranchContext BranchContext { get; } = branchContext;

    // Referenced by the query filters as an instance member: EF parameterises it per context instance. No company uses
    // Guid.Empty (CK_Companies_Id_NotEmpty), so with no company context every filtered query returns no rows.
    private Guid CurrentCompanyId => CompanyContext.CompanyId ?? Guid.Empty;

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<UserCompanyMembership> UserCompanyMemberships => Set<UserCompanyMembership>();
    // Parameter of the "Branch" filter (D6): null = every branch. A private instance member, like CurrentCompanyId, so EF
    // parameterises it per query execution. The BranchContext default (never set) is an empty set = fail closed.
    private Guid[]? CurrentReadBranchIds => BranchContext.ReadBranchIds?.ToArray();
    private bool CurrentIsAllBranchMember => BranchContext.AllowedBranchIds == null;

    public DbSet<UserRoleAssignment> UserRoleAssignments => Set<UserRoleAssignment>();
    public DbSet<UserBranchAssignment> UserBranchAssignments => Set<UserBranchAssignment>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationAudience> NotificationAudiences => Set<NotificationAudience>();
    public DbSet<NotificationRead> NotificationReads => Set<NotificationRead>();
    public DbSet<NotificationReadState> NotificationReadStates => Set<NotificationReadState>();
    public DbSet<UserDashboardLayout> UserDashboardLayouts => Set<UserDashboardLayout>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<AnnouncementTarget> AnnouncementTargets => Set<AnnouncementTarget>();

    // Phase 6: governance tables are company-owned (filtered); platform tables are not (no company context in a platform session).
    public DbSet<CompanyGovernanceMember> CompanyGovernanceMembers => Set<CompanyGovernanceMember>();
    public DbSet<GovernancePermission> GovernancePermissions => Set<GovernancePermission>();
    public DbSet<GovernanceMemberPermission> GovernanceMemberPermissions => Set<GovernanceMemberPermission>();
    public DbSet<PlatformAdministrator> PlatformAdministrators => Set<PlatformAdministrator>();
    public DbSet<MaintenanceJobRun> MaintenanceJobRuns => Set<MaintenanceJobRun>();
    public DbSet<PlatformAuditEvent> PlatformAuditEvents => Set<PlatformAuditEvent>();
    public DbSet<CompanyFeature> CompanyFeatures => Set<CompanyFeature>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<StockLocation> StockLocations => Set<StockLocation>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();

    // AI assist: connections are platform-level (no company filter); settings and counters are company-owned (filtered above by ICompanyOwned).
    public DbSet<AiProviderConnection> AiProviderConnections => Set<AiProviderConnection>();
    public DbSet<CompanyAiSettings> CompanyAiSettings => Set<CompanyAiSettings>();
    public DbSet<AiUsageCounter> AiUsageCounters => Set<AiUsageCounter>();

    /// <summary>ASP.NET Core Data Protection key ring (D15). Not company-owned (no ICompanyOwned, so no filter and no ownership stamping); key rows are never deleted.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Tax> Taxes => Set<Tax>();
    public DbSet<TaxComponent> TaxComponents => Set<TaxComponent>();
    public DbSet<TaxProfile> TaxProfiles => Set<TaxProfile>();
    public DbSet<TaxProfileVersion> TaxProfileVersions => Set<TaxProfileVersion>();
    public DbSet<TaxProfileVersionComponent> TaxProfileVersionComponents => Set<TaxProfileVersionComponent>();
    public DbSet<TaxAssignment> TaxAssignments => Set<TaxAssignment>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<State> States => Set<State>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<BusinessSettings> BusinessSettings => Set<BusinessSettings>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductUnit> ProductUnits => Set<ProductUnit>();

    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<PurchasePayment> PurchasePayments => Set<PurchasePayment>();
    public DbSet<SalesPayment> SalesPayments => Set<SalesPayment>();
    public DbSet<UpiPaymentAttempt> UpiPaymentAttempts => Set<UpiPaymentAttempt>();
    public DbSet<PaymentReferenceClaim> PaymentReferenceClaims => Set<PaymentReferenceClaim>();
    // Payment gateway: the catalog is platform-level (no company filter); the rest are ICompanyOwned (filtered and stamped automatically).
    public DbSet<PaymentGatewayCatalogItem> PaymentGatewayCatalogItems => Set<PaymentGatewayCatalogItem>();
    public DbSet<PaymentGatewayConnection> PaymentGatewayConnections => Set<PaymentGatewayConnection>();
    public DbSet<PaymentLink> PaymentLinks => Set<PaymentLink>();
    public DbSet<GatewayPayment> GatewayPayments => Set<GatewayPayment>();
    public DbSet<GatewayRefund> GatewayRefunds => Set<GatewayRefund>();
    public DbSet<GatewayWebhookEvent> GatewayWebhookEvents => Set<GatewayWebhookEvent>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesReturnLine> SalesReturnLines => Set<SalesReturnLine>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<PurchaseReturnLine> PurchaseReturnLines => Set<PurchaseReturnLine>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<ProductSubcategory> ProductSubcategories => Set<ProductSubcategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<FinancialAccount> FinancialAccounts => Set<FinancialAccount>();
    public DbSet<FinancialTransaction> FinancialTransactions => Set<FinancialTransaction>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<PurchaseBatch> PurchaseBatches => Set<PurchaseBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<BatchLocationBalance> BatchLocationBalances => Set<BatchLocationBalance>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferLine> StockTransferLines => Set<StockTransferLine>();
    public DbSet<StockTransferLineBatch> StockTransferLineBatches => Set<StockTransferLineBatch>();
    public DbSet<StockTransferReceipt> StockTransferReceipts => Set<StockTransferReceipt>();
    public DbSet<StockTransferReceiptLine> StockTransferReceiptLines => Set<StockTransferReceiptLine>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<ShipmentVehicle> ShipmentVehicles => Set<ShipmentVehicle>();
    public DbSet<Consignment> Consignments => Set<Consignment>();
    public DbSet<ConsignmentLine> ConsignmentLines => Set<ConsignmentLine>();
    public DbSet<ConsignmentReceipt> ConsignmentReceipts => Set<ConsignmentReceipt>();
    public DbSet<ConsignmentReceiptLine> ConsignmentReceiptLines => Set<ConsignmentReceiptLine>();
    public DbSet<ConsignmentDisposition> ConsignmentDispositions => Set<ConsignmentDisposition>();
    public DbSet<ConsignmentSendBack> ConsignmentSendBacks => Set<ConsignmentSendBack>();
    public DbSet<ConsignmentSendBackLine> ConsignmentSendBackLines => Set<ConsignmentSendBackLine>();
    public DbSet<ConsignmentDispositionLine> ConsignmentDispositionLines => Set<ConsignmentDispositionLine>();
    public DbSet<StockReservation> StockReservations => Set<StockReservation>();
    public DbSet<SellingPrice> SellingPrices => Set<SellingPrice>();
    public DbSet<ProductBranchSetting> ProductBranchSettings => Set<ProductBranchSetting>();
    public DbSet<PriceLevelLabel> PriceLevels => Set<PriceLevelLabel>();

    // R3c margin tools.
    public DbSet<PurchaseChargeType> PurchaseChargeTypes => Set<PurchaseChargeType>();
    public DbSet<PurchaseCharge> PurchaseCharges => Set<PurchaseCharge>();
    public DbSet<PurchaseChargeAllocation> PurchaseChargeAllocations => Set<PurchaseChargeAllocation>();
    public DbSet<PurchaseCostAdjustment> PurchaseCostAdjustments => Set<PurchaseCostAdjustment>();
    public DbSet<PurchaseCostAdjustmentLine> PurchaseCostAdjustmentLines => Set<PurchaseCostAdjustmentLine>();
    public DbSet<CostVariance> CostVariances => Set<CostVariance>();
    public DbSet<MarkupRule> MarkupRules => Set<MarkupRule>();
    public DbSet<PriceChangeBatch> PriceChangeBatches => Set<PriceChangeBatch>();
    public DbSet<PriceChangeBatchLine> PriceChangeBatchLines => Set<PriceChangeBatchLine>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<OfferTarget> OfferTargets => Set<OfferTarget>();
    public DbSet<OfferBranch> OfferBranches => Set<OfferBranch>();
    public DbSet<OfferPriceLevel> OfferPriceLevels => Set<OfferPriceLevel>();

    public DbSet<PrintSettings> PrintSettings => Set<PrintSettings>();
    public DbSet<PrintDocumentTypeSettings> PrintDocumentTypeSettings => Set<PrintDocumentTypeSettings>();
    public DbSet<PrintLogo> PrintLogos => Set<PrintLogo>();
    public DbSet<PrintLog> PrintLogs => Set<PrintLog>();

    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<SalesInvoiceLineTax> SalesInvoiceLineTaxes => Set<SalesInvoiceLineTax>();
    public DbSet<SalesReturnLineTax> SalesReturnLineTaxes => Set<SalesReturnLineTax>();
    public DbSet<PurchaseOrderLineTax> PurchaseOrderLineTaxes => Set<PurchaseOrderLineTax>();
    public DbSet<PurchaseReturnLineTax> PurchaseReturnLineTaxes => Set<PurchaseReturnLineTax>();
    public DbSet<SalesInvoiceLineBatchConsumption> SalesInvoiceLineBatchConsumptions => Set<SalesInvoiceLineBatchConsumption>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SelloraDbContext).Assembly);
        ConfigureSearchIndexes(modelBuilder);
        ConfigureCompanyOwnership(modelBuilder);
        ConfigureCompanyFilters(modelBuilder);
        ConfigureBranchFilters(modelBuilder);
    }

    // Global search (GS-D16): pg_trgm is part of the model (CREATE EXTENSION IF NOT EXISTS, a no-op where ops pre-installed it).
    // The 13 GIN trigram indexes are deliberately NOT in the model (GS-D18 fallback, spike S1): CREATE INDEX CONCURRENTLY cannot run in
    // the DO block of an idempotent EF script, so each index is a Sellora.DbMigrator "transaction: none" script
    // (backend/db/scripts/2026.12.07.0nn__search-trgm-*.sql), checked by backend/db/validation/V__search-trigram-indexes.sql.
    private static void ConfigureSearchIndexes(ModelBuilder modelBuilder) => modelBuilder.HasPostgresExtension("pg_trgm");

    // Named filter "Branch" (BranchQueryFilter.Name), beside "Company". Mandatory-branch headers (Phase 01, FI-D11: the READ scope = active branch unless widened by ?scope=company): Read == null || Allowed.Contains(BranchId).
    // Optional-branch Expenses/FinancialAccounts: NULL BranchId = company-level, always visible. Children (lines, payments) are not
    // filtered here: they reach the company through their header navigation (ASSUMPTION T3, proven by the integration test).
    private void ConfigureBranchFilters(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PurchaseOrder>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId));
        modelBuilder.Entity<PurchaseReturn>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId));
        modelBuilder.Entity<SalesInvoice>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId));
        modelBuilder.Entity<SalesReturn>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId));
        modelBuilder.Entity<StockAdjustment>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId));
        // Phase 9 (D7): a transfer is visible at its creating branch and at either endpoint's effective branch. Children (lines, batches, receipts) are not filtered here.
        modelBuilder.Entity<StockTransfer>().HasQueryFilter(BranchQueryFilter.Name, e => CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId)
            || (e.SourceBranchId != null && CurrentReadBranchIds.Contains(e.SourceBranchId.Value))
            || (e.DestinationBranchId != null && CurrentReadBranchIds.Contains(e.DestinationBranchId.Value)));
        // R5a (BR10): another branch's offer is not visible; company offers are, and the service narrows them to those that apply to the branch.
        modelBuilder.Entity<Offer>().HasQueryFilter(BranchQueryFilter.Name, e => e.BranchId == null || CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId.Value));
        // Phase 04 (FI-D32): a shipment is visible at its source branch only (NULL = company-level source: only all-branch members; the controller adds the company-level permission check, FI-D32 amendment). Destination users never read
        // shipments: they read their consignment through the consignment endpoints, which bypass this filter explicitly.
        modelBuilder.Entity<Shipment>().HasQueryFilter(BranchQueryFilter.Name, e => e.BranchId == null ? CurrentIsAllBranchMember : (CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId.Value)));
        // R1 (D5, owner decision 2026-12-15): company-level expenses and accounts (BranchId NULL) are visible only to all-branch members, as
        // company-level shipments; a member limited to some branches sees only their branches' rows (they cannot pay from company accounts either, FI-D22/D59).
        modelBuilder.Entity<Expense>().HasQueryFilter(BranchQueryFilter.Name, e => e.BranchId == null ? CurrentIsAllBranchMember : (CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId.Value)));
        modelBuilder.Entity<FinancialAccount>().HasQueryFilter(BranchQueryFilter.Name, e => e.BranchId == null ? CurrentIsAllBranchMember : (CurrentReadBranchIds == null || CurrentReadBranchIds.Contains(e.BranchId.Value)));
    }

    // Every ICompanyOwned entity: CompanyId -> Companies (Restrict). Composite same-company FKs and the company-scoped
    // uniques are declared in the per-aggregate configurations.
    private static void ConfigureCompanyOwnership(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ICompanyOwned).IsAssignableFrom(t.ClrType)).ToList())
        {
            modelBuilder.Entity(entityType.ClrType)
                .HasOne(typeof(Company)).WithMany().HasForeignKey(nameof(ICompanyOwned.CompanyId)).OnDelete(DeleteBehavior.Restrict);
        }
    }

    // Named filter "Company" (CompanyQueryFilter.Name) so it can be ignored selectively without disabling other filters.
    private void ConfigureCompanyFilters(ModelBuilder modelBuilder)
    {
        var owned = typeof(SelloraDbContext).GetMethod(nameof(FilterOwned), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ICompanyOwned).IsAssignableFrom(t.ClrType)).ToList())
        {
            owned.MakeGenericMethod(entityType.ClrType).Invoke(this, [modelBuilder]);
        }

        // Children inherit the company through their parent (no CompanyId column of their own).
        modelBuilder.Entity<PurchaseOrderLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.PurchaseOrder.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PurchasePayment>().HasQueryFilter(CompanyQueryFilter.Name, e => e.PurchaseOrder.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PurchaseReturnLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.PurchaseReturn.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesInvoiceLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.SalesInvoice.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesPayment>().HasQueryFilter(CompanyQueryFilter.Name, e => e.SalesInvoice.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesReturnLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.SalesReturn.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesInvoiceLineBatchConsumption>().HasQueryFilter(CompanyQueryFilter.Name, e => e.PurchaseBatch.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SellingPrice>().HasQueryFilter(CompanyQueryFilter.Name, e => e.ProductUnit.CompanyId == CurrentCompanyId);
        // R3c: allocations, adjustment lines and bulk-run lines have no CompanyId; they follow their parent.
        modelBuilder.Entity<PurchaseChargeAllocation>().HasQueryFilter(CompanyQueryFilter.Name, e => e.PurchaseCharge.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PurchaseCostAdjustmentLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Adjustment.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PriceChangeBatchLine>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Batch.CompanyId == CurrentCompanyId);
        // R5a: the parts of an offer follow it.
        modelBuilder.Entity<OfferTarget>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Offer.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OfferBranch>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Offer.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<OfferPriceLevel>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Offer.CompanyId == CurrentCompanyId);
        // Tax profiles (D1): line tax rows reach the company through their line's header, like the lines themselves.
        modelBuilder.Entity<SalesInvoiceLineTax>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Line.SalesInvoice.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<SalesReturnLineTax>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Line.SalesReturn.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PurchaseOrderLineTax>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Line.PurchaseOrder.CompanyId == CurrentCompanyId);
        modelBuilder.Entity<PurchaseReturnLineTax>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Line.PurchaseReturn.CompanyId == CurrentCompanyId);
        // Phase 7: Roles are company-owned (filtered above); a role's permission rows follow their role.
        modelBuilder.Entity<RolePermission>().HasQueryFilter(CompanyQueryFilter.Name, e => e.Role.CompanyId == CurrentCompanyId);
    }

    private void FilterOwned<T>(ModelBuilder modelBuilder) where T : class, ICompanyOwned
    {
        Expression<Func<T, bool>> filter = e => e.CompanyId == CurrentCompanyId;
        modelBuilder.Entity<T>().HasQueryFilter(CompanyQueryFilter.Name, filter);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyCompanyOwnership();
        EnforceAuditAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyCompanyOwnership();
        EnforceAuditAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // AuditEvents and PlatformAuditEvents are append-only (D11, Phase 6 D12): any tracked update or delete is a programming error (500).
    // There is no update/delete API; database triggers enforce the same rule below the application.
    private void EnforceAuditAppendOnly()
    {
        foreach (var entry in ChangeTracker.Entries().Where(e => e.Entity is AuditEvent or PlatformAuditEvent))
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name}s are append-only; they cannot be modified or deleted.");
            }
        }
    }

    // Stamps new company-owned rows with the current company and refuses cross-company writes. Throws are programming
    // errors (500), not validation: services never set CompanyId themselves.
    private void ApplyCompanyOwnership()
    {
        foreach (var entry in ChangeTracker.Entries<ICompanyOwned>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    // Only the platform console's feature switch (GS-D14) writes a company-owned row without a company context; it stamps
                    // CompanyId explicitly. Every other company-owned row still requires the request's company context.
                    if (CompanyContext.CompanyId is null && entry.Entity is CompanyFeature && entry.Entity.CompanyId != Guid.Empty) break;
                    var companyId = CompanyContext.RequireCompanyId();
                    if (entry.Entity.CompanyId == Guid.Empty) entry.Entity.CompanyId = companyId;
                    else if (entry.Entity.CompanyId != companyId)
                    {
                        throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} belongs to a different company than the current context.");
                    }
                    break;
                case EntityState.Modified:
                    var property = entry.Property(nameof(ICompanyOwned.CompanyId));
                    if (property.IsModified && !Equals(property.OriginalValue, property.CurrentValue))
                    {
                        throw new InvalidOperationException($"CompanyId of {entry.Metadata.ClrType.Name} cannot be changed.");
                    }
                    break;
            }
        }
    }
}
