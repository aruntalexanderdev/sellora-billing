# Product roadmap: branch scoping, pricing, dashboard, roles, offers

status: draft. Owner decided O1 and O3–O6 on 2026-12-15 (see Decisions). R1 option set being confirmed; no phase approved for implementation yet.

Covers five owner requests:

1. Branch-wise data only (no company or all-branch aggregates for branch users)
2. Product pricing: purchase rate, selling price, MRP
3. Offers module
4. Customisable, per-user dashboard
5. Branch admins create roles (without company-only permissions), plus role history

Related backlog: `retail-gaps-roadmap.md` (RG-03 MRP per batch and RG-10 promotions overlap items 2 and 3 and are folded in here).

---

## Priority order

| Order | Roadmap phase | Request | Size | Why this position |
|---|---|---|---|---|
| 1 | **R1 Branch-scoped stock and dashboard** | #1 | M | Correctness bug: branch users see the wrong numbers today. Every later screen (widgets, offers, price reports) builds on correct branch data. |
| 2 | **R2 Branch-admin roles and role history** | #5 | M | Mostly built already; the gap is audit and history. Small, governance and security value, unblocks branches running themselves. |
| 3 | **R3 Pricing: MRP, purchase rate, selling price** | #2 | L | Legal need in India (MRP). Offers can't be designed until price levels and MRP exist (an offer must never sell above MRP). |
| 4 | **R4 Customisable dashboard** | #4 | M–L | Mostly frontend, independent of R3, so it can run alongside R3 if capacity allows. Needs R1 first so widgets show branch data. |
| 5 | **R5 Offers (in 3 slices)** | #3 | L+ | Largest module. Depends on R3 (price levels and MRP) and touches POS, sales returns and tax. |

```
R1 ──► R2 ──► R3 ──────────► R5a ──► R5b ──► R5c
  └────────────► R4 (parallel with R3)
```

---

## R1: branch-scoped stock and dashboard (request #1)

Audit result (2026-12-15): a plain read is already active-branch only. Aggregates come from three leaks:

| Leak | Where | Effect |
|---|---|---|
| Company-level locations (central warehouses, unassigned vehicles, `BranchId NULL`) are visible to every branch user | `StockVisibility.LoadAsync` | Branch stock qty and value include warehouse stock: Stock overview, Stock detail, Current stock report, Stock movement report, Dashboard stock value and low stock, Pricing average cost |
| Company view (`?scope=company`) sums all allowed branches into one number | Stock reports, dashboard, profit summary | A multi-branch user sees one combined figure with no branch breakdown |
| Reorder level is one company-wide value | `Product.ReorderLevel` | Low-stock status uses the same threshold for a small branch and a hypermarket |

Proposed scope (decisions D1–D5 from the audit):

| # | Change | Recommendation |
|---|---|---|
| D1 | Company-level locations excluded from branch reads; visible only to company-level holders in Company view (the rule Transit already follows) | Yes, in R1 |
| D2 | Company view on stock reports, profit summary and dashboard: per-branch grouping (Branch column or subtotals); grand total only for company-wide users. Dashboard: no Company view for branch-assigned users | Yes, in R1 |
| D3 | Reorder level per branch | Move to R3 (same new `ProductBranchSetting` table as the branch price override) |
| D4 | Pricing average cost from the active branch only | Yes, in R1 (follows from D1) |
| D5 | Company-level expenses and financial accounts (`BranchId NULL`) hidden from branch users; shown only to company-level holders | **Owner decided: hide** (in R1) |

Done when every stock, report and dashboard figure a branch user sees equals the sum over their active branch's own locations, with tests per screen.

### R1 implementation plan (scope decided: D1 + D2 + D4 + D5)

**status: implemented, pending code review and CI integration tests.** Size M+ (backend + frontend, no schema change). Work branch `fix/branch-scoped-stock-views` from `analyse_copy`. Flow: implement → `/verify all` → `code-reviewer` → report.

**Decisions this reverses (record as new decisions; the owner decided 2026-12-15):** Phase 3/7 "company-level locations visible to every branch reader" (for *balance* reads only), FI-D12 "company-level accounts listed with null balance" (now hidden from branch users entirely), FI-D11 dashboard Company view (now only for all-branch members).

