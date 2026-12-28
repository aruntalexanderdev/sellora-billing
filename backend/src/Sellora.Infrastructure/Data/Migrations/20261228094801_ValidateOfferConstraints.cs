using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ValidateOfferConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // AddOffers added these NOT VALID. VALIDATE CONSTRAINT takes SHARE UPDATE EXCLUSIVE only (sales continue) and cannot fail: every older row has no offer. Idempotent.
            migrationBuilder.Sql("""
                ALTER TABLE "SalesInvoices" VALIDATE CONSTRAINT "CK_SalesInvoices_BillOffer_Snapshot";
                ALTER TABLE "SalesInvoices" VALIDATE CONSTRAINT "FK_SalesInvoices_Offers_CompanyId_BillOfferId";
                ALTER TABLE "SalesInvoiceLines" VALIDATE CONSTRAINT "CK_SalesInvoiceLines_OfferAmounts_NonNegative";
                ALTER TABLE "SalesInvoiceLines" VALIDATE CONSTRAINT "CK_SalesInvoiceLines_Discounts_WithinGross";
                ALTER TABLE "SalesInvoiceLines" VALIDATE CONSTRAINT "CK_SalesInvoiceLines_Offer_Snapshot";
                ALTER TABLE "SalesInvoiceLines" VALIDATE CONSTRAINT "FK_SalesInvoiceLines_Offers_OfferId";
                """);

            // Partial and empty at this point, but building one still reads its table and blocks writes meanwhile. IF NOT EXISTS lets a runbook pre-create them CONCURRENTLY;
            // a failed CONCURRENTLY build leaves an INVALID index of the same name, which is refused.
            migrationBuilder.Sql("""
                DO $g$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
                               WHERE c.relname IN ('IX_SalesInvoices_CompanyId_BillOfferId', 'IX_SalesInvoiceLines_OfferId') AND NOT i.indisvalid) THEN
                        RAISE EXCEPTION 'ValidateOfferConstraints: an INVALID offer index exists (failed CREATE INDEX CONCURRENTLY). DROP INDEX it and re-run the migration.';
                    END IF;
                END $g$;
                CREATE INDEX IF NOT EXISTS "IX_SalesInvoices_CompanyId_BillOfferId" ON "SalesInvoices" ("CompanyId", "BillOfferId") WHERE "BillOfferId" IS NOT NULL;
                CREATE INDEX IF NOT EXISTS "IX_SalesInvoiceLines_OfferId" ON "SalesInvoiceLines" ("OfferId") WHERE "OfferId" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A validated constraint cannot be made "not validated" and stays correct; AddOffers.Down drops it.
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_SalesInvoices_CompanyId_BillOfferId";
                DROP INDEX IF EXISTS "IX_SalesInvoiceLines_OfferId";
                """);
        }
    }
}
