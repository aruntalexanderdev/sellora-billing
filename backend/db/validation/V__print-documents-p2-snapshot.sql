-- sellora:description Print documents P2 snapshot (PD-D27/PD-D40): after the post-deploy backfill no purchase lacks its supplier snapshot and no purchase line lacks its product name
-- sellora:on-violation warn
-- docs/features/print-documents.md, P2 design. Any returned row is a violation. warn (not block): rows locked during the backfill are skipped and are filled by re-running 2026.12.04.003; printing falls back to live masters meanwhile.
-- Output: table and row id only.
--
-- PRE-RELEASE profiling (run by hand BEFORE the release; PD-D34: a foreign-currency purchase with any line lacking OriginalRate prints in base currency at rate 1):
--       SELECT count(DISTINCT o."Id") AS purchases_affected FROM "PurchaseOrders" o JOIN "PurchaseOrderLines" l ON l."PurchaseOrderId" = o."Id"
--       JOIN "BusinessSettings" b ON b."CompanyId" = o."CompanyId" WHERE o."CurrencyId" <> b."BaseCurrencyId" AND l."OriginalRate" IS NULL;
-- INFORMATIONAL, run by hand (they return counts, so they are not part of this gate):
--   * snapshot vs master drift (best effort, expected > 0 once masters were edited after a purchase):
--       SELECT count(*) FROM "PurchaseOrders" o JOIN "Suppliers" s ON s."Id" = o."SupplierId" WHERE o."SupplierName" IS DISTINCT FROM s."Name";
--       SELECT count(*) FROM "PurchaseOrderLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."ProductName" IS DISTINCT FROM p."Name";
--   * row counts must be identical before and after the release (the backfill only UPDATEs):
--       SELECT (SELECT count(*) FROM "PurchaseOrders") AS purchases, (SELECT count(*) FROM "PurchaseOrderLines") AS lines;
-- Schema guard: the check runs only when both snapshot columns exist (AddPrintSnapshotsP2 applied). On an older schema (the migrator integration test's tax-era world) the
--   inner query is never planned, so the file returns no rows instead of failing with 42703. query_to_xml keeps the real query (and its index use) intact.
SELECT x.chk, x.tbl, x."RowId"
FROM XMLTABLE('/table/row' PASSING query_to_xml(
  CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'PurchaseOrders' AND column_name = 'SupplierName')
        AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'PurchaseOrderLines' AND column_name = 'ProductName')
  THEN 'SELECT ''purchase-supplier-name-null'' AS chk, ''PurchaseOrders'' AS tbl, "Id" AS "RowId" FROM "PurchaseOrders" WHERE "SupplierName" IS NULL
UNION ALL
SELECT ''line-product-name-null'', ''PurchaseOrderLines'', "Id" FROM "PurchaseOrderLines" WHERE "ProductName" IS NULL'
  ELSE 'SELECT NULL::text AS chk, NULL::text AS tbl, NULL::uuid AS "RowId" WHERE false' END,
  false, false, '')
  COLUMNS chk text PATH 'chk', tbl text PATH 'tbl', "RowId" uuid PATH 'RowId') AS x;
