# UPI QR payments (Level 1: self-generated UPI intent QR)

status: design-approved
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

## Problem
`PaymentMethod.Upi` is only a label. There is no VPA configuration, no QR for the customer to scan, no confirmation step and no place to store the bank reference (UTR). `SalesPayment` has no reference field, so a cashier cannot prove which bank credit settled which invoice, duplicate or wrong UTRs go unnoticed, and receipts cannot show the UTR. Payments also carry only an optional `AccountId`, so UPI money is not tied to the bank account that actually received it.

## Scope
**In:**
- UPI VPA and payee name on Bank-kind financial accounts (`UpiVpa`, `UpiPayeeName`).
- UPI payment attempt with `Status` (Pending, Confirmed, Expired, Cancelled) and `Provider` (Manual only now).
- Self-generated UPI intent QR: `upi://pay?pa=<VPA>&pn=<payee>&am=<amount>&cu=INR&tr=<invoiceNo>&tn=<invoiceNo>`, rendered client-side with the `qrcode` npm package.
- Manual confirmation by the cashier with a mandatory 12-digit UTR; per-company uniqueness among active UPI payments.
- QR flow on POS (bill first, then QR) and on sale detail "Add payment" (credit customers paying later).
- VPA snapshot, UTR and provider stored on the resulting payment; UTR shown on receipt/print and sale detail.

**Out:**
- Level 2: gateway dynamic QR and webhook auto-confirmation (Razorpay, PhonePe, Paytm, Cashfree, Pine Labs). Only the status + provider model must allow it later.
- Card approval code / last 4 and bank-transfer UTR with pending-until-reconciled: future, will reuse the same reference + status model; not built here.
- Purchase-side UPI payments (paying suppliers), bank statement reconciliation, GST/e-invoice changes.
- UPI refunds through the QR (see open question on recording a UTR on refund).
- New packages other than `qrcode` (FI-D10 still applies).

## Business rules
1. Only accounts of kind Bank may hold a `UpiVpa`/`UpiPayeeName`; Cash accounts reject them (400). A VPA is optional on a bank account; an account without a VPA cannot be used for the QR flow.
2. UPI QR money goes into the bank account holding the VPA. Account scope follows FI-D59/FI-D22: a branch account only for that branch's documents by a member who may access the branch; a company-level account only by a member covering every branch (else 400 `AccountId`). Company-level balance visibility stays per FI-D12.
3. The QR is generated only for the sale's real invoice number (UPI-D4): the sale exists first, unpaid/due.
4. QR amount must be > 0 and <= the sale's current due amount, in INR with two decimals.
5. The QR shows the amount, the invoice number and the payee name (`UpiPayeeName`) to the customer.
6. A UPI payment attempt starts Pending. Pending -> Confirmed (cashier enters UTR), Pending -> Cancelled (cashier), Pending -> Expired (time-out). Confirmed, Expired and Cancelled are terminal.
7. Confirming requires a UTR of exactly 12 digits. The UTR is unique per company among active UPI payments; a duplicate is refused with 400 (`Utr`). A reversed/cancelled payment frees its UTR ("active" = not reversed).
8. Confirming creates the sale payment (method Upi, the account holding the VPA) and stores on it: UTR, provider (Manual), and a snapshot of the VPA and payee name used. Money coming in is never refused for balance (FI-D59).
9. Changing a VPA later never alters existing payments or attempts; history keeps the VPA snapshot.
10. An abandoned QR (Pending, expired or cancelled) creates no payment and leaves the invoice due and visible.
11. A confirmed payment follows the existing payment-reversal rules; reversing it frees the UTR.
12. Partial UPI payments are allowed within rule 4; several attempts per sale may exist over time, only one Pending at a time per sale; a new QR cancels the previous Pending attempt (UPI-D8). A Pending attempt expires 15 minutes after creation, checked when it is read or confirmed (UPI-D7, UPI-D9).

