-- sellora:description Print documents P3 snapshot (PD-D27/PD-D47): after the post-deploy backfill no stock transfer line and no stock adjustment lacks its product name
-- sellora:on-violation warn
-- docs/features/print-documents.md, P3 design. Any returned row is a violation. warn (not block): rows locked during the backfill are skipped and are filled by re-running 2026.12.04.005; printing falls back to live masters meanwhile.
-- StockTransferLines."HsnCode" is NOT checked: it is legitimately NULL when neither the product nor its subcategory has an HSN. Consignment / send-back lines take name + HSN from StockTransferLines (PD-D47).
-- Output: table and row id only.
-- INFORMATIONAL, run by hand (counts, so not part of this gate):
--   * snapshot vs master drift (expected > 0 once products were renamed after the document):
--       SELECT count(*) FROM "StockTransferLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."ProductName" IS DISTINCT FROM p."Name";
--       SELECT count(*) FROM "StockAdjustments" a JOIN "Products" p ON p."Id" = a."ProductId" WHERE a."ProductName" IS DISTINCT FROM p."Name";
--   * row counts must be identical before and after the release (the backfill only UPDATEs):
--       SELECT (SELECT count(*) FROM "StockTransferLines") AS transfer_lines, (SELECT count(*) FROM "StockAdjustments") AS adjustments;
-- Schema guard: the check runs only when the snapshot columns exist (AddPrintSnapshotsP3 applied). On an older schema the inner query is never planned, so the file returns no rows instead of failing with 42703.
SELECT x.chk, x.tbl, x."RowId"
FROM XMLTABLE('/table/row' PASSING query_to_xml(
  CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'StockTransferLines' AND column_name = 'ProductName')
        AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'StockAdjustments' AND column_name = 'ProductName')
  THEN 'SELECT ''transfer-line-product-name-null'' AS chk, ''StockTransferLines'' AS tbl, "Id" AS "RowId" FROM "StockTransferLines" WHERE "ProductName" IS NULL
UNION ALL
SELECT ''adjustment-product-name-null'', ''StockAdjustments'', "Id" FROM "StockAdjustments" WHERE "ProductName" IS NULL'
  ELSE 'SELECT NULL::text AS chk, NULL::text AS tbl, NULL::uuid AS "RowId" WHERE false' END,
  false, false, '')
  COLUMNS chk text PATH 'chk', tbl text PATH 'tbl', "RowId" uuid PATH 'RowId') AS x;
