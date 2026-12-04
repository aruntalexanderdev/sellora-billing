-- sellora:description Print documents (PD-D27/PD-D29/PD-D32): fill the customer / state / product display snapshot of EXISTING sales invoices and lines from the current masters, in committed batches of 5,000 rows. Only NULL snapshots are touched.
-- sellora:transaction none
-- sellora:timeout 14400
-- docs/features/print-documents.md, PD-D32. Runs AFTER the EF migration AddPrintDocuments (which only adds the nullable columns), in the same release, by name order.
--
-- Purpose: history has no earlier values, so existing invoices get the CURRENT customer name/phone/address/GSTIN/state name and the CURRENT product name. Rows written by the new sales service already carry
--   their snapshot and are never changed. Until a row is filled, the print builder falls back to the live masters (legacy fallback), so a partial run is harmless.
-- Safe to re-run: idempotent and resumable (only "CustomerName" IS NULL / "ProductName" IS NULL rows are selected). Kill it at any point; finished batches stay committed. Rows locked by a concurrent writer
--   are skipped (FOR UPDATE SKIP LOCKED) and picked up by the next run; the final NOTICE shows how many rows are still NULL.
-- Run after deploy of the migration (the migrator does it; a manual run is the same file). Keyset paging on "Id" keeps each batch an index range scan, cost is linear in table size.
-- Expected duration: roughly 1-3 minutes per 1,000,000 rows on a normal instance (invoices and lines are separate loops); lines dominate. Batch size can be lowered for the session:
--   PGOPTIONS="-c sellora.backfill_batch_size=500" psql ...
-- The script is ONE statement (a DO block; COMMIT inside it is legal because it is the top-level statement outside a transaction block), as the migrator requires. The VACUUM ANALYZE follows in
--   the next script (2026.12.04.002), because VACUUM must be a statement of its own.
DO $backfill$
DECLARE
  v_batch integer := COALESCE(NULLIF(current_setting('sellora.backfill_batch_size', true), '')::integer, 5000);
  v_last  uuid;
  v_hi    uuid;
  v_rows  bigint;
  v_total bigint;
  v_left  bigint;
BEGIN
  -- Schema guard: a no-op on a database without the AddPrintDocuments columns (an older schema, such as the migrator integration test's tax-era world). The EF migration always runs first in a release.
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SalesInvoices' AND column_name = 'CustomerName')
     OR NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'SalesInvoiceLines' AND column_name = 'ProductName') THEN
    RAISE NOTICE 'print-documents-snapshot-backfill: snapshot columns not present (AddPrintDocuments not applied); nothing to do';
    RETURN;
  END IF;
  IF v_batch < 1 THEN
    RAISE EXCEPTION 'sellora.backfill_batch_size must be at least 1, got %', v_batch;
  END IF;
  RAISE NOTICE 'print-documents-snapshot-backfill: batch size %', v_batch;

  -- 1) SalesInvoices: customer snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "SalesInvoices"
      WHERE "Id" > v_last AND "CustomerName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "SalesInvoices" i
      SET "CustomerName"      = c."Name",
          "CustomerPhone"     = c."Phone",
          "CustomerAddress"   = c."Address",
          "CustomerGstin"     = c."Gstin",
          "CustomerStateName" = (SELECT s."Name" FROM "States" s WHERE s."Id" = c."StateId")
      FROM b JOIN "Customers" c ON TRUE
      WHERE i."Id" = b."Id" AND c."Id" = i."CustomerId" AND i."CustomerName" IS NULL
      RETURNING i."Id")
    SELECT (SELECT count(*) FROM u), (SELECT b2."Id" FROM b b2 ORDER BY b2."Id" DESC LIMIT 1)
    INTO v_rows, v_hi;
    COMMIT;
    EXIT WHEN v_hi IS NULL;
    v_total := v_total + v_rows;
    v_last := v_hi;
    RAISE NOTICE 'SalesInvoices: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "SalesInvoices" WHERE "CustomerName" IS NULL;
  RAISE NOTICE 'SalesInvoices done: % rows set; % rows still without a snapshot (locked or customer missing: re-run)', v_total, v_left;

  -- 2) SalesInvoiceLines: product name snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "SalesInvoiceLines"
      WHERE "Id" > v_last AND "ProductName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "SalesInvoiceLines" l
      SET "ProductName" = p."Name"
      FROM b JOIN "Products" p ON TRUE
      WHERE l."Id" = b."Id" AND p."Id" = l."ProductId" AND l."ProductName" IS NULL
      RETURNING l."Id")
    SELECT (SELECT count(*) FROM u), (SELECT b2."Id" FROM b b2 ORDER BY b2."Id" DESC LIMIT 1)
    INTO v_rows, v_hi;
    COMMIT;
    EXIT WHEN v_hi IS NULL;
    v_total := v_total + v_rows;
    v_last := v_hi;
    RAISE NOTICE 'SalesInvoiceLines: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "SalesInvoiceLines" WHERE "ProductName" IS NULL;
  RAISE NOTICE 'SalesInvoiceLines done: % rows set; % rows still without a snapshot (locked or product missing: re-run)', v_total, v_left;
END
$backfill$;
