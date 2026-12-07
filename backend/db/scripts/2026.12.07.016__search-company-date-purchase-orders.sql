-- sellora:description Global search (GS-D28): B-tree on "PurchaseOrders" ("CompanyId", "PurchaseDate" DESC, "Id") so company-scope searches walk newest-first and stop at LIMIT.
-- sellora:transaction none
-- sellora:timeout 3600
-- CREATE INDEX CONCURRENTLY cannot run in a transaction (nor in the DO block of an idempotent EF script), hence a script of its own with exactly one statement.
-- Column order matches the search provider ORDER BY ("PurchaseDate" DESC, "Id" ASC); company-scope queries have no BranchId predicate, so the existing (CompanyId, BranchId, ...) index cannot serve them.
-- Not partial: the provider does not always filter out cancelled rows, so a partial index would not be usable.
-- IF NOT EXISTS makes a re-run harmless, but a failed build leaves an INVALID index: V__search-company-date-indexes.sql reports it; remove it (DROP INDEX CONCURRENTLY "IX_PurchaseOrders_CompanyId_PurchaseDate_Search";) and the next run re-creates it.
-- Rollback (forward-only scripts): DROP INDEX CONCURRENTLY IF EXISTS "IX_PurchaseOrders_CompanyId_PurchaseDate_Search";
CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_PurchaseOrders_CompanyId_PurchaseDate_Search" ON "PurchaseOrders" ("CompanyId", "PurchaseDate" DESC, "Id");
