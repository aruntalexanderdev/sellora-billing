import type { PriceLevel, PriceScope } from '../../../shared/pricing/price-levels';

/** Mirrors `PricingRowDto` (Api/Contracts/PricingContracts.cs). One row per sellable product unit. */
export interface PricingRow {
  productId: string;
  productSku: string;
  productName: string;
  productUnitId: string;
  unitCode: string;
  unitLabel: string;
  conversionFactorToBase: number;
  baseUnitLabel: string;
  sortOrder: number;
  isBaseUnit: boolean;
  costPerUnit: number;
  currentPrice: number | null;
  /** Base price (or smallest priced row per base) x this row's factor, 2 dp. Null when nothing is priced. */
  suggestedPrice: number | null;
  marginPercent: number | null;
  taxLabel: string;
  /** R3a: the unit's MRP (own, else the nearest larger unit's converted per unit). */
  mrp?: number | null;
  mrpIsDerived?: boolean;
  /** Tax-inclusive current price exceeds the MRP (warning only). */
  aboveMrp?: boolean;
  /** R3b: the level and branch (null = company) the row is shown for. `currentPrice` is that scope and level's OWN open price. */
  level?: PriceLevel;
  branchId?: string | null;
  /** The company price of the same level. */
  companyPrice?: number | null;
  /** What the till charges at that branch, and the level/scope that supplied it. */
  effectivePrice?: number | null;
  effectiveLevel?: PriceLevel | null;
  effectiveScope?: PriceScope | null;
  /** R3c: the newest landed cost per this unit (tax-exclusive, company-wide); null = no cost yet. */
  latestCostPerUnit?: number | null;
  /** R3c: the markup rule's suggestion for the row's level (rules only suggest); null = no rule or no cost. */
  rulePrice?: number | null;
  ruleId?: string | null;
  /** The suggestion was cut to the MRP. */
  ruleCappedAtMrp?: boolean;
  /** The suggestion is below the landed cost. */
  ruleBelowCost?: boolean;
}

export interface SellingPriceHistoryEntry {
  id: string;
  price: number;
  effectiveFrom: string;
  effectiveTo: string | null;
  /** R3b */
  level?: PriceLevel;
  branchId?: string | null;
  branchName?: string | null;
  createdByName?: string;
}

/** The pricing screen's scope: the company, or one branch. */
export interface PricingScope {
  /** null = company prices. */
  branchId: string | null;
}

export interface PriceHistoryQuery {
  level?: PriceLevel | null;
  branchId?: string | null;
  /** Every scope the caller may see. */
  all?: boolean;
}

/** Client-side grouping of pricing rows by product, units in hierarchy (`sortOrder`) order. */
export interface PricingProductGroup {
  productId: string;
  productSku: string;
  productName: string;
  rows: PricingRow[];
}