| Part | Change | Files |
|---|---|---|
| D1 | New balance visibility: `StockVisibility.LoadForBalancesAsync` = the existing visibility minus company-level locations (central warehouses, unassigned vehicles), unless the reader holds the permission company-level, has an all-branch membership **and** is in Company view (same rule as Transit). **Document visibility is unchanged**: transfer, purchase, shipment and batch-consumption filters keep using `LoadAsync`, so a branch still sees transfers coming from the central warehouse | `StockVisibility.cs`; callers: `StockController` (Overview, Detail), `StockReportQueries` + `ReportsController` / `ReportPrintController` (current stock, movement), `DashboardController` (stock value, low stock), `PricingController` |
| D2 | Company view = branch-wise. Current stock report and stock overview: one row per product × branch with a Branch column (status per branch); a product total row only for all-branch members. Stock movement report: Branch column. Profit summary: one line per branch, total only for all-branch members. Dashboard: `?scope=company` refused (403 `company_scope_denied`) for branch-assigned members; toggle hidden for them | `StockReportQueries`, `TradeReportQueries`, report DTOs, `DashboardController`/`CompanyScopeReadAttribute`; frontend `stock-overview`, `current-stock-report`, `stock-movement-report`, `profit-summary-report`, `dashboard`, `company-view-toggle` |
| D4 | Pricing average cost from balance visibility (active branch only; follows from D1) | `PricingController` |
| D5 | Expenses and financial accounts with `BranchId NULL` excluded from the Branch query filter for branch-assigned members (all-branch members unchanged). Payments already refuse company accounts for them (FI-D22/D59), so no write path breaks | `SelloraDbContext` filter (Expense, FinancialAccount), accounts reports totals |

**Existing tests that assert the old behaviour and will change intentionally** (not weakened; renamed to the new rule): `StockReadsAtMultipleLocationsTests` (BranchOnly… SeesOwnBranchAndCompanyLevelLocations, …ExplicitCompanyLevelLocation_IsVisible, …CentralVehiclesAsCompanyLevel), `RestrictedUserApiTests` (Expenses/FinancialAccounts CompanyLevelVisible), `RestrictedUserReportsApiTests` (SeesOwnBranchAndCompanyLevelMoney), `FinancialLedgerVisibilityTests`. New tests: per screen, a branch user's figure equals the sum of own-branch locations only; Company view returns per-branch rows; dashboard Company view 403 for a branch-assigned member; transfer list from the central warehouse is still visible to the receiving branch.

**Implementation notes (as built):**
- D1 refinement: a reader with an all-branch membership and the permission company-level may still request a company-level location **explicitly** (`stockLocationId=`) outside the Company view; it is just not included in default sums. A branch-assigned member gets 403 for it. The location picker on balance pages follows the same rule.
- D5 (O7): `FinancialAccountService.TransferAsync` resolves a company-level *to*-account past the Branch filter, so a branch deposit to head office still posts.

**Out of R1 (follow-ups):** tax reports and accounts reports in Company view are still combined (they already respect the active branch by default); per-branch reorder level (R3b).


---

## R1b: branch-wise money and tax reports (follow-up to R1)

**status: implemented on `fix/branch-wise-money-reports` (2026-12-15); code review fixes applied; integration tests run in CI.** Size M (backend + frontend, no schema change). Work branch `fix/branch-wise-money-reports` from `analyse_copy` after R1 merges.

Problem: in the Company view (`?scope=company`) a member limited to some branches still gets **one combined total** across their branches on these reports. Outside the Company view they already see the active branch only, so this only affects the Company view.

| Report | Endpoint | Combined figure today | Proposed (same pattern as R1 profit) |
|---|---|---|---|
| Sales | `reports/sales` | footer totals (subtotal, tax, discount, grand total), tax-by-kind | Branch column on rows; per-branch totals table; combined total only when `IncludesTotal` (all-branch members) |
| Purchases | `reports/purchases` | as Sales | as Sales |
| Sales payments / purchase payments | `accounts-reports/sales-payments`, `purchase-payments` | totals | as Sales |
| Expenses | `accounts-reports/expenses` | `TotalBase`, category totals | per-branch category totals; `TotalBase` only with `IncludesTotal` |
| Customer / supplier outstanding | `accounts-reports/customer-outstanding`, `supplier-outstanding` | one row per party summed over branches + grand totals | one row per party × branch (Branch column); grand total only with `IncludesTotal` |
| Cash flow | `accounts-reports/cash-flow` | period totals, funding by source | per-branch period lines; combined only with `IncludesTotal` |
| Cash & bank | `accounts-reports/cash-bank` | account balances + total | accounts grouped by branch, per-branch subtotal; grand total only with `IncludesTotal` |
| Payment methods | `accounts-reports/payment-methods` | per method totals | per method × branch |
| GST / HSN / VAT summary | `tax-reports/*` | blocks per seller GSTIN; two branches in one state share a GSTIN, so the block combines them | see B1 |
| Report print / PDF | `report-print/*` | mirrors each screen | follow each screen (no total where the screen has none) |

