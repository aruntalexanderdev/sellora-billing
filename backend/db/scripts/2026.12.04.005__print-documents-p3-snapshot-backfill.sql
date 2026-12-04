-- sellora:description Print documents P3 (PD-D27/PD-D32): fill the product name (and HSN for transfer lines) snapshot of EXISTING stock transfer lines and stock adjustments from the current masters, in committed batches of 5,000 rows. Only NULL "ProductName" rows are touched.
-- sellora:transaction none
-- sellora:timeout 14400
-- docs/features/print-documents.md, P3 design. Runs AFTER the EF migration AddPrintSnapshotsP3 (which only adds the nullable columns), in the same release, by name order, after the P2 scripts 2026.12.04.003/.004.
--
-- Purpose: history has no earlier values, so existing rows get the CURRENT product name; transfer lines also get the CURRENT HSN = the product's HSN, else its subcategory's HSN (as TaxResolver does; a blank counts as missing; NULL stays NULL
--   when neither has one). Rows written by the new services already carry their snapshot and are never changed (a new line with a legitimately NULL HsnCode is left alone because selection is on "ProductName"). Until a row is filled,
--   the print builder falls back to the live masters (legacy fallback), so a partial run is harmless.
-- Safe to re-run: idempotent and resumable. Kill it at any point; finished batches stay committed. Rows locked by a concurrent writer are skipped (FOR UPDATE SKIP LOCKED) and picked up by the next run; the final NOTICE shows how many rows are still NULL.
-- Keyset paging on "Id" keeps each batch an index range scan, cost is linear in table size. Batch size can be lowered for the session:
--   PGOPTIONS="-c sellora.backfill_batch_size=500" psql ...
-- The script is ONE statement (a DO block; COMMIT inside it is legal because it is the top-level statement outside a transaction block), as the migrator requires. The VACUUM ANALYZE follows in
--   the next script (2026.12.04.006), because VACUUM must be a statement of its own.
DO $backfill$
DECLARE
  v_batch integer := COALESCE(NULLIF(current_setting('sellora.backfill_batch_size', true), '')::integer, 5000);
  v_last  uuid;
  v_hi    uuid;
  v_rows  bigint;
  v_total bigint;
  v_left  bigint;
BEGIN
  -- Schema guard: a no-op on a database without the AddPrintSnapshotsP3 columns (an older schema, such as the migrator integration test's tax-era world). The EF migration always runs first in a release.
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'StockTransferLines' AND column_name = 'ProductName')
     OR NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'StockTransferLines' AND column_name = 'HsnCode')
     OR NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'StockAdjustments' AND column_name = 'ProductName') THEN
    RAISE NOTICE 'print-documents-p3-snapshot-backfill: snapshot columns not present (AddPrintSnapshotsP3 not applied); nothing to do';
    RETURN;
  END IF;
  IF v_batch < 1 THEN
    RAISE EXCEPTION 'sellora.backfill_batch_size must be at least 1, got %', v_batch;
  END IF;
  RAISE NOTICE 'print-documents-p3-snapshot-backfill: batch size %', v_batch;

  -- 1) StockTransferLines: product name + HSN snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "StockTransferLines"
      WHERE "Id" > v_last AND "ProductName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "StockTransferLines" l
      SET "ProductName" = p."Name",
          "HsnCode"     = COALESCE(NULLIF(btrim(p."HsnCode"), ''),
                                   (SELECT NULLIF(btrim(s."HsnCode"), '') FROM "ProductSubcategories" s WHERE s."Id" = p."SubcategoryId"))
      FROM b JOIN "Products" p ON TRUE
      WHERE l."Id" = b."Id" AND p."Id" = l."ProductId" AND l."ProductName" IS NULL
      RETURNING l."Id")
    SELECT (SELECT count(*) FROM u), (SELECT b2."Id" FROM b b2 ORDER BY b2."Id" DESC LIMIT 1)
    INTO v_rows, v_hi;
    COMMIT;
    EXIT WHEN v_hi IS NULL;
    v_total := v_total + v_rows;
    v_last := v_hi;
    RAISE NOTICE 'StockTransferLines: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "StockTransferLines" WHERE "ProductName" IS NULL;
  RAISE NOTICE 'StockTransferLines done: % rows set; % rows still without a snapshot (locked or product missing: re-run)', v_total, v_left;

  -- 2) StockAdjustments: product name snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "StockAdjustments"
      WHERE "Id" > v_last AND "ProductName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "StockAdjustments" a
      SET "ProductName" = p."Name"
      FROM b JOIN "Products" p ON TRUE
      WHERE a."Id" = b."Id" AND p."Id" = a."ProductId" AND a."ProductName" IS NULL
      RETURNING a."Id")
    SELECT (SELECT count(*) FROM u), (SELECT b2."Id" FROM b b2 ORDER BY b2."Id" DESC LIMIT 1)
    INTO v_rows, v_hi;
    COMMIT;
    EXIT WHEN v_hi IS NULL;
    v_total := v_total + v_rows;
    v_last := v_hi;
    RAISE NOTICE 'StockAdjustments: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "StockAdjustments" WHERE "ProductName" IS NULL;
  RAISE NOTICE 'StockAdjustments done: % rows set; % rows still without a snapshot (locked or product missing: re-run)', v_total, v_left;
END
$backfill$;
