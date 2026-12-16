import type { PriceLevel } from '../../../shared/pricing/price-levels';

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
  /** R3b: the level the customer is billed at by default (walk-in is always Retail). Absent on older servers = Retail. */
  defaultPriceLevel?: PriceLevel;
}

export interface UpsertCustomerRequest {
  name: string;
  phone?: string | null;
  address?: string | null;
  countryId: string | null;
  stateId: string | null;
  /** Trimmed and upper-cased by the server; null/blank clears. */
  gstin?: string | null;
  /** R3b: POST null = Retail; PUT null = unchanged. */
  defaultPriceLevel?: PriceLevel | null;
}