**As built:** `BranchContext.FocusRead` (narrow-only, request-scoped) lets each accounts report run unchanged once per branch (`BranchSplit`); the top level runs with no branch in focus, so its figures are zero, and `IncludesTotal = false`. Screens show a branch chip switch (`ui-branch-switch`); sales and purchase footers show one bar per branch. A financial transaction with neither source document nor account is now visible only to all-branch members (same rule as D5). Row **counts** (e.g. "40 entries") still cover the member's branches: counts, not money; open for the owner to confirm.

Document lists (sales invoices, purchases, expenses, returns, transfers, shipments) return one row per document, each tagged with its branch, and no totals, so they stay as they are; R1b only checks that the Branch column is shown in the Company view.

**Shared building block (backend):** a small helper `BranchTotals` that, given the scope, returns `(branches, includesTotal)` — reused by every report above, so each report adds `Branches` lines and `IncludesTotal` the same way the profit summary does. Frontend: one shared "By branch" table component and the existing `scopeLabel()`.

**Owner decisions:**

| # | Question | Recommendation |
|---|---|---|
| B1 | GST/HSN/VAT in the Company view for a branch-limited member | **Decided: refuse.** **Refuse the Company view (403, like the dashboard).** Tax returns are filed per GSTIN, usually by head office; a branch user reads their own branch (default view) and switches branch for another. Per-branch tax sections are possible but add a lot for little use |
| B2 | Customer/supplier outstanding: a party that buys at two branches | **Decided: party × branch rows.** **One row per party × branch** (what each branch is owed); the combined party balance only for all-branch members |
| B3 | Scope | **Decided: one phase.** **All reports in the table in one phase** (they share the helper); alternative: R1b-1 sales/purchases/payments, R1b-2 accounts and tax |

## R2: branch-admin roles and role history (request #5)

Already built (Phase 7, D5):

- `Role.ScopeType` Company/Branch plus `Role.BranchId`
- `Branch.Roles.Manage` lets a branch admin manage the roles of their own branch (`RoleRules`)
- The permission catalogue marks each code `CompanyOnly` or `CompanyOrBranch`; the roles screen shows only branch-eligible codes for a Branch role (`roles.logic.ts`)
- Role **assignments** are audited (`role_assignment.created` / `ended`)

Gaps:

| Gap | Proposal |
|---|---|
| Role create, edit, permission changes, deactivate are **not audited** (`RoleService` writes no `AuditEvent`) | Add `role.created`, `role.updated`, `role.permissions_changed`, `role.deactivated` with before/after snapshot (added and removed codes) |
| No history on the role page | "History" tab: when, who, what (name/description change, permissions added and removed), from `AuditEvents` |
| Escalation check to verify | A branch admin must only grant codes that are (a) branch-eligible and (b) held by the admin at that branch. Verify (b) server-side; add it if it's missing |
| UX | Branch admin sees only their own branch's roles and only branch-eligible permissions; company-only groups hidden, not just disabled |

No schema change (uses the existing `AuditEvent` table). Size M.

**status: implemented on `feature/r2-role-history` (2026-12-15).** Audit found the escalation check (b) and the hidden company-only groups already in place (`RoleRules.NotHeld` on create/duplicate/added codes; `visibleCatalog` filters, not disables). Built: `role.created`, `role.updated` (before/after snapshot; not written for a no-op save), `role.duplicated` (on the copy, with its source), `role.deactivated`, `role.reactivated`; `GET /api/v1/roles/{id}/history` (paged, visible to whoever may view the role, 404 otherwise); History section on the role edit page (who, when, name/description change, permissions added and removed). Roles created before R2 have no history before their first change.

