-- sellora:description Global search categories: the 2 expected valid trigram GIN indexes on category and subcategory names exist
-- sellora:on-violation block
-- Any returned row is a violation. Created by backend/db/scripts/2026.12.07.021..022__search-category-trgm-*.sql (GS-D31).
SELECT 'index invalid (failed concurrent build): remove it and re-run', c.relname::text AS index_name
FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
WHERE c.relname IN ('IX_ProductCategories_Name_Trgm', 'IX_ProductSubcategories_Name_Trgm') AND NOT i.indisvalid
UNION ALL
SELECT 'expected trigram index missing or not a GIN index', e.name
FROM (VALUES ('IX_ProductCategories_Name_Trgm'), ('IX_ProductSubcategories_Name_Trgm')) AS e(name)
WHERE NOT EXISTS (
  SELECT 1 FROM pg_class c
  JOIN pg_am am ON am.oid = c.relam
  WHERE c.relname = e.name AND c.relkind = 'i' AND am.amname = 'gin');
