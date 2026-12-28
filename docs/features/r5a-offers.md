# R5a: Offers (percent / flat off, bill-value, time windows, branch approval)

status: reviewed
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

Sources: `product-roadmap-2027.md` (R5, O5), `r3a-mrp.md`, `r3b-price-levels.md`, `tax-profiles.md` (TP-4), `retail-gaps-roadmap.md` RG-10. Code read: `SalesService` (create, return), `TaxCalculator`, `SalesInvoicePrintBuilder.YouSaved`, `TaxPreviewController`, `BusinessClock`, `PermissionCatalog`, `pos.ts`.

Prototype (sample data, for the design gate): https://claude.ai/artifact/AMJt2ghhKSFfVJhp3gG5Ke

## Problem
Every discount today is typed by a cashier holding `Sales.PriceOverride` (line) or `Sales.BillDiscount` (bill). A shop cannot run "10% off biscuits this week" or "₹100 off above ₹2,000" without giving every cashier discount rights, and nothing records why a discount was given.

## Scope
**In:**
- Offer types: percent off or flat amount off on products; percent off on categories / subcategories; bill-value offer (spend X, get Y% or a flat amount off).
- Validity period (start / end date-time), optional weekdays and a daily time window.
- Company offers (all or chosen branches) and branch offers with company approval (O5).
- Automatic application at the POS, an "Offers applied" panel, savings on the printed bill.
- Price floor, invoice snapshot, returns, audit, notifications.

**Out:**
- Buy X get Y, combos, quantity slabs (R5b). Coupons, loyalty, offer performance report (R5c).
- Brand offers: a brand master and product field are a separate feature (R5a-D3).
- Usage limits (per offer, per customer, per day), fixed special prices, customer-specific offers.
- Offers on purchases. Offline POS (RG-08).

## Current behaviour that shapes this
| # | Finding | Consequence |
|---|---|---|
| F1 | A line `Discount > 0` needs `Sales.PriceOverride` | An offer amount is kept apart from the manual discount, so a cashier needs no discount permission for it |
| F2 | Products have category and subcategory, but **no brand** | The roadmap's "brand" offers need a new master; left out (R5a-D3) |
| F3 | There is no customer group; customers have a price level (R3b) | Eligibility uses price levels (R5a-D6) |
| F4 | No price floor or minimum price exists; only the bulk price tool flags below cost | The floor is new (R5a-D5) |
| F5 | One invoice line splits into several when its batches have different MRPs | The offer amount splits the same way as the manual discount |
| F6 | An invoice stores a date chosen by the client, not a time | Time windows use the server clock in the branch's time zone, never the client's |
| F7 | Returns credit a share of the stored line value | Proportional reversal works once the offer is inside the line's taxable value |
| F8 | "You saved" ignores the line discount when a line has no MRP | It must add offer savings without counting them twice on MRP lines |
| F9 | `POST /tax/preview` and the save calculate separately | Both must use one offer evaluator |

## Business rules
**Definition**
- BR1. An offer has a name (shown to the customer), type, value, targets, branches, price levels, validity period, and optional weekdays and daily time window.
- BR2. Percent: above 0 and at most 100, with an optional maximum discount amount. Flat: above 0, in the base currency's decimals.
- BR3. A flat product offer is **per sold unit** and names the product unit ("₹10 off per 5 kg bag"). It never converts to another unit. Categories accept percent only.
- BR4. A bill-value offer has a minimum bill amount. It is compared with the bill including tax, after line offers and manual line discounts, before bill discounts and bill charges.
- BR5. Start and end are in the selling branch's time zone. Start is inclusive, end is exclusive. A daily window may cross midnight (22:00–02:00) and then belongs to the weekday it started on.

**Ownership and lifecycle (O5)**
- BR6. A company user with `Offers.Manage` creates offers for all or chosen branches. No approval: the creator is recorded as self-approver.
- BR7. A branch user with `Offers.Manage` creates offers for their active branch only. The server sets the branch. A company-level `Offers.Approve` holder must approve before it applies.
- BR8. Stored states: Draft, Pending approval, Approved, Rejected (reason required), Paused, Ended. *Scheduled*, *Active* and *Expired* are derived from the clock, so no job is needed to start or stop an offer.
- BR9. Editing the terms of an approved branch offer returns it to Pending and it stops applying until approved again. Editing a company offer takes effect at once.
- BR10. A branch may pause, resume or end its own offers. It sees company offers that apply to it, read-only. Resuming unchanged terms needs no new approval. If the company paused the offer, only the company can resume it.
- BR11. An offer approved after its start applies from the approval; one whose end has passed cannot be approved.
- BR12. An offer used on an invoice is never deleted. Only a never-submitted draft can be deleted.

