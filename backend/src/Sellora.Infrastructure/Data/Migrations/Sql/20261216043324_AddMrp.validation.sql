-- R3a MRP validation (run by the release engineer after applying AddMrp). NOT executed by the migration. Every query must return 0 rows.
-- The migration is additive only: nullable or defaulted columns, no backfill (E9: every MRP stays NULL, every flag false).
SELECT 'missing-column' AS chk, x.t, x.c FROM (VALUES ('ProductUnits','Mrp'),('PurchaseBatches','Mrp'),('PurchaseBatches','MrpUnitFactor'),('PurchaseOrderLines','Mrp'),('SalesInvoiceLines','Mrp'),('SalesInvoiceLines','MrpCheckUnitPrice'),('SalesInvoiceLines','AboveMrp'),('SalesInvoiceLines','AboveMrpReason'),('SalesInvoiceLines','PriceSource'),('SalesReturnLines','Mrp'),('BusinessSettings','BlockSalesAboveMrp'),('PrintSettings','ShowMrp')) AS x(t, c) WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns k WHERE k.table_schema = current_schema() AND k.table_name = x.t AND k.column_name = x.c);
-- Right after the release no MRP data exists yet.
SELECT "Id" FROM "ProductUnits" WHERE "Mrp" IS NOT NULL;
SELECT "Id" FROM "PurchaseBatches" WHERE "Mrp" IS NOT NULL OR "MrpUnitFactor" IS NOT NULL;
SELECT "Id" FROM "PurchaseOrderLines" WHERE "Mrp" IS NOT NULL;
SELECT "Id" FROM "SalesInvoiceLines" WHERE "Mrp" IS NOT NULL OR "MrpCheckUnitPrice" IS NOT NULL OR "AboveMrp" OR "AboveMrpReason" IS NOT NULL OR "PriceSource" IS NOT NULL;
SELECT "Id" FROM "SalesReturnLines" WHERE "Mrp" IS NOT NULL;
SELECT "Id" FROM "BusinessSettings" WHERE "BlockSalesAboveMrp";
SELECT "Id" FROM "PrintSettings" WHERE "ShowMrp" IS NOT NULL;
-- Index and checks exist (expect 0 missing).
SELECT 'missing-index' AS chk WHERE NOT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = current_schema() AND indexname = 'IX_SalesInvoiceLines_AboveMrp' AND indexdef LIKE '%WHERE%')
   OR NOT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = current_schema() AND indexname = 'IX_SalesInvoiceLines_SalesInvoiceId');
SELECT x.n AS missing_check FROM (VALUES ('CK_ProductUnits_Mrp_Positive'),('CK_PurchaseBatches_Mrp_Positive'),('CK_PurchaseBatches_MrpUnitFactor_Positive'),('CK_PurchaseBatches_Mrp_BothOrNeither'),('CK_PurchaseOrderLines_Mrp_Positive'),('CK_SalesInvoiceLines_Mrp_Positive'),('CK_SalesInvoiceLines_MrpCheckUnitPrice_HasMrp'),('CK_SalesInvoiceLines_AboveMrp_NeedsMrpAndReason'),('CK_SalesInvoiceLines_AboveMrpReason_NeedsFlag'),('CK_SalesInvoiceLines_PriceSource_Valid'),('CK_SalesReturnLines_Mrp_Positive')) AS x(n) WHERE NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conname = x.n);
-- Also compare row counts of ProductUnits, PurchaseBatches, PurchaseOrderLines, SalesInvoiceLines, SalesReturnLines before/after (unchanged), and rerun the stock reconciliation SQL from the stock-ledger-invariants skill.