13. UPI without the QR (UPI-D14): a UPI payment may also be recorded directly (static printed QR, or no VPA set up yet). It still needs a Bank-kind account and a valid, unique UTR (rules 7 and 2); no attempt is created and the VPA snapshot stays empty.
14. A UPI refund may carry an optional free-text reference, without uniqueness; refunds never use the QR (UPI-D10).

## Edge cases
- Customer pays but cashier closes the dialog: invoice stays due; cashier reopens "Add payment" and confirms with the UTR from the bank app/SMS.
- Same UTR entered for two invoices: second refused (400).
- UTR with letters, spaces or fewer/more than 12 digits: refused (400).
- Sale paid by another method (or partially) while a QR is Pending: confirm re-checks amount <= current due; otherwise refused (400) and the attempt stays Pending/can be cancelled.
- Sale cancelled or fully paid while an attempt is Pending: attempt can no longer be confirmed.
- VPA edited or removed after a QR was shown: Pending attempts keep their snapshot; confirmation still posts to the snapshot account. A VPA removed from the account blocks new QRs only.
- Account deactivated or no longer in the user's scope between QR and confirm: confirm refused (400 `AccountId`).
- Two cashiers confirm the same attempt: one wins; second gets a clear conflict error (no double payment).
- Offline browser: QR still renders (client-side); confirmation needs the API.
- Amount with more than 2 decimals: refused, never rounded silently.
- Branch account of branch A used for a sale of branch B: refused (FI-D59).