**Application at sale**
- BR13. The server evaluates offers. The client never sends an offer amount.
- BR14. Order: resolved price (R3b) → line offer → manual line discount → bill-value offer → manual bill discount → tax. Each step works on the result of the one before (O5: offer first, then manual).
- BR15. Each line gets its single best offer (largest saving), then the single best bill-value offer applies on top (R5a-D4). A tie goes to the older offer, so the result is always the same.
- BR16. A line whose unit price was overridden or entered manually gets no line offer; it still counts towards a bill-value offer. A list or MRP-suggested price is eligible.
- BR17. Permissions for manual discounts are unchanged. `MaxBillDiscountPercent` limits the manual bill discount only.
- BR18. The above-MRP check uses the price after the line offer and manual line discount.
- BR19. Price floor (R5a-D5): an offer is reduced so that a line stops at its cost, meaning the actual batch cost of the goods sold, before tax. A company user can mark an offer "allow below cost"; a branch user cannot. The floor covers the combined result of offers and manual discounts, on lines that received an offer. A bill-value offer (and a manual bill discount on a bill with offers) is checked on the whole bill: its value before tax may not go below its total cost (R5a-D10). Messages never show the cost.
- BR20. Offer amounts are rounded per line to the base currency precision. A bill-value amount is spread over lines like today's bill discount.
- BR21. Offers apply only when the invoice date is today in the branch's time zone. Back-dated and future-dated bills get none.
- BR22. If the evaluated total differs from the total the cashier saw (an offer started, ended or was paused), the save is refused with the new total, as `ExpectedGrandTotal` does today. No stock or money moves.

**History**
- BR23. Each invoice line snapshots the line offer (id, name, type, value, amount) and its share of the bill-value offer. The header snapshots the bill-value offer. Later edits never change an invoice.
- BR24. Returns credit the discounted value proportionally, including the bill-value share. The threshold is not re-tested after a partial return.
- BR25. Tax is calculated on the value after offers, and the discount is shown on the invoice.
- BR26. An offer lists the price levels it applies to, Retail only by default (R5a-D6). The level of the bill decides.
- BR27. Every create, edit and state change is audited with who, when, before and after.

## Edge cases
- E1. The bill is previewed at 19:59 and saved at 20:01 after the offer ended: BR22.
- E2. A flat offer larger than the unit price: capped at the line amount, never negative.
- E3. One product in two units (bag and loose kg): each line is matched on its own unit.
- E4. A line split by MRP: the parts add up exactly to the offer amount of the whole line.
- E5. A manual line discount takes the bill under the bill-value minimum: the bill offer drops off, and the panel says how much more is needed.
- E6. Tax-inclusive and tax-exclusive products in one bill: the minimum compares tax-inclusive amounts. A flat bill amount is applied before tax on tax-exclusive lines, as today's bill discount.
- E7. A product moves to another category: the category at the time of sale decides.
- E8. A target product, category or branch is deactivated: the offer stays and matches nothing there.
- E9. A van sale uses the offers of the branch that owns the sale.
- E10. A retry with the same idempotency key returns the stored invoice without a new evaluation.
- E11. A line already priced below the floor gets no offer. The sale itself is not blocked.
- E12. A price-level change on the bill re-evaluates every line.
- E13. A branch user crafts a request with another branch's id, or for another branch's offer: ignored or 404.
- E14. Clock changes (DST) in a non-Indian branch: windows follow local wall-clock time.

