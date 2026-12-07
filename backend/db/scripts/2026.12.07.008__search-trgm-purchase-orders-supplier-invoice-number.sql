-- sellora:description Global search (GS-D17/GS-D18): GIN trigram index on "PurchaseOrders"."SupplierInvoiceNumber" for ILIKE matching.
-- sellora:transaction none
-- sellora:timeout 3600
-- CREATE INDEX CONCURRENTLY cannot run in a transaction (nor in the DO block of an idempotent EF script), hence a script of its own with exactly one statement.
-- Needs pg_trgm (EF migration EnablePgTrgmExtension). Does not block writers. IF NOT EXISTS makes a re-run harmless, but a failed build leaves an INVALID index:
-- V__search-trigram-indexes.sql reports it; remove it (DROP INDEX CONCURRENTLY "IX_PurchaseOrders_SupplierInvoiceNumber_Trgm";) and the next run re-creates it.
-- Rollback (forward-only scripts): DROP INDEX CONCURRENTLY IF EXISTS "IX_PurchaseOrders_SupplierInvoiceNumber_Trgm";
CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_PurchaseOrders_SupplierInvoiceNumber_Trgm" ON "PurchaseOrders" USING gin ("SupplierInvoiceNumber" gin_trgm_ops);
