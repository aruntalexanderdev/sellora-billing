export interface CustomerItem {
  id: string;
  name: string;
  phone: string | null;
  address: string | null;
  isWalkIn: boolean;
  isActive: boolean;
  countryId: string | null;
  countryName: string | null;
  stateId: string | null;
  stateName: string | null;
  /** PD-D28: buyer GSTIN for B2B tax invoices. */
  gstin?: string | null;
}

export interface UpsertCustomerRequest {
  name: string;
  phone?: string | null;
  address?: string | null;
  countryId: string | null;
  stateId: string | null;
  /** Trimmed and upper-cased by the server; null/blank clears. */
  gstin?: string | null;
}
