# Card and bank transfer payments

status: reviewed
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: M (builds on UPI QR: `SalesPayments.Reference/Provider`, `PaymentReferenceClaims`, Bank-account rules)

## Problem
Card and bank transfer (NEFT/RTGS/IMPS) payments are recorded today with no proof: no approval code, no UTR, any account. The cashier can't match a sale to the EDC slip or the bank statement, and the same bank transfer can be booked against two invoices.

## Scope
**In:**
- Card payments entered by hand from the bank's EDC terminal (sale create/POS, add payment, refunds).
- Bank transfer payments with a UTR (sale create, add payment, refunds).
- Showing and searching the references (sale detail, sales payment report, cash/bank statement via `SourceReference`).
- An optional reference on supplier (purchase) payments made by card or bank transfer.

**Out (later):**
- An integrated card terminal (amount pushed to the EDC by API).
- MDR fees, the card clearing account and T+1 settlement reconciliation (version 2).
- Bank statement import and auto-matching.
- Uniqueness of supplier payment references.

## Business rules
1. **Card payment** (sale create/POS paid amount > 0, add payment): needs an active, usable **Bank** account (the settlement account) and an **approval code or RRN** — 4 to 12 letters or digits, stored upper-case. Card **last 4 digits** (exactly 4 digits) and **card network** (Visa, Mastercard, RuPay, Amex, Diners, Other) are optional. (CB-D1, CB-D2)
2. The full card number, expiry and CVV are never asked for or stored. A last-4 field that holds more than 4 digits is rejected.
3. A card approval code / RRN is **not** unique: approval codes repeat across days and terminals. (CB-D6, to confirm)
4. **Bank transfer payment** (sale create, add payment): needs an active, usable **Bank** account and a **UTR** — 6 to 22 letters or digits, stored upper-case. Optional **received on** date (not in the future, not before the invoice date). (CB-D4)
5. A bank transfer UTR is **unique among active payments of the company** (same claim table and advisory lock as UPI, `PaymentMethod = BankTransfer`). Reversing the payment frees the UTR. A UPI UTR and a bank transfer UTR with the same digits do not clash (claims are per method).
6. Card or bank transfer `paidAmount` above the grand total is rejected (no change is given back, as for UPI).
7. Amounts follow UPI-D19/D21: at most 2 decimal places, never rounded.
8. Card and bank transfer payments record the full amount into the Bank account (no MDR). (CB-D3)
9. The reference is copied to the money row's `SourceReference`, so the bank statement shows it.
10. **Refunds:** a refund by card or bank transfer needs a Bank account (like UPI-D27). Its reference (refund RRN / UTR) is optional, free text up to 50, not unique.
11. **Supplier payments:** a purchase payment by card or bank transfer takes an optional reference (up to 50), shown on the purchase and in the purchase payment report. No uniqueness.
12. A reference sent with a method that doesn't use it (e.g. a UTR on Cash) is ignored, as UPI-D22.
13. Existing payments keep their empty references; no backfill.

## Edge cases
- The same bank transfer split across two invoices by the customer: the UTR can be claimed once, so the second invoice is refused (open question Q1).
- A bank transfer recorded with the wrong UTR: reverse the payment (frees the UTR) and record it again.
- A card payment declined after the bill was saved: the cashier records nothing (the sale stays due).
- A branch user: the Bank account must be usable for the invoice's branch (FI-D22/FI-D59).

## Acceptance criteria
- AC1: Given a sale paid by Card with a Bank account and approval code `A1B2C3`, Then the payment is saved with reference `A1B2C3`, provider Manual, and the bank statement shows the reference.
- AC2: Given a Card payment with no approval code, or a Cash account, Then 400 on `Reference` / `AccountId` and nothing is saved.
- AC3: Given last 4 digits `12345` or `12a4`, Then 400 `CardLast4`.
- AC4: Given a Bank transfer with UTR `SBIN123456789012` and a Bank account, Then the payment is saved and the UTR is claimed.
- AC5: Given that UTR is already on an active bank transfer payment of the company, When another invoice uses it, Then 400 `Utr`.
- AC6: Given the first payment is reversed, Then the UTR can be used again.
- AC7: Given a UPI payment with UTR `123456789012`, When a bank transfer uses `123456789012`, Then it is accepted (different method).
- AC8: Given a POS sale by card, Then the cashier enters the approval code (and optionally last 4 / network) before saving; the printed bill shows the card network, last 4 and approval code.
- AC9: Given a refund by card or bank transfer without a Bank account, Then 400 `AccountId`; with a Bank account and an optional reference, it is saved.
- AC10: Given a purchase payment by bank transfer with reference `NEFT-778`, Then the purchase detail and the purchase payment report show it.
- AC11: The sales payment report search finds a payment by approval code or UTR.
- AC12: Two concurrent bank transfer payments with the same UTR on two invoices: one succeeds, the other gets 400 `Utr` (Postgres integration test).
- AC13: Old card and bank transfer payments (no reference) still list, print and reverse normally.

