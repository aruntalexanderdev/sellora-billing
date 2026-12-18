-- R3b price levels validation (run by the release engineer after applying AddPriceLevels). NOT executed by the migration. Every query must return 0 rows
-- unless stated. The migration adds nullable/defaulted columns and new tables and seeds PriceLevels; every existing price becomes a company Retail price.
-- Pre-check (the migration itself raises when either returns rows; run them before to see which rows):
--   SELECT "ProductUnitId" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL GROUP BY 1 HAVING COUNT(*) > 1;
--   SELECT "Id" FROM "SellingPrices" WHERE "Price" < 0;

-- Columns exist.
SELECT 'missing-column' AS chk, x.t, x.c FROM (VALUES ('SellingPrices','PriceLevel'),('SellingPrices','BranchId'),('Customers','DefaultPriceLevel'),('SalesInvoices','PriceLevel'),('SalesInvoiceLines','PriceLevel'),('SalesInvoiceLines','PriceScope'),('PrintSettings','ShowPriceLevel'),('PriceLevels','CompanyId'),('PriceLevels','Code'),('PriceLevels','Name'),('PriceLevels','SortOrder'),('ProductBranchSettings','ReorderLevel')) AS x(t, c) WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns k WHERE k.table_schema = current_schema() AND k.table_name = x.t AND k.column_name = x.c);

-- Existing prices are all company Retail prices (OQ11).
SELECT "Id" FROM "SellingPrices" WHERE "PriceLevel" <> 'Retail' OR "BranchId" IS NOT NULL;
-- Existing customers are all Retail.
SELECT "Id" FROM "Customers" WHERE "DefaultPriceLevel" <> 'Retail';
-- Every company has exactly the 3 level labels.
SELECT c."Id" FROM "Companies" c LEFT JOIN "PriceLevels" l ON l."CompanyId" = c."Id" GROUP BY c."Id" HAVING COUNT(l."Code") <> 3;
-- No branch settings right after the release.
SELECT "Id" FROM "ProductBranchSettings";
-- Print flag stays "inherit".
SELECT "Id" FROM "PrintSettings" WHERE "ShowPriceLevel" IS NOT NULL;
-- Existing invoices and lines keep NULL level and scope (DQ7). Run these two ONLY straight after the migration, before the new build writes invoices:
--   SELECT "Id" FROM "SalesInvoices" WHERE "PriceLevel" IS NOT NULL;
--   SELECT "Id" FROM "SalesInvoiceLines" WHERE "PriceLevel" IS NOT NULL OR "PriceScope" IS NOT NULL;

-- One open price per unit and level, for the company and per branch (the unique indexes enforce it; this proves the data).
SELECT "ProductUnitId", "PriceLevel" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL AND "BranchId" IS NULL GROUP BY 1, 2 HAVING COUNT(*) > 1;
SELECT "ProductUnitId", "PriceLevel", "BranchId" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL AND "BranchId" IS NOT NULL GROUP BY 1, 2, 3 HAVING COUNT(*) > 1;
-- A branch price points at a branch of the unit's company (the DB has only a simple FK, DQ3). Trivially 0 until branch prices exist.
SELECT sp."Id" FROM "SellingPrices" sp JOIN "ProductUnits" pu ON pu."Id" = sp."ProductUnitId" JOIN "Branches" b ON b."Id" = sp."BranchId" WHERE b."CompanyId" <> pu."CompanyId";

-- Indexes and checks exist (expect 0 missing).
SELECT x.n AS missing_index FROM (VALUES ('UX_SellingPrices_Open_Company'),('UX_SellingPrices_Open_Branch'),('IX_SellingPrices_BranchId'),('IX_SellingPrices_ProductUnitId_EffectiveFrom'),('UX_ProductBranchSettings_Company_Product_Branch'),('IX_ProductBranchSettings_CompanyId_BranchId'),('PK_PriceLevels')) AS x(n) WHERE NOT EXISTS (SELECT 1 FROM pg_indexes i WHERE i.schemaname = current_schema() AND i.indexname = x.n);
SELECT x.n AS missing_check FROM (VALUES ('CK_SellingPrices_PriceLevel_Valid'),('CK_SellingPrices_Price_NonNegative'),('CK_Customers_DefaultPriceLevel_Valid'),('CK_Customers_WalkIn_Retail'),('CK_SalesInvoices_PriceLevel_Valid'),('CK_SalesInvoiceLines_PriceLevel_Valid'),('CK_SalesInvoiceLines_PriceScope_Valid'),('CK_SalesInvoiceLines_PriceLevel_PairsScope'),('CK_SalesInvoiceLines_PriceScope_IsList'),('CK_PriceLevels_Code_Valid'),('CK_ProductBranchSettings_ReorderLevel_NonNegative')) AS x(n) WHERE NOT EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conname = x.n);

-- Row counts of SellingPrices, Customers, SalesInvoices and SalesInvoiceLines must equal the pre-migration counts. Run the same query before and after:
--   SELECT (SELECT COUNT(*) FROM "SellingPrices") sp, (SELECT COUNT(*) FROM "Customers") cu, (SELECT COUNT(*) FROM "SalesInvoices") si, (SELECT COUNT(*) FROM "SalesInvoiceLines") sl;

-- AC-20: the open company Retail price of every unit equals the price before the migration. Two steps.
--   STEP 1, BEFORE the migration (creates a scratch table; remove it by hand once step 2 is clean):
--     CREATE TABLE r3b_price_capture AS SELECT "ProductUnitId", "Price" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL;
--   STEP 2, AFTER the migration (expect 0 rows):
--     SELECT COALESCE(c."ProductUnitId", s."ProductUnitId") AS "ProductUnitId", c."Price" AS price_before, s."Price" AS price_after
--     FROM r3b_price_capture c
--     FULL JOIN "SellingPrices" s ON s."ProductUnitId" = c."ProductUnitId" AND s."EffectiveTo" IS NULL AND s."BranchId" IS NULL AND s."PriceLevel" = 'Retail'
--     WHERE c."ProductUnitId" IS NULL OR s."ProductUnitId" IS NULL OR c."Price" <> s."Price";

-- Rerun the stock reconciliation SQL from the stock-ledger-invariants skill (untouched by this migration).