---

## R3: pricing (request #2)

Real-world retail (India) needs these price points:

| Price | Meaning | Today |
|---|---|---|
| **Purchase rate** (cost) | What we paid the supplier, per batch | Exists: `PurchaseBatch.UnitCost`, average cost on `StockItem` |
| **Landed cost** | Purchase rate + freight and other charges allocated per line | Missing. Later slice |
| **MRP** | Legal maximum retail price printed on the pack (Legal Metrology); tax-inclusive; can change between batches | Missing (print template has `Mrp` always false, OP-005) |
| **Selling price (retail)** | Counter price, ≤ MRP | Exists: `SellingPrice` per `ProductUnit`, effective-dated |
| **Price levels** | Wholesale, member/special, B2B | Missing |
| **Branch price override** | A branch sells at a different price | Missing |
| **Margin / markup** | Suggested selling price = cost + % or MRP − % | Missing (pricing screen shows avg cost and an anchor hint only) |

Proposed slices:

| Slice | Content | Size |
|---|---|---|
| R3a | **MRP** (optional per product): default MRP per `ProductUnit` (master) and MRP per `PurchaseBatch` (captured at purchase receipt, defaulted from the master). Validation: selling price above MRP **warns** (price setup and POS), with the reason logged. Invoice line snapshots MRP. Print shows MRP and "You saved" (MRP − price). POS shows MRP. When batches with different MRPs exist, POS sells at that batch's MRP (folds in the MRP part of RG-03) | L |
| R3b | **Price levels**: Retail (default), Wholesale, Special; customer gets a default level; POS picks the price by level. **Branch override** (optional; resolution: branch price if set, else company price) and **per-branch reorder level** in one `ProductBranchSetting` table (also closes R1/D3) | L |
| R3c | **Margin tools**: markup rules per category, bulk price update (by % from cost or below MRP), price-change history report. Landed cost allocation on purchase | M |

Price resolution at POS (owner decisions O3/O4):

1. Branch price for the unit (and price level), if the branch set one
2. Else the company price
3. Else, if the batch or product has an MRP: MRP as the price (suggested), cashier can lower it
4. Else (no price, no MRP): line cannot be sold until a price is entered by a user holding a "manual price" permission (prevents ₹0 sales)

MRP check: none when no MRP exists. Above MRP: warning only, per owner. **Risk to note:** in India, charging above MRP on packaged goods is an offence under the Legal Metrology (Packaged Commodities) Rules. Proposal: keep the warning, but require a reason and the "price override" permission at POS, and add a company setting "block sales above MRP" (default off) so a company can harden it later without a code change.

---

## R4: customisable dashboard (request #4)

