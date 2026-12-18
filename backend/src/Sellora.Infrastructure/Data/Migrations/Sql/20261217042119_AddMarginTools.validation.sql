-- R3c margin tools validation (run by the release engineer after applying AddMarginTools). NOT executed by the migration. Every query must return 0 rows
-- unless stated. The migration adds new tables and three nullable columns on SellingPrices, rewrites no table, drops nothing and writes only the
-- PurchaseChargeTypes seed. There is no purchase backfill (E11): old purchases keep PurchaseOrders.BillCharges and get no charge rows.
-- Run the queries right after the migration, before the new build writes any charge, adjustment, price run or price (the "empty" checks below).

-- Tables and columns exist (expect 0 rows).
SELECT 'missing-table' AS chk, x.t FROM (VALUES ('PurchaseChargeTypes'),('PurchaseCharges'),('PurchaseChargeAllocations'),('PurchaseCostAdjustments'),('PurchaseCostAdjustmentLines'),('CostVariances'),('MarkupRules'),('PriceChangeBatches'),('PriceChangeBatchLines')) AS x(t)
WHERE NOT EXISTS (SELECT 1 FROM information_schema.tables i WHERE i.table_schema = current_schema() AND i.table_name = x.t);
SELECT 'missing-column' AS chk, x.c FROM (VALUES ('ChangeSource'),('PriceChangeBatchId'),('ClosedByUserId')) AS x(c)
WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns i WHERE i.table_schema = current_schema() AND i.table_name = 'SellingPrices' AND i.column_name = x.c);

-- The three new SellingPrices columns are NULL on every existing row (NULL ChangeSource = a manual price from before R3c).
SELECT "Id" FROM "SellingPrices" WHERE "ChangeSource" IS NOT NULL OR "PriceChangeBatchId" IS NOT NULL OR "ClosedByUserId" IS NOT NULL;

-- Every company has exactly the 4 charge types, and Other is the only system type.
SELECT c."Id" FROM "Companies" c LEFT JOIN "PurchaseChargeTypes" t ON t."CompanyId" = c."Id" GROUP BY c."Id" HAVING COUNT(t."Id") <> 4;
SELECT "Id" FROM "PurchaseChargeTypes" WHERE ("Code" = 'Other') <> "IsSystem" OR NOT "IsActive";
SELECT c."Id" FROM "Companies" c WHERE (SELECT COUNT(*) FROM "PurchaseChargeTypes" t WHERE t."CompanyId" = c."Id" AND t."Code" IN ('Freight','LoadingUnloading','Packing','Other')) <> 4;

-- Every other new table is empty right after the migration.
SELECT 'not-empty' AS chk, 'PurchaseCharges' AS t, COUNT(*) FROM "PurchaseCharges" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'PurchaseChargeAllocations', COUNT(*) FROM "PurchaseChargeAllocations" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'PurchaseCostAdjustments', COUNT(*) FROM "PurchaseCostAdjustments" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'PurchaseCostAdjustmentLines', COUNT(*) FROM "PurchaseCostAdjustmentLines" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'CostVariances', COUNT(*) FROM "CostVariances" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'MarkupRules', COUNT(*) FROM "MarkupRules" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'PriceChangeBatches', COUNT(*) FROM "PriceChangeBatches" HAVING COUNT(*) > 0
UNION ALL SELECT 'not-empty', 'PriceChangeBatchLines', COUNT(*) FROM "PriceChangeBatchLines" HAVING COUNT(*) > 0;

-- Indexes and checks exist (expect 0 missing).
SELECT x.n AS missing_index FROM (VALUES ('IX_CostVariances_CompanyId_BranchId_OccurredAt'),('IX_CostVariances_SourceType_SourceId'),('IX_PurchaseCharges_PurchaseOrderId'),('UX_PurchaseChargeTypes_CompanyId_Code'),('UX_PurchaseChargeAllocations_Charge_Line'),('UX_PurchaseCostAdjustments_CompanyId_AdjustmentNo'),('UX_PurchaseCostAdjustments_ReversesAdjustmentId'),('IX_PurchaseCostAdjustmentLines_PurchaseBatchId'),('UX_MarkupRules_ActiveKey'),('IX_PriceChangeBatches_CompanyId_CreatedAt'),('UX_PriceChangeBatchLines_Batch_ProductUnit'),('IX_PriceChangeBatchLines_BatchId_Status'),('IX_SellingPrices_EffectiveFrom'),('IX_SellingPrices_EffectiveTo'),('IX_SellingPrices_PriceChangeBatchId')) AS x(n) WHERE NOT EXISTS (SELECT 1 FROM pg_indexes i WHERE i.schemaname = current_schema() AND i.indexname = x.n);
SELECT x.n AS missing_check FROM (VALUES ('CK_SellingPrices_ChangeSource_Valid'),('CK_PurchaseCharges_AllocationBasis_Valid'),('CK_PurchaseCharges_Amount_NonNegative'),('CK_PurchaseCostAdjustments_Kind_Valid'),('CK_PurchaseCostAdjustments_Kind_Reverses'),('CK_PurchaseCostAdjustments_Total_Split'),('CK_PurchaseCostAdjustmentLines_BaseQty_NonNegative'),('CK_CostVariances_SourceType_Valid'),('CK_MarkupRules_MarkupPercent_Range'),('CK_MarkupRules_PriceLevel_Valid'),('CK_MarkupRules_CostBasis_Valid'),('CK_MarkupRules_RoundingMode_Valid'),('CK_MarkupRules_RoundingDirection_Valid'),('CK_PriceChangeBatches_Status_Valid'),('CK_PriceChangeBatches_Method_Valid'),('CK_PriceChangeBatches_PriceLevel_Valid'),('CK_PriceChangeBatches_Counts_NonNegative'),('CK_PriceChangeBatchLines_Status_Valid')) AS x(n) WHERE NOT EXISTS (SELECT 1 FROM pg_constraint k WHERE k.conname = x.n AND k.contype = 'c');
-- UX_MarkupRules_ActiveKey must be NULLS NOT DISTINCT (AC-4). Expect 0 rows; a row means the index treats NULL subcategory / level as distinct.
SELECT i.indexname FROM pg_indexes i WHERE i.indexname = 'UX_MarkupRules_ActiveKey' AND i.indexdef NOT LIKE '%NULLS NOT DISTINCT%';