## Acceptance criteria
Prices are tax-exclusive unless stated.
- AC1: Given an active 10% offer on a category, When a cashier without discount permissions sells 2 × ₹50 from it, Then the line offer is ₹10 and the taxable value is ₹90.
- AC2: Given a ₹10 flat offer on the 5 kg bag, When 3 bags and 2 loose kg are sold, Then the bag line gets ₹30 off and the loose line nothing.
- AC3: Given "10% off, maximum ₹50", When the line amount is ₹1,000, Then the offer is ₹50.
- AC4: Given "₹100 off above ₹2,000", When the bill including tax is ₹1,999.99, Then no bill offer applies; at ₹2,000.00 it does.
- AC5: Given a 10% offer and a manual ₹5 discount on a ₹100 line, When saved by a `Sales.PriceOverride` holder, Then the offer is ₹10, the manual discount ₹5 and the taxable value ₹85, stored separately.
- AC6: Given AC5 without the permission, When saved, Then it is refused on `lines[i].discount`.
- AC7: Given an offer for Mon–Fri 17:00–19:00, When sold at 16:59, 17:00, 18:59 and 19:00 branch time, Then it applies only at 17:00 and 18:59, whatever the client clock says.
- AC8: Given a 22:00–02:00 Saturday window, When sold on Sunday at 01:00, Then it applies; on Saturday at 01:00 it does not.
- AC9: Given two offers matching one line, When sold, Then only the one with the larger saving applies to that line, the best bill-value offer applies on top, and preview and save agree.
- AC10: Given a branch user creates an offer, When it is submitted, Then it is Pending, does not apply, and `Offers.Approve` holders are notified.
- AC11: Given it is approved or rejected, Then the creator is notified, and a rejection without a reason is refused.
- AC12: Given an approved branch offer, When its terms are edited, Then it returns to Pending and the next sale does not use it.
- AC13: Given a user of branch A, When they read, edit, pause or create an offer of branch B, Then they get 404 and nothing changes. The same holds across companies.
- AC14: Given a branch role, When `Offers.Approve` is added to it, Then it is refused.
- AC15: Given an offer that ends between preview and save, When saved, Then the save is refused with the new total and no stock, payment or number is used.
- AC16: Given an invoice with a line offer and a bill offer, When half of a line is returned, Then the credit is half of that line's discounted value; returning the rest credits the exact remainder.
- AC17: Given a saved invoice, When the offer is edited or ended, Then the invoice, its print and its returns are unchanged.
- AC18: Given a line split over two MRPs, When an offer applies, Then the part amounts add up to the line's offer amount.
- AC19: Given an offer without "allow below cost", When it would take a line below its cost, Then the offer is reduced to reach the floor. When a manual discount would, Then the save is refused without showing the cost.
- AC19b: Given an offer marked "allow below cost" by a company user, When sold, Then it applies in full; When a branch user sets that mark, Then it is refused.
- AC19c: Given an offer with the default price levels, When a bill is made at Wholesale, Then it does not apply; When Wholesale is added to the offer, Then it does.
- AC20: Given an overridden price, When sold, Then the line gets no line offer.
- AC21: Given a back-dated bill, When saved, Then no offers apply.
- AC22: Given a printed invoice (A4/A5 and thermal), Then the offer names and savings are shown, and "You saved" counts each rupee once, with or without an MRP.
- AC23: Given no offers exist, When any sale is saved, Then totals, tax rows and prints are identical to before R5a.
- AC24: Given any bill, Then the sale preview and the saved invoice give the same offers, tax and total.
- AC25: Given 200 active offers and a 50-line bill, Then evaluating offers adds at most 50 ms on the server (measured in the integration environment) and does not query per line.

## Impact
| Area | Change |
|---|---|
| DB | New offer tables (terms, targets, branches, price levels; history is in the audit log); additive nullable snapshot columns on invoice and lines. No backfill: old invoices had no offers |
| API | New offers endpoints; `sales/preview`; offer results in sale detail |
| UI | Offers list, editor and approval queue; POS "Offers applied" panel and line badges; sale detail; manuals |
| Permissions | `Offers.View`, `Offers.Manage` (branch-eligible); `Offers.Approve` (company-only) |
| Reports | Sales report discount totals include offers; no new report (R5c) |
| Notifications | Approval needed, approved, rejected |

## Open questions
OQ1–OQ4 were answered by the owner on 2026-12-28 (R5a-D3 to D6).

Proposed defaults (stand unless the owner objects):
- P1. A cashier cannot remove an automatic offer from a bill.
- P2. No offers on back-dated or future-dated bills (BR21).
- P3. No grace period after an offer ends; the cashier reviews the new total (BR22).
- P4. No offer on a line with an overridden price (BR16).
- P5. No platform feature switch: a company without offers sees no change.
- P6. New permissions go to Administrator only; the owner grants them to other roles.

