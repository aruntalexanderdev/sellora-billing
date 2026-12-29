/**
 * DocumentType (backend NotificationDocumentTypes) -> existing app route. Product opens the editor only when the user can edit
 * (there is no read-only product page); tax components/profiles have no per-id page and open the Tax setup screen.
 */
export function documentRoute(
  documentType: string | null | undefined,
  documentId: string | null | undefined,
  canEditProduct = false,
  documentNo: string | null = null,
): string | null {
  switch (documentType) {
    case 'StockTransfer': return documentId ? `/inventory/stock-transfers/${documentId}` : '/inventory/stock-transfers';
    case 'Shipment': return documentId ? `/inventory/shipments/${documentId}` : '/inventory/shipments';
    case 'Consignment': return documentId ? `/inventory/consignments/${documentId}` : '/inventory/consignments';
    case 'Purchase': return documentId ? `/purchases/${documentId}` : '/purchases';
    case 'Offer': return documentId ? `/sales/offers/${documentId}` : '/sales/offers';
    case 'TaxComponent':
    case 'TaxProfile': return '/inventory/tax-setup';
    case 'Product': return documentId && canEditProduct ? `/inventory/products/${documentId}/edit` : '/inventory/products';
    case 'ProductCategory': return '/inventory/categories';
    // Forgot-password: the users list filtered to that username (documentNo), where Reset password lives.
    case 'User': return documentNo ? `/administration/users?search=${encodeURIComponent(documentNo)}` : '/administration/users';
    default: return null;
  }
}