-- Integrity proofs. Trivially 0 right after the migration; rerun them any time (the constraints enforce them, this proves the data).
-- Adjustment: total = capitalised + variance, a reversal names its original and only a reversal does, reversed at most once.
SELECT "Id" FROM "PurchaseCostAdjustments" WHERE "TotalAmount" <> "CapitalisedAmount" + "VarianceAmount" OR ("Kind" = 'Reversal') <> ("ReversesAdjustmentId" IS NOT NULL);
SELECT "ReversesAdjustmentId" FROM "PurchaseCostAdjustments" WHERE "ReversesAdjustmentId" IS NOT NULL GROUP BY 1 HAVING COUNT(*) > 1;
-- A negative charge belongs to a reversal document; a charge entered at create has no adjustment.
SELECT c."Id" FROM "PurchaseCharges" c LEFT JOIN "PurchaseCostAdjustments" a ON a."Id" = c."CostAdjustmentId" WHERE c."Amount" < 0 AND a."Kind" IS DISTINCT FROM 'Reversal';
-- A charge's allocations add up to its amount (service rule, not a constraint).
SELECT c."Id" FROM "PurchaseCharges" c JOIN "PurchaseChargeAllocations" a ON a."PurchaseChargeId" = c."Id" GROUP BY c."Id", c."Amount" HAVING SUM(a."Amount") <> c."Amount";
-- Allocations point at lines of the charge's own purchase.
SELECT a."Id" FROM "PurchaseChargeAllocations" a JOIN "PurchaseCharges" c ON c."Id" = a."PurchaseChargeId" JOIN "PurchaseOrderLines" l ON l."Id" = a."PurchaseOrderLineId" WHERE l."PurchaseOrderId" <> c."PurchaseOrderId";
-- Only one active markup rule per key, NULLs equal (the index enforces it).
SELECT "CompanyId", "CategoryId", "SubcategoryId", "PriceLevel" FROM "MarkupRules" WHERE "IsActive" GROUP BY 1, 2, 3, 4 HAVING COUNT(*) > 1;
-- One open price per unit and level still holds (R3b indexes untouched).
SELECT "ProductUnitId", "PriceLevel" FROM "SellingPrices" WHERE "EffectiveTo" IS NULL AND "BranchId" IS NULL GROUP BY 1, 2 HAVING COUNT(*) > 1;

-- Row counts of SellingPrices, PurchaseOrders, PurchaseOrderLines and PurchaseBatches must equal the pre-migration counts. Run the same query before and after:
--   SELECT (SELECT COUNT(*) FROM "SellingPrices") sp, (SELECT COUNT(*) FROM "PurchaseOrders") po, (SELECT COUNT(*) FROM "PurchaseOrderLines") pol, (SELECT COUNT(*) FROM "PurchaseBatches") pb;

-- Batch costs are untouched by the migration: the total of PurchaseBatches.UnitCost per company is unchanged. Two steps (valid only until the first landed-cost adjustment is posted).
--   STEP 1, BEFORE the migration (creates a scratch table; remove it by hand once step 2 is clean):
--     CREATE TABLE r3c_batch_cost_capture AS SELECT "CompanyId", SUM("UnitCost") AS unit_cost_sum, COUNT(*) AS batches FROM "PurchaseBatches" GROUP BY "CompanyId";
--   STEP 2, AFTER the migration (expect 0 rows):
--     SELECT COALESCE(c."CompanyId", b."CompanyId") AS "CompanyId", c.unit_cost_sum AS before_sum, b.unit_cost_sum AS after_sum
--     FROM r3c_batch_cost_capture c
--     FULL JOIN (SELECT "CompanyId", SUM("UnitCost") AS unit_cost_sum, COUNT(*) AS batches FROM "PurchaseBatches" GROUP BY "CompanyId") b ON b."CompanyId" = c."CompanyId"
--     WHERE c."CompanyId" IS NULL OR b."CompanyId" IS NULL OR c.unit_cost_sum <> b.unit_cost_sum OR c.batches <> b.batches;
--   CLEANUP (by hand, in the SQL tool, once step 2 is clean): remove the scratch table r3c_batch_cost_capture.

-- Rerun the stock reconciliation SQL from the stock-ledger-invariants skill (untouched by this migration).