## Database design
<!-- lead, 2026-12-28; approved by the owner 2026-12-28 (R5a-D9 to D11) -->
Migration **`<ts>_AddOffers`**: new tables plus snapshot columns that are nullable or have a constant default, so no table rewrite and the previous build can still insert. Then **`<ts>_ValidateOfferConstraints`** validates the two checks added to existing tables. No backfill.

**`Offers`** (`ICompanyOwned`)

| Column | Type | Rules |
|---|---|---|
| `Id`, `CompanyId` | uuid | |
| `BranchId` | uuid NULL | Owner branch; NULL = company offer |
| `AllBranches` | boolean | Company offers only. False = rows in `OfferBranches` |
| `Name` | varchar(80) | Printed on the bill |
| `Description` | varchar(300) NULL | Internal |
| `Kind` | varchar(20) | `LinePercent`, `LineAmount`, `BillPercent`, `BillAmount` |
| `Value` | numeric(18,4) | > 0; percent kinds ≤ 100 |
| `MaxDiscount` | numeric(18,4) NULL | Percent kinds only, > 0 |
| `MinBillAmount` | numeric(18,4) NULL | Required exactly for bill kinds, > 0 |
| `StartsAt`, `EndsAt` | timestamp without time zone | Branch wall-clock time (BR5); `EndsAt > StartsAt` |
| `Weekdays` | smallint DEFAULT 127 | 7-bit mask, 1–127 |
| `WindowStart`, `WindowEnd` | time NULL | Both or neither, and different |
| `AllowBelowCost` | boolean DEFAULT false | Must be false when `BranchId` is set (R5a-D5) |
| `Status` | varchar(20) | `Draft`, `Pending`, `Approved`, `Rejected`, `Paused`, `Ended` |
| `PausedByCompany` | boolean DEFAULT false | BR10 |
| `SubmittedAt/ByUserId`, `DecidedAt/ByUserId`, `RejectionReason` varchar(200) | NULL | Rejected needs a reason |
| `CreatedAt/ByUserId`, `UpdatedAt/ByUserId` | | |
| `Version` | xmin | Optimistic concurrency, as `AiConfigurations` |

Every enum and rule above has a CHECK. Index: `IX_Offers_Live (CompanyId, EndsAt)` WHERE `Status = 'Approved'`.

| Child table | Key | Notes |
|---|---|---|
| `OfferBranches` | `(OfferId, BranchId)` | Company offers with chosen branches |
| `OfferPriceLevels` | `(OfferId, PriceLevel)` | At least one, checked in the service |
| `OfferTargets` | `Id`; `OfferId`, `TargetType` (`Product`, `Category`, `Subcategory`), `ProductId`, `ProductUnitId`, `CategoryId`, `SubcategoryId` | CHECK: the id columns match the type. `LineAmount` needs `ProductUnitId`; NULL on `LinePercent` = every unit. The product/unit pair uses the existing composite key, so a unit always belongs to its product. Bill kinds have no targets |

Child rows cascade from the offer; links to masters use Restrict. The service checks the company of every referenced id.

**Snapshot columns**

| Table | Columns |
|---|---|
| `SalesInvoiceLines` | `OfferId` (FK, Restrict), `OfferName` varchar(80), `OfferKind` varchar(20), `OfferValue` numeric(18,4), all NULL; `OfferDiscount` and `BillOfferShare` numeric(18,4) DEFAULT 0 |
| `SalesInvoices` | `BillOfferId` (FK, Restrict), `BillOfferName`, `BillOfferKind`, `BillOfferValue`, `BillOfferMinAmount`, all NULL; `BillOfferAmount` numeric(18,4) DEFAULT 0 |

- `Discount` keeps its meaning (manual only). `DiscountTotal` = manual + offer, line and bill, so existing reports stay right.
- New checks: `OfferDiscount >= 0 AND BillOfferShare >= 0`; `Discount + OfferDiscount <= Qty * UnitPrice`; an amount above 0 needs its offer snapshot. Existing checks stay.
- Validation on every deploy, `backend/db/validation/V__offers-validation.sql`: header bill offer = sum of line shares; offers and invoices belong to one company; branch offers never allow below cost; used offers still exist.
- `Down` refuses while any invoice carries an offer.

