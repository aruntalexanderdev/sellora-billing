-- sellora:description Global search categories (GS-D31): GIN trigram index on "ProductSubcategories"."Name" for ILIKE matching.
-- sellora:transaction none
-- sellora:timeout 3600
-- CREATE INDEX CONCURRENTLY cannot run in a transaction, hence a script of its own with exactly one statement.
-- Needs pg_trgm (EF migration EnablePgTrgmExtension / script 2026.12.07.000). Does not block writers. IF NOT EXISTS makes a re-run harmless,
-- but a failed build leaves an INVALID index: V__search-category-indexes.sql reports it; remove it (DROP INDEX CONCURRENTLY "IX_ProductSubcategories_Name_Trgm";)
-- and the next run re-creates it.
-- Rollback (forward-only scripts): DROP INDEX CONCURRENTLY IF EXISTS "IX_ProductSubcategories_Name_Trgm";
CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_ProductSubcategories_Name_Trgm" ON "ProductSubcategories" USING gin ("Name" gin_trgm_ops);
