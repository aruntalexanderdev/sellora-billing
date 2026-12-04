-- sellora:description Print documents P2 (PD-D27/PD-D40): fill the supplier / state / product display snapshot of EXISTING purchases and purchase lines from the current masters, in committed batches of 5,000 rows. Only NULL snapshots are touched.
-- sellora:transaction none
-- sellora:timeout 14400
-- docs/features/print-documents.md, P2 design. Runs AFTER the EF migration AddPrintSnapshotsP2 (which only adds the nullable columns), in the same release, by name order, after the P1 scripts 2026.12.04.001/.002.
--
-- Purpose: history has no earlier values, so existing purchases get the CURRENT supplier name/GSTIN/city/state name and the CURRENT product name. Rows written by the new purchase service already carry
--   their snapshot and are never changed. Until a row is filled, the print builder falls back to the live masters (legacy fallback), so a partial run is harmless. GSTIN is copied as stored (PD-D40).
-- Safe to re-run: idempotent and resumable (only "SupplierName" IS NULL / "ProductName" IS NULL rows are selected). Kill it at any point; finished batches stay committed. Rows locked by a concurrent writer
--   are skipped (FOR UPDATE SKIP LOCKED) and picked up by the next run; the final NOTICE shows how many rows are still NULL.
-- Keyset paging on "Id" keeps each batch an index range scan, cost is linear in table size. Batch size can be lowered for the session:
--   PGOPTIONS="-c sellora.backfill_batch_size=500" psql ...
-- The script is ONE statement (a DO block; COMMIT inside it is legal because it is the top-level statement outside a transaction block), as the migrator requires. The VACUUM ANALYZE follows in
--   the next script (2026.12.04.004), because VACUUM must be a statement of its own.
DO $backfill$
DECLARE
  v_batch integer := COALESCE(NULLIF(current_setting('sellora.backfill_batch_size', true), '')::integer, 5000);
  v_last  uuid;
  v_hi    uuid;
  v_rows  bigint;
  v_total bigint;
  v_left  bigint;
BEGIN
  -- Schema guard: a no-op on a database without the AddPrintSnapshotsP2 columns (an older schema, such as the migrator integration test's tax-era world). The EF migration always runs first in a release.
  IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'PurchaseOrders' AND column_name = 'SupplierName')
     OR NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'PurchaseOrderLines' AND column_name = 'ProductName') THEN
    RAISE NOTICE 'print-documents-p2-snapshot-backfill: snapshot columns not present (AddPrintSnapshotsP2 not applied); nothing to do';
    RETURN;
  END IF;
  IF v_batch < 1 THEN
    RAISE EXCEPTION 'sellora.backfill_batch_size must be at least 1, got %', v_batch;
  END IF;
  RAISE NOTICE 'print-documents-p2-snapshot-backfill: batch size %', v_batch;

  -- 1) PurchaseOrders: supplier snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "PurchaseOrders"
      WHERE "Id" > v_last AND "SupplierName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "PurchaseOrders" i
      SET "SupplierName"      = c."Name",
          "SupplierGstin"     = c."Gstin",
          "SupplierCity"      = c."City",
          "SupplierStateName" = (SELECT s."Name" FROM "States" s WHERE s."Id" = c."StateId")
      FROM b JOIN "Suppliers" c ON TRUE
      WHERE i."Id" = b."Id" AND c."Id" = i."SupplierId" AND i."SupplierName" IS NULL
      RETURNING i."Id")
    SELECT (SELECT count(*) FROM u), (SELECT b2."Id" FROM b b2 ORDER BY b2."Id" DESC LIMIT 1)
    INTO v_rows, v_hi;
    COMMIT;
    EXIT WHEN v_hi IS NULL;
    v_total := v_total + v_rows;
    v_last := v_hi;
    RAISE NOTICE 'PurchaseOrders: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "PurchaseOrders" WHERE "SupplierName" IS NULL;
  RAISE NOTICE 'PurchaseOrders done: % rows set; % rows still without a snapshot (locked or supplier missing: re-run)', v_total, v_left;

  -- 2) PurchaseOrderLines: product name snapshot
  v_last := '00000000-0000-0000-0000-000000000000';
  v_total := 0;
  LOOP
    WITH b AS MATERIALIZED (
      SELECT "Id" FROM "PurchaseOrderLines"
      WHERE "Id" > v_last AND "ProductName" IS NULL
      ORDER BY "Id" LIMIT v_batch
      FOR UPDATE SKIP LOCKED),
    u AS (
      UPDATE "PurchaseOrderLines" l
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
    RAISE NOTICE 'PurchaseOrderLines: % rows so far, key window up to %', v_total, v_last;
  END LOOP;
  SELECT count(*) INTO v_left FROM "PurchaseOrderLines" WHERE "ProductName" IS NULL;
  RAISE NOTICE 'PurchaseOrderLines done: % rows set; % rows still without a snapshot (locked or product missing: re-run)', v_total, v_left;
END
$backfill$;
