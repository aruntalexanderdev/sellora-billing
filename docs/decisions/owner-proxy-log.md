# Owner-proxy decision log

Decisions taken by the `owner-proxy` agent while the owner was offline (see `.claude/rules/owner-away.md`).
Newest at the bottom. The owner reviews each entry and sets **Status** to `✔ accepted` or `✘ reversed — <note>`.
The proxy reads this file before answering, so a reversal note works as guidance for future decisions.

## Template

```
### OP-<NNN> — <short title>  (<YYYY-MM-DD>, <branch / phase / feature>)
- Verdict: DECIDE | DEFER | ESCALATE    Category: <authority-matrix row>
- Question: <one line>
- Choice: <option taken / safe default / none>
- Reasoning: store-user: <…>; developer: <…>; risk: <low|medium|high>, reversible: <yes|no>
- Rejected: <option → reason>
- Affected files/commits: <paths or sha, if any>
- Owner review note: <what to double-check>
- Status: pending-owner-review
```

## Waiting for owner

Items escalated (or blocked by a hard limit) while the owner was offline. The owner answers them at the start of the working day; the lead removes an item once it is answered and notes the answer in the matching entry.

| Ref | Date (IST) | Branch / phase | What needs the owner | Work paused |
|---|---|---|---|---|
| _none_ | | | | |

## Entries

### OP-001 — Design PD-D19…D26  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: schema/migration design + new permission + tax field
- Question: Approve the print-documents DB design and API contract?
- Choice: Marked provisional; no migration or code until the owner approves.
- Reasoning: store-user: n/a; developer: additive, lossless Down(), follows DocumentSequences/ICompanyOwned precedent; PD-D26 refactor is P4 only; risk: medium, reversible: yes
- Rejected: Approve outright → schema + RBAC + tax field need the owner
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: (a) PD-D23 lets all Masters.Edit holders change bank/UPI details printed on invoices (payment-diversion risk); (b) PD-D24 GST registration type decides invoice title.
- Status: ✔ accepted — owner approved design 2026-12-04

### OP-002 — Vouchers deferred (DOQ1)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: trimming approved scope
- Question: Receipt/payment vouchers have no number and no BranchId — print them in P3?
- Choice: Defer vouchers out of P3; expenses stay printable; voucher types return 400.
- Reasoning: store-user: low loss; developer: BR5 branch check cannot be enforced, numbering change is out of scope; risk: low, reversible: yes
- Rejected: Derived reference from Id → unenforceable branch access
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Confirm deferral; voucher numbering as its own feature?
- Status: ✔ accepted (owner, 2026-12-07)

### OP-003 — GST registration level (DOQ2)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: tax rule
- Question: Branch-level GST registration type?
- Choice: Company-level only.
- Reasoning: developer: composition applies per PAN; nullable branch override can be added later; risk: low, reversible: yes
- Rejected: Branch override now → unneeded complexity
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Confirm no company spans several PANs.
- Status: ✔ accepted (owner, 2026-12-07)

### OP-004 — PrintSettings.Manage scope (DOQ3)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: permissions
- Question: Should branch admins edit their own print override?
- Choice: Company-only (most restrictive).
- Reasoning: store-user: head office controls headers; risk: low, reversible: yes (flag)
- Rejected: Branch-eligible → wider access to bank/UPI print details
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Whether branch admins should edit their override.
- Status: ✔ accepted (owner, 2026-12-07)

### OP-005 — Drop MRP toggle (DOQ4a)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DECIDE    Category: scope trimming
- Question: No MRP field exists — keep the ShowMrp toggle?
- Choice: Drop ShowMrp from UI and schema; keep "You saved" from saved list vs sold rate.
- Reasoning: store-user: a toggle that prints nothing confuses staff; risk: low, reversible: yes
- Rejected: Keep dead column
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Add back together with an MRP field.
- Status: ✔ accepted (owner, 2026-12-07)

### OP-006 — Name snapshots vs BR1 (DOQ4b)  (2026-12-03, feature/print-documents, design gate)
- Verdict: ESCALATE    Category: reinterpreting an owner rule
- Question: Lines/invoices have no product-name or customer name/GSTIN/address snapshot; print from current masters?
- Choice: None. Safe default if building: one name-resolver seam so snapshots can be added later.
- Reasoning: developer: SalesInvoice.cs:26 has only Customer; editing a customer GSTIN would change old B2B invoice reprints — tax-document integrity; risk: high
- Rejected: —
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Accept deviation for now, or add snapshot columns (additive) before P1 ships.
- Status: ✔ answered — owner: add snapshot columns (no BR1 deviation) 2026-12-04

### OP-007 — UPI amount, watermarks, cancelled consignments (DOQ5)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: money display / document validity
- Question: QR amount, which statuses watermark, cancelled consignments printable?
- Choice: QR = due amount, omitted when nothing due; cancelled consignments not printable; transfer challans in Draft/Requested/Approved/Rejected must not print clean (watermark REJECTED / NOT DISPATCHED, or block before Dispatched).
- Reasoning: store-user: prevents goods moving on a challan for a rejected/undispatched transfer; risk: medium, reversible: yes
- Rejected: Watermark only Cancelled (lead recommendation) → clean challans for undispatched transfers
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Choose watermarking vs blocking pre-dispatch challans.
- Status: ✔ accepted (owner, 2026-12-07)

### OP-008 — Send-back number (DOQ6)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DECIDE    Category: display choice
- Question: What number prints on a send-back challan?
- Choice: <ConsignmentNo>-SB<Sequence> (printed only, nothing stored).
- Reasoning: store-user: traceable to the consignment; risk: low, reversible: yes
- Rejected: Return ShipmentNo → not always present
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Rule 55 expects consecutive challan serials — confirm a derived number is acceptable.
- Status: ✔ accepted (owner, 2026-12-07)