## Acceptance criteria
- AC1: Given a Bank account When an authorised user sets `UpiVpa` and `UpiPayeeName` Then they are saved and returned with the account.
- AC2: Given a Cash account When a VPA is set Then the request is refused (400) and nothing is saved.
- AC3: Given a branch bank account with its own VPA and a company-level one with another When QRs are generated for each branch's sales Then each QR uses the VPA of the account allowed for that sale's branch.
- AC4: Given an unpaid sale with due 500.00 When the cashier chooses UPI QR for 500.00 Then a Pending attempt (provider Manual) is created and a QR with `pa`, `pn`, `am=500.00`, `cu=INR`, `tr` and `tn` = invoice number is shown with amount, invoice number and payee name.
- AC5: Given the same sale When the QR amount is 0, negative or above the due amount Then the request is refused (400) and no attempt is created.
- AC6: Given a Pending attempt When the cashier enters a valid 12-digit UTR and confirms Then the attempt becomes Confirmed, a sale payment (Upi, the VPA's account) is created with UTR, provider and VPA snapshot, and the sale's due is reduced.
- AC7: Given a Pending attempt When the UTR is not exactly 12 digits Then confirmation is refused (400 `Utr`) and the attempt stays Pending.
- AC8: Given a UTR already used by an active UPI payment in the company When it is entered for another attempt Then confirmation is refused (400) with no payment created.
- AC9: Given a confirmed UPI payment is reversed When the same UTR is entered again Then it is accepted.
- AC10: Given the POS When the cashier completes an order for UPI Then the sale is first saved as due with its real invoice number, then the QR is shown, and on confirm the payment is added.
- AC11: Given the POS QR is closed without confirming When the cashier views the sale Then the invoice exists with its full due amount and no payment.
- AC12: Given sale detail of a credit sale with due > 0 When "Add payment" is used with method UPI Then the same QR + UTR confirmation flow is offered.
- AC13: Given a Pending attempt past its expiry When the cashier tries to confirm Then it is Expired and confirmation is refused; a new QR can be generated.
- AC14: Given a Pending attempt When the cashier cancels it Then it is Cancelled, no payment exists and the due is unchanged.
- AC15: Given the account VPA is changed after a payment was confirmed When the payment, receipt or sale detail is viewed Then the originally used VPA and payee name are shown, not the new ones.
- AC16: Given a confirmed UPI payment When the receipt or print is produced Then the UTR is printed.
- AC17: Given a user outside the account's scope (FI-D59/FI-D22) When they request a QR or confirm for that account Then the request is refused (400 `AccountId`).
- AC18: Given an account without a VPA When UPI QR is chosen Then the UI explains no VPA is configured and the API refuses (400).
- AC19: Given two confirmations of one attempt at the same time When both run Then exactly one payment is created.
- AC21: Given a sale and a Bank account without a VPA When a UPI payment is added directly with a valid unused UTR Then it is saved (no attempt, no VPA snapshot); without a UTR, or with a Cash account, it is refused (400).
- AC22: Given UPI payments with UTRs When the sales payment list is searched by a UTR Then the matching payment is found.
- AC23: Given a UPI refund When an optional reference is entered Then it is stored and shown; the same reference may repeat.
- AC20: Given existing Upi payments created before this feature When they are listed Then they still display (no UTR, no snapshot) and nothing is changed.

## Impact
DB: new nullable `UpiVpa`, `UpiPayeeName` on `FinancialAccounts`; new UPI attempt table (status, provider, amount, VPA snapshot, expiry, sale, account); new nullable reference (UTR), provider and VPA snapshot on `SalesPayments`; unique index per company on active UTRs; additive only, no backfill of old payments.
API: financial-account create/update/read gain VPA fields; new endpoints to create, confirm and cancel a UPI attempt; payment DTOs expose UTR/provider/VPA snapshot; `/financial-accounts/options` indicates VPA presence.
UI: bank account form (VPA fields); POS (bill first, then QR dialog); sale detail "Add payment" with QR dialog + UTR input; receipt/print and sale detail show UTR; `qrcode` npm dependency (MIT, approved UPI-D5).
Permissions: reuse existing sales-payment and cash/bank permissions; setting a VPA needs the existing account-edit permission. No new permission (UPI-D12).
Reports: payment lists and receipts show UTR; the sales payment list is searchable by UTR (UPI-D11). No new report.

## Open questions
None open. All nine were answered by the owner on 2026-12-03, see UPI-D7…D15.

## Database design
One additive migration `AddUpiQrPayments` (after `20261202095606_AddPushSubscriptions`); no backfill, no existing row changes. `SalesPayments` has no `CompanyId` and is append-only (the account lives on its `FinancialTransaction`), so UTR uniqueness uses a small claim table instead of an index on `SalesPayments`.

**1. `FinancialAccounts`** (+2 nullable): `UpiVpa varchar(255)` (stored trimmed, lowercased), `UpiPayeeName varchar(100)`. `CK_FinancialAccounts_Upi`: both set or both null, and only on `Kind = 'Bank'`. Filtered unique index `(CompanyId, UpiVpa) WHERE UpiVpa IS NOT NULL` (pending DQ2).

**2. `UpiPaymentAttempts`** (new, `ICompanyOwned`): `Id`, `CompanyId`, `SalesInvoiceId` (composite FK to `SalesInvoices(CompanyId, Id)`, Restrict), `AccountId` (composite FK to `FinancialAccounts(CompanyId, Id)`, Restrict), `Provider varchar(20)` (`PaymentProvider { Manual }`), `Status varchar(20)` (`Pending, Confirmed, Expired, Cancelled`), `Amount numeric(18,2) > 0`, `PayeeVpa`/`PayeeName` snapshot, `ExpiresAt` (created + 15 min), `ConfirmedSalesPaymentId` (unique FK, Restrict), `ConfirmedAt/ByUserId`, `ClosedAt/ByUserId`, `CreatedAt/ByUserId`.
- `CK_UpiPaymentAttempts_Confirmed`: Confirmed ⇔ `ConfirmedSalesPaymentId` set. `CK_UpiPaymentAttempts_Closed`: Cancelled/Expired ⇔ `ClosedAt` set.
- `IX_UpiPaymentAttempts_SalesInvoiceId_Pending` UNIQUE `(SalesInvoiceId) WHERE Status = 'Pending'` (UPI-D8).
- A new QR, under the invoice lock, first marks the previous Pending attempt Expired (past `ExpiresAt`) or Cancelled and saves, then inserts the new one, in one transaction.

**3. `SalesPayments`** (+4 nullable; old rows stay NULL, AC20): `Reference varchar(50)` (UTR, or refund reference UPI-D10), `Provider varchar(20)` (Manual on every new UPI payment), `UpiVpa`/`UpiPayeeName` snapshot (QR payments only). `CK_SalesPayments_UpiUtr`: a UPI payment's reference is 12 digits. `CK_SalesPayments_UpiSnapshot`: snapshot both/neither, UPI only. Index on `Reference` (UPI-D11). The attempt points to the payment, not the reverse (no FK cycle).

**4. `PaymentReferenceClaims`** (new, `ICompanyOwned`): `CompanyId`, `PaymentMethod`, `Reference`, `SalesPaymentId` (unique FK), `ReleasedAt`, `ReleasedBySalesPaymentId`, `CreatedAt`. UNIQUE `(CompanyId, PaymentMethod, Reference) WHERE ReleasedAt IS NULL`. Every new UPI payment inserts a claim; reversing the payment stamps `ReleasedAt` (AC9). Two invoices racing on one UTR: an advisory lock on (company, UTR) before the check, with the unique index as backstop (unique violation → 400 `Utr`). Generic over payment method, so bank-transfer UTR can reuse it (UPI-D13).

**5. `FinancialTransactions`**: no schema change; the UTR is copied into the existing `SourceReference` for UPI entries, so cash/bank statements and reconciliation can find it.

**Validation SQL** (0 rows expected): VPA on a non-Bank account; duplicate active claims; an active claim on a reversed payment or a claim/payment reference mismatch; UPI payments created after deploy without UTR, claim or Bank account; confirmed attempts whose payment differs in amount/account/VPA. Plus row counts of `SalesPayments`, `FinancialAccounts`, `FinancialTransactions` unchanged by the migration.

**Rollback**: `Down()` drops the two tables and six columns; after go-live UTRs/VPAs captured would be lost, so roll back by restoring the pre-deploy snapshot plus previous build (D10).

## API contract
| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| POST, PUT | /api/v1/financial-accounts[/{id}] | CashBank.Manage | existing + `upiVpa?`, `upiPayeeName?` (null clears both) | account DTO + `upiVpa`, `upiPayeeName` | 400 `UpiVpa` (not Bank, bad format, duplicate), 400 `UpiPayeeName` |
| GET | /api/v1/financial-accounts[/{id}] | CashBank.View | — | + `upiVpa`, `upiPayeeName` | — |
| GET | /api/v1/financial-accounts/options | authenticated | — | + `hasUpiVpa` | — |
| POST | /api/v1/sales/{id}/upi-attempts | Sales.Receive | `{ accountId, amount, expectedDue? }` + Idempotency-Key | 201 `UpiPaymentAttemptDto` | 400 `AccountId` (scope, inactive, not Bank, no VPA), `Amount` (≤0, >due, >2 dp), `ExpectedDue`, `Status` (cancelled, paid, base currency not INR); 404 |
| GET | /api/v1/sales/{id}/upi-attempts[?status=Pending], /{attemptId} | Sales.Receive | — | attempt(s); past expiry shown as Expired (computed, not written) | 404 |
| POST | /api/v1/sales/{id}/upi-attempts/{attemptId}/confirm | Sales.Receive | `{ utr }` + Idempotency-Key | 200 sale detail (payments with UTR) | 400 `Utr` (format, duplicate), `Amount` (> current due), `AccountId`, `Status`; 409 not Pending; 404 |
| POST | /api/v1/sales/{id}/upi-attempts/{attemptId}/cancel | Sales.Receive | — | 200 attempt | 409 not Pending; 404 |
| POST | /api/v1/sales | Sales.Create | existing + `utr?` | unchanged | method Upi with paid > 0: 400 `AccountId` (missing/not Bank), `Utr` (missing/format/duplicate) |
| POST | /api/v1/sales/{id}/payments | Sales.Receive | existing + `utr?` | unchanged | same UPI rules; 400 `Amount` > 2 dp |
| POST | sale refunds, return refunds | existing | existing + `reference?` (≤50, not unique) | unchanged | — |
| GET | /api/v1/reports/accounts/sales-payments | Reports.Accounts | `search` also matches the UTR | rows + `reference` | — |

`UpiPaymentAttemptDto`: Id, SalesInvoiceId, InvoiceNo, Status, Provider, Amount, AccountId, AccountName, PayeeVpa, PayeeName, ExpiresAt, CreatedAt, ServerNow (client countdown), IntentUri (`upi://pay?...`, built by the server so web and future mobile render the same QR; image drawn client-side, UPI-D5), ConfirmedSalesPaymentId. `SalesPaymentDto` gains optional Reference, Provider, UpiVpa, UpiPayeeName.

**Confirm sequence (AC19):** transaction + idempotency → invoice lock → branch access → attempt row lock, status and lazy expiry → invoice status and amount ≤ due → account scope re-check (VPA need not still exist) → UTR advisory lock → record payment with reference/provider/snapshot → claim → attempt Confirmed → save, commit. No balance check (money in).

**POS (UPI-D4):** create the sale with method Upi and paid 0, then create and confirm the attempt. The UTR on create-sale is only for the static-QR case (UPI-D14).

**Design notes / risks**
- Breaking for current clients: UPI create-sale/add-payment without UTR or Bank account now gets 400 (UPI-D14); backend and frontend ship together.
- UPI rejects `paidAmount > grandTotal` (no change to hand back for UPI).
- Cancelling a sale doesn't reverse its payments, so the UTR stays claimed until the payment is reversed; a refund does not free a UTR (the money did arrive).
- GET never writes; expiry is persisted only by confirm, cancel or a new QR.
- Attempts have no BranchId; access goes through the branch-filtered invoice.
- AC8, AC9, AC19 need Postgres integration tests (InMemory can't show the advisory lock or unique index).

## Decisions
- UPI-D1 (owner, 2026-12-03): Level 1 now is a self-generated UPI intent QR (`upi://pay?pa=<VPA>&pn=<payee>&am=<amount>&cu=INR&tr=<invoiceNo>&tn=<invoiceNo>`) confirmed manually by the cashier. Level 2 (gateway dynamic QR + webhook auto-confirmation) is out of scope, but each UPI payment attempt has a status (Pending -> Confirmed / Expired / Cancelled) and a provider (Manual now) so it can plug in later.
- UPI-D2 (owner, 2026-12-03): the VPA lives per bank financial account (`UpiVpa`, `UpiPayeeName`); branch accounts may have their own VPA; only Bank-kind accounts may hold a VPA.
- UPI-D3 (owner, 2026-12-03): the UTR (12 digits) is mandatory to confirm a UPI payment and must be unique per company among active UPI payments; a duplicate is refused (400).
- UPI-D4 (owner, 2026-12-03): POS order = bill first (sale created unpaid/due), then the QR with the real invoice number; on confirm the payment is added; an abandoned QR leaves a visible due invoice.
- UPI-D5 (owner, 2026-12-03): adding the `qrcode` npm package (MIT) for client-side QR rendering (works offline) is approved (FI-D10 exception for this package only).
- UPI-D6 (owner, 2026-12-03): the QR flow is also offered on sale detail "Add payment" (credit customers paying later).

- UPI-D7 (owner, 2026-12-03): a shown QR is valid for a fixed 15 minutes; a company setting may come later.
- UPI-D8 (owner, 2026-12-03): at most one Pending attempt per sale; showing a new QR cancels the previous Pending one.
- UPI-D9 (owner, 2026-12-03): expiry is evaluated lazily on read/confirm; no background job.
- UPI-D10 (owner, 2026-12-03): a UPI refund may carry an optional free-text reference (no uniqueness); no QR for refunds.
- UPI-D11 (owner, 2026-12-03): the sales payment list gets a UTR search; no new report.
- UPI-D12 (owner, 2026-12-03): anyone allowed to take payment on a sale may confirm a UPI payment; cashiers see the payee name and QR but cannot edit the VPA (account management keeps its existing permission).
- UPI-D13 (owner, 2026-12-03): UTR uniqueness applies to UPI payments only for now; revisit when bank-transfer UTR reuses the model.
- UPI-D14 (owner, 2026-12-03, amends the draft recommendation): every new UPI payment requires a Bank-kind account and a UTR; a VPA on that account is required only to show the QR. Shops using a printed static QR, or not yet set up with a VPA, can still record UPI payments with UTR. Existing UPI payments are untouched.
- UPI-D15 (owner, 2026-12-03): the POS prints the bill after confirmation, with the UTR.
- UPI-D16 (owner, 2026-12-03): the UPI attempt endpoints need Sales.Receive only; the POS hides the QR option without it.
- UPI-D17 (owner, 2026-12-03): a UPI VPA is unique per company among accounts (filtered unique index on (CompanyId, UpiVpa)).
- UPI-D18 (owner, 2026-12-03): creating a QR is refused (400 Status) when the base currency is not INR.
- UPI-D19 (owner, 2026-12-03): payment amounts with more than 2 decimal places are rejected for every payment method (fixes silent rounding by numeric(18,2)).
- UPI-D20 (lead, db step): `PaymentReferenceClaims` gets a Guid `Id` key (convention). `CK_SalesPayments_UpiUtr` applies to `Kind = 'Payment'` rows with a reference; a UPI payment with `Provider` set but no UTR/claim is caught by validation U4, and the service layer enforces UTR presence. The service sets `ReleasedAt` and `ReleasedBySalesPaymentId` together. Extra: `CK_UpiPaymentAttempts_Amount_Positive`, index (CompanyId, SalesInvoiceId, CreatedAt) on attempts.
- UPI-D21 (owner, 2026-12-03): the 2-dp rule (UPI-D19) also covers expenses (at the currency's precision), opening balances, cash/bank fundings and transfers; entered amounts are rejected, never rounded. Derived base amounts (amount x rate) still round.
- UPI-D22 (owner, 2026-12-03): a `utr` sent with a non-UPI method is ignored for now; card and bank-transfer references are defined with that work (reusing `PaymentReferenceClaims`).
- UPI-D23 (owner, 2026-12-03): sales payments stay at 2 dp (`numeric(18,2)`), INR focus; 3-dp base currencies are not supported for sales payments.
- UPI-D24 (lead): the active-claim index is named `IX_PaymentReferenceClaims_Active` (the generated 66-char name exceeded PostgreSQL's 63-byte limit, so the duplicate-UTR backstop could not map the violation). Changed in place: the migration was never deployed.
- UPI-D25 (owner, 2026-12-03): after a POS QR confirmation the app opens the sale detail and prints automatically (bill shows the UTR).
- UPI-D26 (owner, 2026-12-03): the POS QR is always for the full due; partial UPI payments are made from sale detail.
- UPI-D27 (owner, 2026-12-03): a UPI refund (sale refund, return refund, payment reversal paid as UPI) must go through a Bank account, like UPI payments (UPI-D14).
- UPI-D28 (lead, review): `CK_PaymentReferenceClaims_Released` ties `ReleasedAt` to `ReleasedBySalesPaymentId`; shipped as its own migration `AddPaymentReferenceClaimReleasedCheck` (the model snapshot is not hand-edited). Account PUT replaces `upiVpa`/`upiPayeeName` (omitted = cleared): release note, and frontend/backend ship together.

## Deployment notes
