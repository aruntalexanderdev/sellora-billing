-- sellora:description Print documents P3 (PD-D32): VACUUM ANALYZE the two tables the P3 snapshot backfill rewrote (dead tuples, fresh statistics).
-- sellora:transaction none
-- sellora:timeout 7200
-- Runs after 2026.12.04.005__print-documents-p3-snapshot-backfill.sql. VACUUM cannot run inside a transaction block, hence its own script with exactly one statement. Safe to re-run; does not block writers.
-- Expected duration: about the same as the backfill on large tables; seconds on small ones.
VACUUM (ANALYZE) "StockTransferLines", "StockAdjustments";