## Calculation design
**One pipeline for preview and save.** The POS preview (`/tax/preview`) knows neither the selling location nor the batches, and the browser does the MRP split itself. It therefore cannot apply a cost floor. A new `SalePricingPipeline` is extracted from `CreateSaleAsync` and used by both the save and a new `POST /sales/preview`. `/tax/preview` stays for purchases.

| Step | Work |
|---|---|
| 1 | Resolve customer, level, place of supply, tax rates and prices (as today) |
| 2 | Plan FIFO batches. The save holds the stock locks; the preview reads without locks |
| 3 | Load live offers once for the branch, level and time. One server timestamp is used for the whole request |
| 4 | Pick each line's best offer after the floor. A tie goes to the older offer |
| 5 | Add the manual line discount, then check the floor |
| 6 | Split by MRP; the offer amount splits like the manual discount |
| 7 | MRP check, on the price after line offer and manual line discount |
| 8 | Bill total including tax → best bill offer → manual bill discount → tax calculator |
| 9 | Compare with `expectedGrandTotal` |

- `TaxCalculator` gets an optional bill-offer amount, spread before the manual bill discount. When it is 0 the result is identical to today (AC23, golden tests).
- `OfferEvaluator` is a pure class in `Sellora.Domain/Offers`: no database and no clock, so the rules are unit-testable.
- Line floor: value before tax ≥ planned batch cost. For tax-inclusive prices the calculator confirms the reduced amount.
- If offers apply and the request has no `expectedGrandTotal`, the save is refused. The POS always sends it.
- A preview with a stock shortage still returns totals, with a warning, costing the missing quantity at the last batch's cost.
- "You saved" adds `OfferDiscount` on lines without an MRP and `BillOfferShare` on all lines. The checked price of an MRP line already includes its line offer.

## API contract
All under `api/v1`. Errors are 400 ProblemDetails with field keys; another branch's or company's offer is 404; a stale `version` is 409.

| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | `offers?status&branchId&kind&search&page` | `Offers.View` | | Paged list with derived status (Scheduled, Active, Expired) | |
| GET | `offers/{id}` | `Offers.View` | | Detail, allowed actions, `version` | 404 |
| POST | `offers` | `Offers.Manage` | Terms, targets, branches, levels | 201 detail, Draft | 400 |
| PUT | `offers/{id}` | `Offers.Manage` | Same + `version` | Detail; a branch offer returns to Pending | 400, 404, 409 |
| DELETE | `offers/{id}` | `Offers.Manage` | | 204; never-submitted drafts only | 404, 409 |
| POST | `offers/{id}/submit` | `Offers.Manage` | `version` | Company: Approved. Branch: Pending | 400, 409 |
| POST | `offers/{id}/approve` | `Offers.Approve` | `version` | Approved | 400 if ended, 409 |
| POST | `offers/{id}/reject` | `Offers.Approve` | `version`, `reason` | Rejected | 400, 409 |
| POST | `offers/{id}/pause`, `resume`, `end` | `Offers.Manage` | `version` | Detail | 404, 409 |
| POST | `sales/preview` | `Sales.Create` | The sale's customer, date, location, level, lines and bill discount | Tax breakdown, line offers, bill offer, `nextBillOffer { name, missingAmount }` | 400, 403 |

- `POST /sales`: request unchanged. The sale detail gains the offer snapshots.
- A company-level edit of a branch offer keeps it approved only when the editor also holds `Offers.Approve`.
- Responses never contain the cost, or say that a floor reduced an offer.
- Permissions: `Offers.View` and `Offers.Manage` branch-eligible, `Offers.Approve` company-only; seeded to Administrator only (P6).
- Notifications: `offer.approval-needed` (action item for approvers), `offer.approved`, `offer.rejected`.

## Screens
| Screen | Where | Who |
|---|---|---|
| Offers list, with a "Pending approval" filter | **Sales & Billing → Offers** (`/sales/offers`) | `Offers.View` |
| New / edit offer: type, value, targets, dates, days and hours, price levels, branches, plain-language summary | `/sales/offers/new`, `/sales/offers/:id/edit` | `Offers.Manage` |
| Offer detail: status, history, submit / approve / reject / pause / resume / end | `/sales/offers/:id` | `Offers.View` + the action's permission |
| "Offers applied" panel, line badges, "Add ₹X more for …" hint | New sale (POS) | `Sales.Create` |

