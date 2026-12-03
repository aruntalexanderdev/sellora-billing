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
| OP-001 | 2026-12-03 18:15 | feature/print-documents · design gate | Approve design PD-D19…D26 (provisional now) | All DB/backend/frontend work for print-documents |
| OP-006 | 2026-12-03 18:15 | feature/print-documents · DOQ4b | Accept printing customer/product names from current masters (BR1 deviation) or add snapshot columns before P1 ships | P1 builders |

## Entries

### OP-001 — Design PD-D19…D26  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: schema/migration design + new permission + tax field
- Question: Approve the print-documents DB design and API contract?
- Choice: Marked provisional; no migration or code until the owner approves.
- Reasoning: store-user: n/a; developer: additive, lossless Down(), follows DocumentSequences/ICompanyOwned precedent; PD-D26 refactor is P4 only; risk: medium, reversible: yes
- Rejected: Approve outright → schema + RBAC + tax field need the owner
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: (a) PD-D23 lets all Masters.Edit holders change bank/UPI details printed on invoices (payment-diversion risk); (b) PD-D24 GST registration type decides invoice title.
- Status: pending-owner-review

### OP-002 — Vouchers deferred (DOQ1)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: trimming approved scope
- Question: Receipt/payment vouchers have no number and no BranchId — print them in P3?
- Choice: Defer vouchers out of P3; expenses stay printable; voucher types return 400.
- Reasoning: store-user: low loss; developer: BR5 branch check cannot be enforced, numbering change is out of scope; risk: low, reversible: yes
- Rejected: Derived reference from Id → unenforceable branch access
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Confirm deferral; voucher numbering as its own feature?
- Status: pending-owner-review

### OP-003 — GST registration level (DOQ2)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: tax rule
- Question: Branch-level GST registration type?
- Choice: Company-level only.
- Reasoning: developer: composition applies per PAN; nullable branch override can be added later; risk: low, reversible: yes
- Rejected: Branch override now → unneeded complexity
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Confirm no company spans several PANs.
- Status: pending-owner-review

### OP-004 — PrintSettings.Manage scope (DOQ3)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: permissions
- Question: Should branch admins edit their own print override?
- Choice: Company-only (most restrictive).
- Reasoning: store-user: head office controls headers; risk: low, reversible: yes (flag)
- Rejected: Branch-eligible → wider access to bank/UPI print details
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Whether branch admins should edit their override.
- Status: pending-owner-review

### OP-005 — Drop MRP toggle (DOQ4a)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DECIDE    Category: scope trimming
- Question: No MRP field exists — keep the ShowMrp toggle?
- Choice: Drop ShowMrp from UI and schema; keep "You saved" from saved list vs sold rate.
- Reasoning: store-user: a toggle that prints nothing confuses staff; risk: low, reversible: yes
- Rejected: Keep dead column
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Add back together with an MRP field.
- Status: pending-owner-review

### OP-006 — Name snapshots vs BR1 (DOQ4b)  (2026-12-03, feature/print-documents, design gate)
- Verdict: ESCALATE    Category: reinterpreting an owner rule
- Question: Lines/invoices have no product-name or customer name/GSTIN/address snapshot; print from current masters?
- Choice: None. Safe default if building: one name-resolver seam so snapshots can be added later.
- Reasoning: developer: SalesInvoice.cs:26 has only Customer; editing a customer GSTIN would change old B2B invoice reprints — tax-document integrity; risk: high
- Rejected: —
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Accept deviation for now, or add snapshot columns (additive) before P1 ships.
- Status: pending-owner-review

### OP-007 — UPI amount, watermarks, cancelled consignments (DOQ5)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DEFER    Category: money display / document validity
- Question: QR amount, which statuses watermark, cancelled consignments printable?
- Choice: QR = due amount, omitted when nothing due; cancelled consignments not printable; transfer challans in Draft/Requested/Approved/Rejected must not print clean (watermark REJECTED / NOT DISPATCHED, or block before Dispatched).
- Reasoning: store-user: prevents goods moving on a challan for a rejected/undispatched transfer; risk: medium, reversible: yes
- Rejected: Watermark only Cancelled (lead recommendation) → clean challans for undispatched transfers
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Choose watermarking vs blocking pre-dispatch challans.
- Status: pending-owner-review

### OP-008 — Send-back number (DOQ6)  (2026-12-03, feature/print-documents, design gate)
- Verdict: DECIDE    Category: display choice
- Question: What number prints on a send-back challan?
- Choice: <ConsignmentNo>-SB<Sequence> (printed only, nothing stored).
- Reasoning: store-user: traceable to the consignment; risk: low, reversible: yes
- Rejected: Return ShipmentNo → not always present
- Affected files/commits: docs/features/print-documents.md (uncommitted)
- Owner review note: Rule 55 expects consecutive challan serials — confirm a derived number is acceptable.
- Status: pending-owner-review

