-- sellora:description Print documents snapshot (PD-D27/PD-D32): after the post-deploy backfill no sales invoice lacks its customer snapshot and no line lacks its product name
-- sellora:on-violation warn
-- docs/features/print-documents.md, PD-D32. Any returned row is a violation. warn (not block): rows locked during the backfill are skipped and are filled by re-running 2026.12.04.001; printing falls back to live masters meanwhile.
-- Output: table and row id only.
--
-- INFORMATIONAL, run by hand (they return counts, so they are not part of this gate):
--   * snapshot vs master drift (best effort, expected > 0 once masters were edited after a sale):
--       SELECT count(*) FROM "SalesInvoices" i JOIN "Customers" c ON c."Id" = i."CustomerId" WHERE i."CustomerName" IS DISTINCT FROM c."Name";
--       SELECT count(*) FROM "SalesInvoiceLines" l JOIN "Products" p ON p."Id" = l."ProductId" WHERE l."ProductName" IS DISTINCT FROM p."Name";
--   * row counts must be identical before and after the release (the backfill only UPDATEs):
--       SELECT (SELECT count(*) FROM "SalesInvoices") AS invoices, (SELECT count(*) FROM "SalesInvoiceLines") AS lines;
-- Schema guard: the check runs only when both snapshot columns exist (AddPrintDocuments applied). On an older schema (the migrator integration test's tax-era world) the
--   inner query is never planned, so the file returns no rows instead of failing with 42703. query_to_xml keeps the real query (and its index use) intact.
SELECT x.chk, x.tbl, x."RowId"
FROM XMLTABLE('/table/row' PASSING query_to_xml(
  CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SalesInvoices' AND column_name = 'CustomerName')
        AND EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SalesInvoiceLines' AND column_name = 'ProductName')
  THEN 'SELECT ''invoice-customer-name-null'' AS chk, ''SalesInvoices'' AS tbl, "Id" AS "RowId" FROM "SalesInvoices" WHERE "CustomerName" IS NULL
UNION ALL
SELECT ''line-product-name-null'', ''SalesInvoiceLines'', "Id" FROM "SalesInvoiceLines" WHERE "ProductName" IS NULL'
  ELSE 'SELECT NULL::text AS chk, NULL::text AS tbl, NULL::uuid AS "RowId" WHERE false' END,
  false, false, '')
  COLUMNS chk text PATH 'chk', tbl text PATH 'tbl', "RowId" uuid PATH 'RowId') AS x;