## Impact
DB: `SalesPayments` + `CardLast4`, `CardNetwork`, `ReceivedOn` (nullable); `PurchasePayments` + `Reference` (if not present); claims reuse `PaymentReferenceClaims`. · API: `CreateSale`/`AddSalePayment` gain `reference?`, `cardLast4?`, `cardNetwork?`, `receivedOn?` (`utr?` stays for UPI); purchase payment gains `reference?`. · UI: POS and sale detail payment panels, refund dialogs, purchase payment, reports. · Permissions: none new. · Reports: sales payment report columns/search; purchase payment report reference column.

## Open questions
Resolved: Q1 → CB-D5, Q2 → CB-D6, Q3 → CB-D7.

- Q1: A customer pays two invoices with one bank transfer (one UTR). Allow one UTR across several invoices of the **same customer** (claim per customer + amount total ≤ transfer amount), or require it on one invoice only? Recommendation: v1 one invoice per UTR; the cashier puts the full amount on one invoice or settles via customer receipt (FI funding). Revisit with "allocate a receipt to many invoices".
- Q2: Card approval code uniqueness (rule 3) — confirm not unique.
- Q3: Should the bill print the card details (network, last 4, approval code)? Recommendation: yes, like a card slip summary.

## Database design
One additive migration `AddCardBankTransferPaymentDetails` (after `20261203102609_AddPaymentReferenceClaimReleasedCheck`): nullable columns and CHECK constraints only; no backfill (rule 13).

**1. `SalesPayments`** (+3 nullable; `Reference varchar(50)` reused for card approval code/RRN, bank transfer UTR, refund reference): `CardLast4 character(4)`, `CardNetwork varchar(20)` (string enum `CardNetwork { Visa, Mastercard, RuPay, Amex, Diners, Other }`), `ReceivedOn date`. `CK_SalesPayments_UpiUtr` stays; new siblings:

| Name | SQL |
|---|---|
| `CK_SalesPayments_BankTransferUtr` | `"PaymentMethod" <> 'BankTransfer' OR "Kind" <> 'Payment' OR "Reference" IS NULL OR "Reference" ~ '^[A-Z0-9]{6,22}$'` |
| `CK_SalesPayments_CardReference` | `"PaymentMethod" <> 'Card' OR "Kind" <> 'Payment' OR "Reference" IS NULL OR "Reference" ~ '^[A-Z0-9]{4,12}$'` |
| `CK_SalesPayments_CardDetails` | `("CardLast4" IS NULL AND "CardNetwork" IS NULL) OR ("PaymentMethod" = 'Card' AND "Kind" = 'Payment')` |
| `CK_SalesPayments_CardLast4` | `"CardLast4" IS NULL OR "CardLast4" ~ '^[0-9]{4}$'` |
| `CK_SalesPayments_CardNetwork` | `"CardNetwork" IS NULL OR "CardNetwork" IN ('Visa','Mastercard','RuPay','Amex','Diners','Other')` |
| `CK_SalesPayments_ReceivedOn` | `"ReceivedOn" IS NULL OR ("PaymentMethod" = 'BankTransfer' AND "Kind" = 'Payment')` |

"Received on ≥ invoice date" is checked by the service. No new index (report search is a `LIKE '%…%'`).

**2. `PurchasePayments`** + `Reference varchar(50)` (nullable). `CK_PurchasePayments_Reference`: `"Reference" IS NULL OR ("Kind" = 'Payment' AND "PaymentMethod" IN ('Card','BankTransfer'))`. Not unique.

**3. `PaymentReferenceClaims`**: no change. Bank transfer payments claim with `PaymentMethod = 'BankTransfer'`; `IX_PaymentReferenceClaims_Active` and the method-keyed advisory lock already make UPI and bank transfer UTRs independent (AC7); release on reversal works unchanged (AC6). Card references are never claimed (CB-D6).

**4. `FinancialTransactions`**: no change; sales already copy the reference to `SourceReference`; purchase payments do the same.

**Service notes**: `PaymentExtras` gains card fields and `ReceivedOn`; `Provider = Manual` on every new card/bank transfer payment; `PaymentReferences` gains `NormalizeBankUtr`, `NormalizeCardReference`, `NormalizeCardLast4` (trim + upper-case, reject spaces/hyphens); duplicate message names the method (field stays `Utr`); `LoadUpiAccountAsync` → `LoadBankAccountAsync(method)`; `EnsureRefundAccountAsync` requires a Bank account for Upi, Card and BankTransfer. Money in → no balance check.

**Validation SQL** `backend/db/validation/V__card-bank-transfer-payments-validation.sql` (warn, 0 rows): C1 card/bank transfer payments after deploy without reference or not on a Bank account; C2 bank transfer payment without claim; C3 card details / ReceivedOn on the wrong rows; C4 ReceivedOn before invoice date or after created + 1 day; C5 `SourceReference` ≠ `Reference`; C6 purchase reference on wrong method/kind. Pre-migration: count card/bank transfer rows with a `Reference` not matching the new patterns (expected 0, else the CK fails). Row counts of `SalesPayments`, `PurchasePayments`, `PaymentReferenceClaims`, `FinancialTransactions` unchanged.