Layout (from the owner's screenshot):

- **Fixed area** (yellow): title, subtitle, "+ New Sale", "+ New Purchase". Not customisable.
- **Widget area** (red): each user adds, removes and reorders widgets.

Design:

| Topic | Proposal |
|---|---|
| Widget catalogue | Today's sales, Today's purchases, Stock value, Customer due, Supplier due, Low stock, Recent sales, Recent purchases, Sales trend (7/30 days), Top products, Expiring batches (after RG-03), Pending transfers/consignments, Cash/bank balances. Each widget declares the permission it needs; users without it never see it in the catalogue |
| Sizes | Each widget offers allowed sizes (S = 1/4, M = 1/2, L = full width) |
| Responsive | 12-column grid on desktop, 6 on tablet, 1 on mobile; widgets reflow in saved order |
| Editing | "Customise" button opens edit mode: "+ Add widget" picker, ✕ to remove, drag to reorder (Angular CDK drag-drop), size picker; Save / Cancel / Reset to default |
| Storage | `UserDashboardLayout` (UserId, CompanyId, LayoutJson, Version, UpdatedAt): one row per user per company. JSON holds `[{widgetKey, size, order, settings}]`; unknown or now-unpermitted widgets are skipped on load |
| Defaults | One system default layout (today's widgets). Each user can **Edit** (add, remove, reorder, resize) and **Reset** to the system default. No per-role defaults (owner decision O6) |
| API | Split the single `DashboardDto` into one endpoint per widget, so each loads and fails independently and only the widgets on screen are queried |
| Company view toggle | Move from the widget area into the fixed area (or per widget), so it isn't part of the customisable space |

Size M–L (one small table; mostly frontend).

---

## R5: offers module (request #3)

Main rules:

- An applied offer is **snapshotted on the invoice line** (offer id, type, discount amount), like units and tax today. History is never recomputed.
- The price after an offer may never exceed MRP (and the offer can't push below a configurable floor such as cost).
- **Tax** is calculated on the price after discount.
- **Returns** reverse the offer proportionally (a BOGO return must not refund the free item at full price).
- Offers are scoped by company, branch(es), date/time window, customer group and price level.
- Stackability and priority are explicit settings: best-for-customer or first-match, and whether manual discounts are allowed on top.

| Slice | Offer types | Size |
|---|---|---|
| R5a | Offer validity period (start/end date-time, optional weekdays and time-of-day window); approval workflow (below); % or flat off on product / category / brand; bill-value offer (spend ₹X, get Y% or ₹Z off); time-bound (happy hour, festival); branch-scoped; auto-applied at POS with an "offers applied" panel and printed savings | L |
| R5b | Buy X Get Y (same or different product), combo/bundle price, quantity slabs (1 = ₹50, 3 = ₹135) | L |
| R5c | Coupon codes (single/multi-use, per customer), loyalty points (earn, redeem); offer performance report (sales uplift, discount given per offer) | L |

Ownership and approval (owner decision O5):

| Created by | Scope | Approval |
|---|---|---|
| Company user (`Offers.Manage` company-level) | Any branch(es) or all | None: goes live at its start date (self-approved, recorded) |
| Branch admin (`Offers.Manage` at the branch) | Own branch only | Company user with `Offers.Approve` must approve before it can go live |

Offer lifecycle: Draft → Pending approval (branch-created only) → Approved/Scheduled → Active (within its period) → Expired, plus Rejected (with reason) and Paused. Editing an approved branch offer sends it back to Pending. Every transition is audited (who, when, what changed).

Manual discount: an offer **can** combine with a cashier's manual discount (owner decision). Order of application: offer first, then manual discount on the offer price; the price floor (cost or configured minimum) still applies to the combined result.

---

## Fit with in-flight programmes

The unit-conversion restructuring phases and the FI phases (`docs/functional-improvements/PHASE_PLAN.md`) keep their own order. Before R1 starts, confirm whether any approved FI phase is in flight that touches `StockVisibility`, roles or POS, to avoid two streams editing the same files.

## Decisions needed from the owner

| # | Question | Status |
|---|---|---|
| O1 | Order R1 → R2 → R3 → R4 (parallel with R3) → R5 | **Decided:** accepted (2026-12-15) |
| O2 | R1 scope | **Decided:** D1 + D2 + D4 + D5 in R1; D3 moved to R3 |
| O3 | MRP | **Decided:** optional per product; above MRP = warning (proposal: reason + permission, plus an optional company "block" setting); no MRP = no check, price from the resolution chain in R3 |
| O4 | Branch prices | **Decided:** optional; company price by default, branch price when set |
| O5 | Offers | **Decided:** company users and branch admins both create; offers have a validity period; branch-created offers need company approval; company-created go live without approval (self-approved). Offers **can** combine with a cashier's manual discount. |
| O6 | Dashboard defaults | **Decided:** one system default; each user edits and resets their own; no per-role defaults |
| O7 | D5: can a branch still deposit cash to head office? | **Decided:** keep head-office accounts as a transfer *destination* only (name, no balance) via `GET financial-accounts/transfer-destinations`; they never appear as a source or in lists/reports (2026-12-15) |
| O8 | R1b: may entry counts ("40 entries") stay combined across a branch-limited user's branches? | **Decided:** yes. The combined count stays (it covers only branches the user can read, so nothing leaks); each branch chip on a per-branch report also shows that branch's count, e.g. `BLR · 25`. Money totals stay per branch only (2026-12-15) |
| O9 | R3a: selling above MRP | **Decided:** warn, plus control. Above MRP shows a line warning; saving needs `Sales.PriceOverride` and a short reason, stored on the invoice line and in the audit log; company setting "Block sales above MRP" (default **off**) refuses it for everyone; an "Above-MRP sales" exception report (branch, user, date). With MRP and no price, POS suggests the MRP as the price. Hard block is not the default because loose goods, old-MRP stock awaiting re-sticker and services are legitimate cases (2026-12-15) |
