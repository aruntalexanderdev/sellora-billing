-- sellora:description Global search (GS-D28): the 7 expected valid IX_*_CompanyId_*_Search B-tree indexes exist
-- sellora:on-violation block
-- Any returned row is a violation. Created by backend/db/scripts/2026.12.07.014..020__search-company-date-*.sql.
SELECT 'index invalid (failed concurrent build): remove it and re-run' AS problem, c.relname::text AS index_name
FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
WHERE c.relname LIKE 'IX\_%\_CompanyId\_%\_Search' AND NOT i.indisvalid
UNION ALL
SELECT 'expected company-date search index missing or not a B-tree', e.name
FROM (VALUES
  ('IX_SalesInvoices_CompanyId_InvoiceDate_Search'), ('IX_SalesReturns_CompanyId_ReturnDate_Search'),
  ('IX_PurchaseOrders_CompanyId_PurchaseDate_Search'), ('IX_PurchaseReturns_CompanyId_ReturnDate_Search'),
  ('IX_StockTransfers_CompanyId_CreatedAt_Search'), ('IX_Shipments_CompanyId_CreatedAt_Search'),
  ('IX_Consignments_CompanyId_CreatedAt_Search')) AS e(name)
WHERE NOT EXISTS (
  SELECT 1 FROM pg_class c
  JOIN pg_am am ON am.oid = c.relam
  WHERE c.relname = e.name AND c.relkind = 'i' AND am.amname = 'btree');