- "Which items?" is one search box over categories, sub-categories, products and barcodes; Enter on a scanned barcode adds the product. Below it: the picked list (each removable, categories with their item count) and, with an empty search, browse by category with several ticks at once. Results are paged by the server, so it works for thousands of products. A `LineAmount` offer lists products only.
- A branch user does not see the branch picker or "Allow below cost"; the server sets or refuses both.
- Offers are not placed under Inventory → Pricing: `Inventory.Price` is company-only and branch admins create offers too.

## Delivery steps
| Step | Content | Check |
|---|---|---|
| 1 | Extract `SalePricingPipeline`, add `sales/preview`, move the POS to it. No offers yet | All existing sales tests and goldens unchanged |
| 2 | Migration, entities, validation SQL | PostgreSQL integration tests in CI |
| 3 | Offer lifecycle API, permissions, audit, notifications | AC10–AC14 |
| 4 | Evaluator, sale snapshots, returns, print | AC1–AC9, AC15–AC25 |
| 5 | Offers screens, POS panel, manuals | Vitest + browser check |
| 6 | Review and full verification | `/verify all`, code review |

Step 1 can be its own PR, so a refactor of the money path is not mixed with new behaviour.

## Decisions
- R5a-D1 (O5, owner, 2026-12-15): company users and branch admins both create offers; branch offers need company approval; company offers are self-approved; offers have a validity period; an offer can combine with a manual discount.
- R5a-D2 (roadmap): offers are snapshotted on invoice lines; returns reverse them proportionally; tax is on the price after discount.
- R5a-D3 (owner, 2026-12-28, OQ1): brand is left out of R5a; targets are products, categories and subcategories.
- R5a-D4 (owner, 2026-12-28, OQ2): best single offer per line, plus the best bill-value offer on top.
- R5a-D5 (owner, 2026-12-28, OQ3): offers stop at cost; a company user can mark an offer "allow below cost".
- R5a-D6 (owner, 2026-12-28, OQ4): each offer picks its price levels, Retail only by default.
- R5a-D7 (owner, 2026-12-28): requirements approved, including defaults P1–P6.
- R5a-D8 (owner, 2026-12-28): the owner reviews and confirms the prototype before implementation starts.
- R5a-D9 (owner, 2026-12-28): prototype and design confirmed; implementation may start.
- R5a-D10 (owner, 2026-12-28, DQ1): the floor of a bill-value offer is checked on the whole bill, not per line. Line offers keep the per-line floor.
- R5a-D11 (owner, 2026-12-28, DQ2): an offer that would go below cost is reduced to stop at cost, although the discounted price then equals the cost.
- R5a-D12 (owner, 2026-12-28): items are picked by search over category, sub-category and item, not from a full checkbox list. Barcode scan, picked list and browse by category are the lead's proposal; pasting a list of SKUs is left for later.
- R5a-D13 (lead, 2026-12-28): `POST /sales/preview` prices the cart as entered. Price permissions, the above-MRP reason and stock shortages are decided by the save, as before; the preview only marks above-MRP and short lines.
- R5a-D14 (lead, 2026-12-28, step 2): details added to the approved table design. The bill offer FK is `(CompanyId, BillOfferId)`, so an invoice can never point at another company's offer. Company offers cannot be `Pending` or `Rejected` (BR6). A target is unique per offer. `Offers` carries the branch read filter: another branch's offer is hidden, company offers stay visible. In a write request that filter covers every allowed branch, so the sale must select offers by the selling branch itself.
- R5a-D15 (lead, 2026-12-28, step 3): lifecycle details.
  - A "company user" holds the code company-wide **and** works in every branch, as for company prices (R3b-DQ1). A member limited to some branches acts for a branch even with a company role, so they cannot approve their own offers.
  - Another branch's offer is 404. A company offer a branch can see but tries to change is 403. Company drafts, and company offers that do not apply to the branch, are 404 for it.
  - An edit counts as a change of terms unless only the internal description changed. A rejected offer that is edited becomes a draft again.
  - A draft that was submitted once can be ended, not deleted, so its history stays.
  - Submitting and approving are refused once the end has passed (field `endsAt`).
  - `startsAt` and `endsAt` are branch wall-clock times; a value with a time zone is refused.
  - The list returns `counts` per status for the tabs, and each offer lists the `actions` the caller may take, so the screens need no rules of their own.
  - A branch user does not get the history of a company offer.
  - The item search for the picker (R5a-D12) comes with the screens in step 5.