### OP-009 — Cash-bank print: unreconciled count of a hidden account  (2026-12-04, feature/print-documents-p4b, P4b)
- Verdict: DECIDE    Category: UX / display inside an approved spec (P4 design: cash-bank hidden figures "—", FI-D12; AC43)
- Question: For a shared account the user may not see, print the unreconciled count as "—" or as 0 (the screen's placeholder)?
- Choice: (a) "—" (as built).
- Reasoning: store-user: "0 unreconciled" on a filed printout reads as fully reconciled; "—" beside the hidden balances reads as hidden, which is true; developer: the screen's 0 is a `?? 0` fallback, not a count; the dash keys off the same FI-D12 hiding, no extra exposure; risk: low, reversible: yes
- Rejected: (b) 0 → prints a placeholder as a real figure.
- Affected files/commits: backend/src/Sellora.Api/Reports/ReportPrintMappers.cs (cash-bank mapper), PR #85
- Owner review note: should the screen also show "—" for this count? A small separate task; it would intentionally change the screen JSON golden.
- Status: ✔ accepted (owner, 2026-12-04)

### OP-010 — Profit print: no row cap  (2026-12-04, feature/print-documents-p4b, P4b)
- Verdict: DECIDE    Category: implementation choice inside an approved spec (PD-D51; profit is "summary only")
- Question: Apply Printing:ReportMaxRows to the profit print, which prints no rows?
- Choice: (a) no cap (as built).
- Reasoning: store-user: a one-page month-end summary refused for "too many invoices" is pointless; developer: PD-D51 prevents huge PDFs, absent here; sums now run in SQL so memory does not grow with volume; risk: low, reversible: yes
- Rejected: (b) cap on invoice count → turns a rendering limit into a data limit.
- Affected files/commits: backend/src/Sellora.Api/Reports/TradeReportQueries.cs (profit SQL sums), ReportPrintRunner.cs, PR #85
- Owner review note: the profit sums moved to SQL touch money figures; confirm the profit golden and the Postgres profit test are green in CI before merging.
- Status: ✔ accepted (owner, 2026-12-04)

### OP-011 — Cash-flow print: month rows don't add up to the totals  (2026-12-04, feature/print-documents-p4b, P4b)
- Verdict: DECIDE    Category: report layout / copy
- Question: Month rows exclude transfers, funding and manual reversals, so they don't sum to the summary: total them, or note it?
- Choice: (a) no month total row, plus a note explaining the exclusion (as built).
- Reasoning: store-user: two different totals on one page look like a bug; developer: print mirrors the screen query, no figures change; risk: low, reversible: yes
- Rejected: (b) month total row → conflicting totals; (c) include all types in month rows → changes the screen's money figures, outside a print phase.
- Affected files/commits: backend/src/Sellora.Api/Reports/ReportPrintMappers.cs (cash-flow mapper), PR #85
- Owner review note: whether the cash-flow month rows should include transfers/funding is a screen business question; raise as its own task if wanted.
- Status: ✔ accepted (owner, 2026-12-04)

### OP-012 — Cancelled documents in purchase (and sales) report totals  (2026-12-04, feature/print-documents-p4b, P4b)
- Verdict: DEFER    Category: money / report business rule (existing screen behaviour)
- Question: Purchase totals include cancelled purchases, as the screen does (sales likewise since P4a). Change it in P4b?
- Choice: safe default: keep the screen behaviour and the explanatory note on the print; no change in P4b.
- Reasoning: store-user: inflated totals can mislead input-tax reconciliation, so the note is the minimum safeguard; developer: changing it breaks the screen goldens (AC45) and widens a print-only phase; risk: medium, reversible: yes
- Rejected: fix inside P4b → changes a money report under a print feature without owner approval.
- Affected files/commits: purchases and sales print mapper notes (PR #84, #85)
- Owner review note: decide whether sales and purchase report totals should exclude cancelled documents, as the tax reports already do; if yes, one S/M task for both.
- Status: ✔ accepted (owner, 2026-12-04)

> 2026-12-07 19:15 IST — owner answered the parked item "PR #97 → claude_dev": deploy #97 together with the global-search categories change (#98). The one-off SQL from the #97 description is run by the owner after the deploy.

### OP-013 — "or %" line discount on an item with an offer  (2026-12-28, feature/r5a-offers-db, R5a step 6)
- Verdict: DEFER    Category: pricing rule
- Question: With a line offer, is the "or %" box at New Sale a percent of the full price or of the price after the offer?
- Choice: Percent of the price after the offer (provisional). ₹100 item, 10% offer, 10% typed: ₹81, not ₹80. Typed amounts are unchanged.
- Reasoning: store-user: "10% off, then another 10%" gives ₹81, matches the bill percent and never gives away more; developer: BR14 (approved, R5a-D7) works on the result of the step before, screen-only change; risk: medium, reversible: yes (bills saved meanwhile keep their amounts)
- Rejected: Percent of the full price with clearer wording → departs from BR14 and from how the bill percent works (R5a-D16)
- Affected files/commits: `frontend/src/app/features/sales/pos/pos.ts`, `pos.html`, `shared/money/money.ts`, `pos-billing.md`; its own commit, so it can be reverted alone
- Owner review note: Confirm ₹81. BR14 has no percent example, and R5a-D16 is a lead decision, not yours.
- Status: ✔ accepted (owner, 2026-12-29)