**Rollback**: `Down()` drops 7 constraints and 4 columns; after go-live restore the snapshot + previous build (D10). An app-only rollback is safe (old build ignores the new columns; uniqueness pauses).

**Integration tests**: AC12 races (two AddPayments, CreateSale vs AddPayment, index backstop → `Utr`); AC7 cross-method claims; AC6 release and reuse; CK accept/reject matrix and name check; migration Up/Down with existing rows and clean validation.

## API contract
| Method | Route | Permission | Request (additions) | Response | Errors |
|---|---|---|---|---|---|
| POST | /api/v1/sales | Sales.Create | `reference?` (Card), `cardLast4?`, `cardNetwork?`, `receivedOn?`; `utr?` also for BankTransfer | unchanged | paid > 0: 400 `AccountId`, `Reference`, `Utr`, `CardLast4`, `CardNetwork`, `ReceivedOn`, `PaidAmount` (> grand total, > 2 dp) |
| POST | /api/v1/sales/{id}/payments | Sales.Receive | same | sale detail | same + `Amount`, `ExpectedDue`, `Status` |
| POST | sale refunds, return refunds | existing | unchanged | unchanged | 400 `AccountId` for Card/BankTransfer without a Bank account |
| POST | /api/v1/purchases, /purchases/{id}/payments | existing | `reference?` (≤ 50; kept only for Card/BankTransfer) | detail | — |
| GET | /reports/accounts/sales-payments | Reports.Accounts | search already matches `Reference` | rows + `cardLast4`, `cardNetwork`, `receivedOn` | — |
| GET | /reports/accounts/purchase-payments | Reports.Accounts | search also matches `Reference` | rows + `reference` | — |

- `utr` = a bank UTR that must be unique (Upi: 12 digits; BankTransfer: 6–22 letters/digits); duplicate error field `Utr`. `reference` = a non-unique reference (card approval/RRN, refund, supplier payment). Fields a method doesn't use are ignored (UPI-D22).
- `SalesPaymentDto` gains `CardLast4?`, `CardNetwork?`, `ReceivedOn?`; `PurchasePaymentDto` and the payment report row gain what they need.
- Validation order: (add payment) `Status`, branch → (create) `PaidAmount` dp → `AccountId` → `Reference`/`Utr` → `CardLast4`, `CardNetwork`, `ReceivedOn` (≤ today + 1, ≥ invoice date) → amount checks → claim under advisory lock (`Utr`).
- Printing (CB-D7): the sale detail's payment table prints `{network} •••• {last4} · Appr {reference}` for card and `UTR {reference}` (+ received on) for bank transfer.

**Risks**: breaking for other clients (card/bank transfer without Bank account and reference → 400; a company with no Bank account can't take card sales — UI explains, release note). Cancelling a sale does not free a bank transfer UTR until its payment is reversed (as UPI).

## Decisions
- CB-D1 (owner, 2026-12-03): card payments are captured by hand from the bank's EDC terminal; no terminal integration in v1.
- CB-D2 (owner, 2026-12-03): a card payment requires a Bank account and an approval code or RRN; last 4 digits and card network are optional; the full card number is never stored.
- CB-D3 (owner, 2026-12-03): MDR, card clearing account and settlement reconciliation are v2; v1 records the full amount into the Bank account.
- CB-D4 (owner, 2026-12-03): a bank transfer requires a Bank account and a UTR (6–22 letters/digits), unique among active payments of the company via `PaymentReferenceClaims`.
- CB-D5 (owner, 2026-12-03, Q1): one bank transfer UTR goes on one invoice only in v1; allocating one receipt to many invoices is a later feature.
- CB-D6 (owner, 2026-12-03, Q2): card approval codes / RRNs are not unique.
- CB-D7 (owner, 2026-12-03, Q3): the printed bill shows the card network, last 4 digits and approval code when entered.
- CB-D8 (owner, 2026-12-03): the bank transfer UTR travels in `utr` (as UPI); `reference` carries non-unique references (card approval/RRN, refunds, supplier payments).
- CB-D9 (owner, 2026-12-03): supplier payment references apply to purchase create (initial payment) and add-payment, for Card and BankTransfer; no Bank-account rule on purchases; purchase refunds out of v1.
- CB-D10 (owner, 2026-12-03): `ReceivedOn` is information only; payment and ledger dates are unchanged.
- CB-D11 (owner, 2026-12-03): references with spaces, hyphens or other separators are rejected, never stripped.
- CB-D12 (lead): an invalid `cardNetwork` fails JSON binding (`$.cardNetwork`), as other enums.
- CB-D13 (lead, review, owner away): UPI also shows the "no bank account" explanation (payment and refund) instead of an empty picker, with a UPI-specific message; consistent with CB/UPI Bank-only rules. Easy to revert (frontend only).
- CB-D14 (lead): the purchase `reference` stays free text up to 50 characters (rule 11 / CB-D9), no format rule.

## Deployment notes
- Breaking for other clients: card and bank transfer payments without a Bank account and reference get 400. API and frontend ship together.
