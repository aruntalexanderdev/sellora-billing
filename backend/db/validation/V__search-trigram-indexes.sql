-- sellora:description Global search: pg_trgm present and exactly the 13 expected valid IX_*_Trgm GIN indexes exist
-- sellora:on-violation block
-- Any returned row is a violation. Created by backend/db/scripts/2026.12.07.001..013__search-trgm-*.sql (GS-D17/GS-D18) after EF migration EnablePgTrgmExtension.
SELECT 'extension pg_trgm missing' AS problem, NULL::text AS index_name
WHERE NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm')
UNION ALL
SELECT 'index invalid (failed concurrent build): remove it and re-run', c.relname::text
FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid
WHERE c.relname LIKE 'IX\_%\_Trgm' AND NOT i.indisvalid
UNION ALL
SELECT 'expected trigram index missing or not a gin_trgm_ops GIN index', e.name
FROM (VALUES
  ('IX_Customers_Name_Trgm'), ('IX_Suppliers_Name_Trgm'), ('IX_Products_Name_Trgm'), ('IX_Products_Sku_Trgm'),
  ('IX_SalesInvoices_InvoiceNo_Trgm'), ('IX_SalesReturns_ReturnNo_Trgm'), ('IX_PurchaseOrders_PurchaseNo_Trgm'),
  ('IX_PurchaseOrders_SupplierInvoiceNumber_Trgm'), ('IX_PurchaseReturns_ReturnNo_Trgm'), ('IX_StockTransfers_TransferNo_Trgm'),
  ('IX_Shipments_ShipmentNo_Trgm'), ('IX_Consignments_ConsignmentNo_Trgm'), ('IX_Expenses_ExpenseNo_Trgm')) AS e(name)
WHERE NOT EXISTS (
  SELECT 1 FROM pg_class c
  JOIN pg_am am ON am.oid = c.relam
  WHERE c.relname = e.name AND c.relkind = 'i' AND am.amname = 'gin');