- R5a-D16 (lead, 2026-12-28, step 4): calculation details.
  - The line offer is judged on the full price, then the manual discount is added. If the manual discount takes a line that has an offer below cost, preview and save are refused on that discount, without naming the cost.
  - A manual bill discount on a bill with offers may not take the whole bill below its cost. This check is skipped when an applied offer is marked "allow below cost".
  - The percent of a manual bill discount, and the company's maximum bill discount, work on the bill after the bill offer.
  - Bill charges do not count towards a bill offer's minimum.
  - A bill with offers can only be saved with `expectedGrandTotal`.
  - In a preview with too little stock, the whole line is costed at the newest batch's cost. The save refuses such a bill anyway.
  - Printed bills show the offer under its item and the bill offer as its own row. The "Disc" column includes the line offer, so rate x quantity - discount still gives the taxable value.
- R5a-D17 (lead, 2026-12-28): an A5 PDF invoice with the MRP column plus the HSN or discount column could not be created, with or without offers (older bug, found by the step 4 print tests). Those bills now use narrower columns and leave the tax amount to the tax summary. Other layouts are unchanged.
- AC25 measured 2026-12-28 (PostgreSQL 16, development container, median of 15): 50-line preview 54.5 ms without offers, 66.4 ms with 200 live offers.
- R5a-D18 (lead, 2026-12-28, step 5): screen details.
  - The picker reads `GET /api/v1/offers/items` (needs Offers.View and Offers.Manage, no inventory permission): one search over categories, subcategories, products, SKUs and barcodes, 30 products a page. Pasting a SKU list stays for later.
  - Changing the type to a flat amount drops picked categories and products without a unit; changing to a bill offer drops all picked items.
  - New Sale shows offers and the manual discount as separate rows. "You save" counts each rupee once: against the MRP where there is one, otherwise the offer, plus the bill offer.
  - If saving works but submitting fails, the offer stays as a draft, so a second try cannot create it twice.
- R5a-D19 (lead, 2026-12-28, step 6): two defects found by the final review and fixed, each with a test that fails without the fix.
  - `V__tax-sales-snapshot.sql` left offers out of its discount sums. It is a blocking check, so the first deploy after an offer was used would have been stopped.
  - A product used by an offer, whatever the offer's status, can no longer be deleted; deactivate it instead. A unit named by an offer keeps its pack size, like a unit with a price.
- R5a-D20 (lead, 2026-12-28, step 6): fixes from the independent code review.
  - A preview for a user without `Sales.PriceOverride` whose cart has a changed price or a line discount is priced without offers. The save refuses such a cart anyway; before, trying values showed where the cost is (BR19).
  - The "add X more" hint names only a bill offer that would give more than the one already on the bill.
  - In the item picker, a scan answered slower than the typing delay is no longer lost.
  - `V__tax-sales-snapshot.sql` also runs on a schema from before offers, as the migration tests need.
- R5a-D21 (owner-proxy OP-013, 2026-12-28, **provisional until the owner confirms**): the "or %" box of a New Sale line is a percentage of the price after the line's offer (BR14). The screen learns the offer from the preview, corrects the amount and allows the sale only once that amount has its own answer.

## Deployment notes
- Migrations: `20261228094649_AddOffers`, then `20261228094801_ValidateOfferConstraints`. Never rely on startup auto-migrate (D10).
- `AddOffers` touches the sales tables last, only with catalog changes (constant defaults, `NOT VALID` constraints), under `lock_timeout = 5s`: if it times out, re-run it. `ValidateOfferConstraints` scans both tables while sales continue, then builds two partial indexes, which blocks invoice writes while each is built. On a large database create them first with `CREATE INDEX CONCURRENTLY`; the migration then finds them.
- New permissions `Offers.View`, `Offers.Manage` and `Offers.Approve` are added by `R__seed-permissions.sql`. Only Administrators hold them; grant them to other roles afterwards (P6).
- Row counts and totals of existing invoices do not change. `V__offers-validation.sql` (O1 to O6) runs on every deploy and must return no rows.
- Rollback after the first offer is used: restore the pre-deploy snapshot. `Down` refuses.
- API and frontend ship together. A POS tab still open on the old build shows a total without offers, so its save is refused with the new total until the page is reloaded.
