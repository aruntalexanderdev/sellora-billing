# Payment gateway (Level 2 payments: gateway UPI QR, payment links, card via gateway checkout, automatic confirmation)

status: done
<!-- draft → requirements-approved → design-approved → db-done → backend-done → frontend-done → reviewed → done -->
size: L

Builds on `docs/features/upi-qr-payments.md` (Level 1, UPI-D1…D28) and `docs/features/card-bank-transfer-payments.md` (CB-D1…D14). Those decision ids are referenced, not restated.

## Problem
Today every UPI, card and bank-transfer payment is confirmed by hand: the cashier shows a self-generated shop QR (UPI-D1), then types the UTR or card approval code (UPI-D3, CB-D2). This is slow at the POS queue, error-prone (typos, fake screenshots), and a credit customer cannot simply pay a due invoice from their own phone. Level 1 was built so a gateway could plug in later: attempts already have a status (Pending / Confirmed / Expired / Cancelled) and a Provider (Manual).

Companies need a gateway-integrated flow: a dynamic QR tied to one invoice and amount that confirms itself, a payment link the customer can pay by UPI, card or net banking, and a way to handle money that arrives late or twice. Each company uses its own merchant account and settles to its own bank; Sellora never holds funds (PG-D1).

## Scope
**In:**
- Platform console "Payment gateways": catalog of offered gateways (Razorpay offered; Cashfree and PhonePe PG listed as planned) with an "offered" switch, and a per-company feature switch table (gateway chosen, mode, last webhook, payments this month). New company feature catalog code `PaymentGateway` (PG-D12).
- Client admin Settings > Payment gateway: choose gateway, Test/Live mode, Key ID, Key secret and webhook secret (write-only, last 4 shown), read-only webhook URL, Test connection, settlement Bank account, QR validity (5/10/15 default/20/30 min), "Use gateway for": UPI at POS (default off), Payment links (default on), Card payments (default on) (PG-D11).
- Gateway abstraction with one adapter per provider; Razorpay is the first adapter (PG-D2). Shared service for attempts, expiry, claims, ledger and audit.
- POS: bill saved first, gateway dynamic UPI QR for the full due (UPI-D4, UPI-D26), countdown, "checking every 30 s", auto-confirm by webhook or status check, expiry with final check and closing the QR at the gateway, buttons new QR / shop UPI QR (manual UTR) / other method.
- Sale detail: create payment link (partial amounts allowed, valid 7 days, copy / share / cancel), auto-confirmed; gateway UPI QR from "Add payment".
- Card via gateway checkout or payment link (PG-D3).
- Automatic confirmation: webhook plus background status check every ~30–60 s while Pending, plus final check at expiry (PG-D4). Webhook endpoint anonymous, signature-verified per company, idempotent (PG-D13).
- Late / excess payments recorded, never dropped (PG-D5); "Excess payment to review" card on sale detail.
- Refunds of gateway payments through the gateway API, full and partial (PG-D6).
- Automatic fallback to Level 1 shop QR with manual UTR when the gateway is down (PG-D10).
- Audit of setup changes, attempts, links, webhooks, refunds and excess-payment decisions.

**Out:**
- Physical card machine (EDC) integration; stays manual (CB-D1, PG-D3).
- Sellora acting as payment aggregator or holding funds (PG-D1).
- Gateway fees / MDR, settlement reconciliation, fee ledger (PG-D8, v2; v1 records the gross amount like CB-D3).
- More than one active gateway per company (PG-D9); Cashfree and PhonePe PG adapters (later; catalog shows them as planned only).
- Sending links by WhatsApp / SMS / e-mail (PG-D7; depends on the notifications feature).
- Recurring payments, subscriptions, EMI, wallets, pay-later products.
- Currencies other than INR (UPI-D18).
- Purchase / supplier payments through the gateway (sales receipts only).
- Allocating one receipt to many invoices and a general customer advance (see Open question 1).
- Mobile app screens.

## Business rules
1. **Feature gating.** The gateway is usable only when the platform has marked the gateway as offered in the catalog, a platform admin has switched on the company feature `PaymentGateway`, and the company has a successfully tested, enabled connection. Otherwise all gateway endpoints and UI entries are refused or hidden and Level 1 works as today.
2. **Platform admin scope.** Platform admins manage only the offered-gateway catalog and the per-company feature switch. They never see or enter merchant keys. Both are audited in `PlatformAuditEvents` (PG-D12).
3. **Merchant keys.** Only a user with the new permission `Payments.GatewayManage` may enter or change Key ID, Key secret and webhook secret. Secrets are encrypted at rest with Data Protection (same pattern as `AiProviderConnections`), never returned by any API, never logged, shown only as a last-4 hint (PG-D12). A blank secret on save means "keep existing".
4. **One active gateway per company** in v1 (PG-D9). Each company uses its own merchant account; money settles to the company's bank (PG-D1).
5. **Test / Live mode.** A connection has one mode. Test connection calls the gateway with the stored keys and records result, time and sanitised error. A connection cannot be enabled until Test connection has succeeded for the current keys and mode. Changing keys or mode resets the "tested" state.
6. **Settlement account.** The settlement account must be an active, usable Bank-kind account (UPI-D14, CB-D1 rule). Every gateway payment, whatever the method, is recorded into this account at the full gross amount (PG-D8).
7. **"Use gateway for" switches** are per company: UPI at POS default off (fee warning shown), payment links default on, card default on (PG-D11). Which switch governs the gateway UPI QR on sale detail is open (Open question 9).
8. **QR validity** is a company setting 5/10/15/20/30 minutes, default 15, applied to gateway QRs only. It replaces lazy expiry (UPI-D7, UPI-D9) for gateway attempts; Level 1 attempts are unchanged (PG-D4).
9. **POS flow.** The sale is created first as due (UPI-D4). The gateway QR is always for the full due (UPI-D26). At most one Pending attempt per sale (UPI-D8): showing a new QR cancels the previous Pending one, including closing it at the gateway.
10. **Confirmation (PG-D4).** A Pending attempt is confirmed by whichever comes first: a verified webhook, or the background status check (every ~30–60 s while Pending). Confirmation creates the sales payment, ledger entry and claim exactly once. At expiry the system makes one final status check before marking the attempt Expired, and closes the QR/order at the gateway.
11. **Webhook (PG-D13).** The endpoint is anonymous but the signature is verified with the company's webhook secret. The company is resolved from the connection id in the URL. An invalid signature is rejected and audited without changing state. The same event delivered twice changes nothing. Unknown or unmatched events are stored and flagged, not dropped. The webhook URL is built from a configured public base URL.
12. **Payment links.** Created from sale detail for an amount between the minimum gateway amount and the invoice's remaining due (partial allowed). Valid 7 days. Customer pays by UPI, card or net banking on their phone. Can be copied, shared and cancelled (cancel also closes it at the gateway). Several links per sale may exist; the sum of open links may not exceed the due (see Open question 10). Payment is auto-confirmed.
13. **Card via gateway.** Card payments through gateway checkout or link are recorded as method Card with Provider = the gateway. The gateway payment id replaces the manual approval code / RRN as the reference; card network and last 4 are taken from the gateway when supplied. The full card number is never stored (CB-D2).
14. **References and double counting.** A gateway UPI payment carries the bank UTR/RRN when the gateway returns it and is claimed in `PaymentReferenceClaims` like a manual one (UPI-D3, UPI-D20). The gateway payment id is also unique per company. The same real payment can therefore be recorded only once, whichever path (gateway or manual UTR) reports it first (PG-D10).
15. **Fallback (PG-D10).** If the gateway is unreachable or errors when creating a QR, or the POS is offline from the gateway, the POS offers the Level 1 shop UPI QR with manual UTR automatically. If the gateway later reports the same payment (same UTR), no second payment is created; it is matched to the existing one and audited.
16. **Late / excess money (PG-D5).** A gateway payment that arrives after the attempt expired or was cancelled, after the link was cancelled or expired, or after the invoice was paid by other means, is always recorded. If the invoice still has a due, it is applied up to the due. Any remainder, or the whole amount when nothing is due, becomes an "excess payment" held for review. The user resolves each excess payment with exactly one of: refund through the gateway (PG-D6), keep as customer advance, apply to the invoice's due. Excess is never silently dropped and never silently turns into advance (see Open question 1 for what advance means in v1).
17. **Refunds (PG-D6).** A refund of a gateway payment (sale refund, return refund, payment reversal, excess refund) is sent through the gateway API, full or partial. The total refunded can never exceed the original gateway payment. The local refund is recorded only after the gateway accepts it; a refund the gateway rejects leaves the books unchanged and shows the error. Refund status updates arrive by webhook or status check.
18. **Level 1 rules still apply** where they are not replaced: INR only (UPI-D18), amounts at most 2 decimals, rejected not rounded (UPI-D19, UPI-D21, UPI-D23), UPI refund requires a Bank account (UPI-D27).
19. **Permissions.** Taking a gateway payment, creating/cancelling a QR or link needs `Sales.Receive` (UPI-D16). Configuring the connection needs `Payments.GatewayManage`. Refunding follows the existing refund permission (see Open question 11). Cashiers never see key material.
20. **Audit.** Audited with actor, time and company: connection created/changed/tested/enabled/disabled (secret values never, only "changed" flags), feature switch and catalog changes (platform audit), attempt and link creation/cancel/expiry/confirmation, webhook rejected/duplicate/unmatched, fallback used, excess created/resolved, refund requested/succeeded/failed.
21. **No funds held.** Sellora never initiates payouts and never touches settlement; it only records what the gateway reports.

## Edge cases
- Webhook arrives before the POS poll, after it, or twice, or out of order (refund event before payment event): outcome is identical, one payment.
- Webhook arrives for a different company's connection id, or with an unknown order id: rejected or stored as unmatched, nothing applied.
- Customer pays at second 0 of expiry: webhook and final check race; only one confirmation wins (database-level uniqueness, not only code).
- Customer scans the QR after the cashier switched to cash for the same bill: payment is recorded, becomes excess (invoice already paid); user refunds via gateway.
- Customer pays a partial amount through a link, then pays the rest by cash; then a second link is paid: the second becomes excess.
- Two cashiers open the QR for the same sale: the second QR cancels the first (UPI-D8); a payment on the cancelled one is handled as late money.
- Gateway status call times out at the final expiry check: attempt stays Pending / "checking" and is retried by the job; it is not marked Expired on an error.
- Gateway returns amount different from the attempt amount (underpaid / overpaid): record what was actually paid; underpayment leaves a due, overpayment creates excess.
- Gateway reports a failed payment attempt on a still-Pending QR: the attempt stays Pending (customer can retry) until paid, expired or cancelled.
- Test-mode events arriving at a Live connection or the reverse: rejected.
- Sale is cancelled / returned / refunded while an attempt or link is open: open attempts and links are cancelled at the gateway; later payments go to excess.
- Background job runs on two API instances: each attempt is checked by one at a time; no double confirmation.
- Webhook secret rotated at the gateway before the client admin updates it: events fail verification and are audited; no state change; admin sees "last webhook failed".
- Company base currency not INR: gateway QR/link creation refused (400 Status), as UPI-D18.
- Clock skew between client and server: the countdown uses server time (as UPI `ServerNow`).
- Amount below the gateway's minimum or above its limit: refused before calling the gateway with a clear message.
- Partial refund then full reversal of the same payment: only the remaining amount can be refunded.
- Customer deleted or has no name/phone: payment link still works (customer optional for link, see Open question 10).
- Payment link opened after the sale was fully paid: gateway shows the link as cancelled/expired; if it was already paid it is excess.
- Reversal of a manual (non-gateway) payment is unaffected.

## Acceptance criteria
- AC1: Given a platform admin, When they open Payment gateways, Then they see Razorpay as offered and Cashfree and PhonePe PG as planned (not selectable), and can switch "offered" for Razorpay; the change is written to `PlatformAuditEvents`.
- AC2: Given a gateway not offered in the catalog, When a platform admin tries to switch it on for a company, Then it is refused (400) and nothing changes.
- AC3: Given an offered gateway, When a platform admin switches the `PaymentGateway` feature on for a company, Then the company's admin sees Settings > Payment gateway; the switch is audited; the platform table shows the gateway, mode, last webhook and payments this month for that company.
- AC4: Given the feature is off for a company, When any user calls a gateway endpoint (setup, QR, link, webhook-backed action), Then it is refused (403/400 Status) and the UI shows no gateway entries; Level 1 UPI and manual card still work unchanged.
- AC5: Given a user without `Payments.GatewayManage`, When they open or save gateway settings, Then they get 403 and the page is hidden; a platform admin also cannot read or write keys.
- AC6: Given the client admin with `Payments.GatewayManage`, When they save Key ID, Key secret and webhook secret, Then the secrets are stored encrypted, the API returns only the last-4 hint of each, and no GET, log line or audit row contains a secret.
- AC7: Given saved keys, When the admin saves again with the secret fields blank, Then the stored secrets are kept; When they enter a new secret, Then it replaces the old one and the connection's tested state resets.
- AC8: Given valid keys, When the admin clicks Test connection, Then the result (Success), time and latency are recorded; Given wrong keys, Then Failed with a sanitised error and the connection cannot be enabled.
- AC9: Given the settings page, When it is shown, Then the webhook URL is read-only, contains the connection id and the configured public base URL, and QR validity offers 5/10/15/20/30 with 15 default; "UPI at POS" is off by default with a fee warning, "Payment links" and "Card payments" are on.
- AC10: Given a settlement account that is not a Bank-kind, inactive, or from another company, When the admin saves, Then it is rejected (400); Given a valid one, Then every later gateway payment is recorded into it at the gross amount.
- AC11: Given "UPI at POS" is on, an enabled connection and a saved POS sale with a due, When the cashier chooses UPI, Then a gateway QR for the full due is shown with the countdown from server time and the text "checking every 30 s".
- AC12: Given a Pending gateway QR, When the signed webhook for that payment arrives, Then within seconds the attempt becomes Confirmed, one sales payment (method UPI, Provider = gateway, settlement account, gross amount) and its ledger entry are created, the POS opens the sale detail and prints (UPI-D25).
- AC13: Given a Pending gateway QR and no webhook, When the customer pays and the background status check runs, Then the attempt is confirmed within ~60 s with the same result as AC12.
- AC14: Given the same webhook event delivered twice (or webhook plus status check), When both are processed, Then exactly one payment, one ledger entry and one claim exist and the second delivery returns success without change.
- AC15: Given a webhook with an invalid signature or an unknown connection id, When it arrives, Then it is rejected without changing any payment and an audit event is written.
- AC16: Given a Pending gateway QR past its validity, When the expiry check runs, Then one final status check is made at the gateway; if paid, the attempt is confirmed; if not, it becomes Expired and the QR/order is closed at the gateway.
- AC17: Given the final status check fails with a gateway error, When expiry is reached, Then the attempt is not marked Expired and is retried until a definite answer or a defined maximum (see Open question 8).
- AC18: Given the QR was closed at the gateway, When the cashier clicks New QR, Then the previous Pending attempt is Cancelled and the new one is the only Pending attempt (UPI-D8).
- AC19: Given the gateway is unreachable when creating a QR, When the POS shows the error, Then it offers the Level 1 shop UPI QR with manual UTR automatically, the fallback is audited, and the sale stays due.
- AC20: Given a payment confirmed by manual UTR through the fallback, When the gateway later reports a payment with the same UTR, Then no second sales payment is created, the gateway event is linked to the existing payment and flagged "matched", and the invoice paid amount is unchanged.
- AC21: Given a sale detail with due 1000, When the user creates a payment link for 400, Then a link valid 7 days is created, can be copied and shared; When the customer pays 400, Then it is auto-confirmed as a partial payment and the due becomes 600.
- AC22: Given a link amount above the remaining due, below the gateway minimum, or with more than 2 decimals, When the user creates it, Then it is rejected (400) (UPI-D19).
- AC23: Given an open link, When the user cancels it, Then it is Cancelled locally and closed at the gateway; a payment on it afterwards is recorded as excess (AC24).
- AC24: Given an expired or cancelled attempt or link, When a payment for it arrives, Then the money is recorded, not dropped; if the invoice has a due it is applied up to the due; the remainder is flagged as excess payment and shown on the sale detail card "Excess payment to review".
- AC25: Given an invoice already fully paid, When a gateway payment for it arrives, Then the whole amount becomes an excess payment and the invoice totals do not change until the user decides.
- AC26: Given an excess payment, When the user chooses "refund through gateway", Then a gateway refund for that amount is requested and the excess is closed only after the gateway accepts it; When they choose "apply to this invoice's due" and a due exists, Then it is applied up to the due; the decision, user and time are audited. The "keep as customer advance" option behaves as decided in Open question 1.
- AC27: Given a confirmed gateway payment, When the user refunds part of it, Then the gateway receives a partial refund and the local refund and ledger entry are created only on acceptance; a refund above the remaining refundable amount is rejected (400).
- AC28: Given the gateway rejects a refund, When the user retries or abandons, Then no local refund exists, the error is shown, and the failed request is audited.
- AC29: Given a gateway card payment through a link, When it is confirmed, Then the payment is method Card with Provider = gateway, no approval-code entry is required, network and last 4 are stored only when supplied, and no full card number is stored anywhere.
- AC30: Given "Payment links" is off, When the user opens sale detail, Then "Create payment link" is hidden and the endpoint refuses (400); Given "Card payments" is off, Then the link/checkout excludes card where the gateway supports method selection (see Open question 12).
- AC31: Given a company whose base currency is not INR, When a QR or link is requested, Then it is refused (400 Status) (UPI-D18).
- AC32: Given a user with only `Sales.Receive`, When they create a gateway QR or link, Then it works; When they open gateway settings, Then 403. Given a user without `Sales.Receive`, Then QR and link creation are refused and the POS hides the option (UPI-D16).
- AC33: Given a Test-mode connection, When a test payment is confirmed, Then it never creates a real sales payment or ledger entry (see Open question 7), and the UI labels the connection "Test mode".
- AC34: Given the feature is switched off while attempts or links are open, Then behaviour follows Open question 3 and is audited.
- AC35: Given any gateway action in this feature, When it completes or fails, Then an audit event exists with actor (or "system"/"webhook"), company, target and outcome, and contains no secret value.
- AC36: Given two API instances running the background job, When one attempt is Pending, Then it is checked and confirmed once (no duplicate payment).

## Impact
DB: new company-owned tables for gateway connection (encrypted secrets, hint, mode, tested state, settings, settlement account), gateway events (webhook log, idempotency), payment links, excess payments and gateway refunds; platform-level gateway catalog; `UpiPaymentAttempts` gets Provider = gateway values and gateway ids; `SalesPayments` gets gateway payment id; new catalog code `PaymentGateway` in `CompanyFeatureCatalog`; reuses `PaymentReferenceClaims`; additive migration with backfill/validation SQL. (Table design is the architect's.)
API: new endpoints for catalog and feature switch (platform), connection settings and test (client admin), gateway QR and payment links (sales), anonymous per-company webhook, excess-payment resolution, gateway refund; existing UPI attempt DTO gains gateway provider and server-side status.
UI: platform console "Payment gateways"; client Settings > Payment gateway; POS QR dialog (countdown, checking, new QR / shop UPI QR / other method, fallback); sale detail payment-link section and "Excess payment to review" card; payment table shows gateway reference; receipt prints UTR/gateway reference.
Permissions: new `Payments.GatewayManage` (client admin only by default); `Sales.Receive` for QR/links (UPI-D16); existing refund permission for refunds; platform-admin permission for catalog and feature switch.
Reports: payment lists show Provider and gateway reference, searchable by UTR / gateway payment id (UPI-D11); excess payments listed for review; platform console shows last webhook and payments this month per company. No fee/MDR or settlement report in v1 (PG-D8).
Background job: new hosted job checking Pending attempts and open links every ~30–60 s, running final check at expiry, retrying refunds status; must be safe with multiple API instances.
Config: a public base URL for webhook endpoints (HTTPS, reachable by the gateway) per environment; Data Protection keys must persist across instances; no gateway secrets in config files.
Currency: works only with INR (UPI-D18).

## Open questions
None open. Requirement questions → PG-D14…D30; design questions DQ1–DQ6 → PG-D31…D36 (owner, 2026-12-15, accepted as recommended).

## Database design
One additive migration **`AddPaymentGateway`** (after `20261211080829_AddPrintSettingsShowPoweredBy`): 6 new tables, new columns on 3 existing tables, 3 NOT NULL relaxations, seed of 1 permission and 3 catalog rows, no backfill. Feature code `PaymentGateway` is added to `CompanyFeatureCatalog` in code only (closed list, GS-D14). All new tables: Guid ids, string enums, `ICompanyOwned` unless noted, `CreatedAt/CreatedByUserId`, composite same-company FKs `(CompanyId, X)` as on `UpiPaymentAttempts`.

**Attempts:** gateway QRs extend `UpiPaymentAttempts`, so UPI-D8 (one Pending QR per sale) covers manual and gateway QRs together and the PG-D10 fallback cancels the gateway QR through the same index. Payment links get their own table (several open per sale, partial, 7 days, customer optional, method set).
**Excess:** no separate table. `GatewayPayments` holds one row per provider payment (the PG-D18 unique key); its money splits into applied `SalesPayments`, unapplied excess (PG-D5/D14) and refunds.

### 1. `PaymentGatewayCatalogItems` (platform; not company-owned, no query filter)
| Column | Type | Null | Default | Rule |
|---|---|---|---|---|
| Provider | varchar(20) | no | | PK; CK IN ('Razorpay','Cashfree','PhonePe') |
| IsOffered | boolean | no | false | only providers with a registered adapter can be switched on (service, 400 `Provider`) |
| UpdatedAt / UpdatedByUserId | timestamptz / uuid | no / yes | now() | snapshot, no FK |

Seed: Razorpay `true` (AC1), Cashfree `false`, PhonePe `false`. "Planned" is derived from code (no adapter). Changes write `PlatformAuditEvents` `platform.payment_gateway_offered_changed`.

### 2. `PaymentGatewayConnections` (one per company, PG-D9/D15)
| Column | Type | Null | Default | Rule |
|---|---|---|---|---|
| Id | uuid | no | | PK; used in the webhook URL (not secret; the signature authenticates) |
| CompanyId | uuid | no | | FK Companies Restrict; UNIQUE (becomes `(CompanyId, BranchId)` later, PG-D15) |
| Provider | varchar(20) | no | | CK IN catalog values |
| Mode | varchar(10) | no | 'Test' | CK IN ('Test','Live') |
| Status | varchar(20) | no | 'Draft' | CK IN ('Draft','Enabled','Disabled') |
| KeyIdProtected / KeySecretProtected / WebhookSecretProtected | varchar(4096) | yes | | Data Protection, purpose `Sellora.Payments.GatewaySecret.v1`; never returned or logged |
| KeyIdHint / KeySecretHint / WebhookSecretHint | varchar(8) | yes | | last 4 chars |
| SettlementAccountId | uuid | yes | | composite FK FinancialAccounts Restrict; Bank kind, active, company scope (service, AC10) |
| QrValidityMinutes | integer | no | 15 | CK IN (5,10,15,20,30) |
| UseForPosUpi / UseForPaymentLinks / UseForCards | boolean | no | false / true / true | PG-D11; QR follows `UseForPosUpi` (PG-D22) |
| LastTestedAt / LastTestResult / LastTestLatencyMs / LastTestError | timestamptz / varchar(20) / int / varchar(500) | yes | | Result CK IN ('Success','Failed'); reset when key, mode or provider changes |
| TestQrProviderId / TestQrStatus / TestQrCreatedAt | varchar(64) / varchar(20) / timestamptz | yes | | settings test QR only (PG-D20), never in the books |
| LastWebhookAt / LastWebhookFailedAt / LastWebhookError | timestamptz / timestamptz / varchar(200) | yes | | platform table + banner |
| EnabledAt/ByUserId, DisabledAt/ByUserId, UpdatedAt/ByUserId | | yes | | |
| Version | xmin | | | concurrency token |

CK `CK_PaymentGatewayConnections_Enabled`: `Status <> 'Enabled' OR (Mode = 'Live' AND LastTestResult = 'Success' AND SettlementAccountId IS NOT NULL AND all three *Protected IS NOT NULL)` — so a Test-mode connection is never Enabled (PG-D20). Service also checks the Razorpay key prefix matches the mode (`rzp_test_` / `rzp_live_`).

### 3. `UpiPaymentAttempts` (changes)
Status gains `NeedsReview` (PG-D21): `ClosedAt` NULL, outside the Pending unique index, so a new QR is allowed.

| Change | Detail |
|---|---|
| `PayeeVpa`, `PayeeName` → nullable | CK `CK_UpiPaymentAttempts_Payee`: `Provider <> 'Manual' OR (PayeeVpa IS NOT NULL AND PayeeName IS NOT NULL)` |
| + `ConnectionId uuid NULL` | composite FK to connections; CK `(Provider = 'Manual') = (ConnectionId IS NULL)` |
| + `ProviderQrId varchar(64)`, `QrImageUrl varchar(500)`, `QrPayload varchar(1000)` | payload = UPI intent string if returned (rendered with `qrcode`), else image URL |
| + `NextCheckAt`, `LastCheckedAt` (timestamptz), `CheckFailures int NOT NULL DEFAULT 0`, `LastCheckError varchar(500)` | job lease and retry state |
| + `GatewayClosedAt timestamptz` | job retries closing Cancelled/Expired rows with a ProviderQrId and no GatewayClosedAt |
| + `CloseReason varchar(30)` | 'Cashier','NewQr','Expired','GatewayError','SaleCancelled','FallbackToManual' |

Indexes: UNIQUE `(ConnectionId, ProviderQrId) WHERE ProviderQrId IS NOT NULL`; `(NextCheckAt) WHERE Status = 'Pending' AND Provider <> 'Manual'`.

### 4. `PaymentLinks` (new)
| Column | Type | Null | Rule |
|---|---|---|---|
| Id, CompanyId, SalesInvoiceId, ConnectionId | uuid | no | composite FKs Restrict |
| Provider | varchar(20) | no | |
| Status | varchar(20) | no | CK IN ('Creating','Active','Paid','Cancelled','Expired','Failed','NeedsReview') |
| Amount | numeric(18,2) | no | CK > 0 |
| CustomerId | uuid | yes | PG-D23 |
| AllowedMethods | varchar(60) | no | snapshot e.g. 'Upi,Card,NetBanking' (PG-D25) |
| ProviderLinkId varchar(64), ShortUrl varchar(300) | | yes | UNIQUE `(ConnectionId, ProviderLinkId)` filtered |
| ExpiresAt | timestamptz | no | created + 7 days |
| PaidGatewayPaymentId | uuid | yes | unique FK GatewayPayments |
| CancelledAt/ByUserId, GatewayClosedAt, NextCheckAt, LastCheckedAt, CheckFailures, LastCheckError | | | as on attempts |

CKs: `Paid` ⇔ `PaidGatewayPaymentId` set; `Cancelled` ⇒ `CancelledAt` set. Indexes `(CompanyId, SalesInvoiceId, CreatedAt)`, `(NextCheckAt) WHERE Status IN ('Creating','Active')`. "Open links ≤ due" checked by the service under the invoice lock.

### 5. `GatewayPayments` (new, one row per provider payment)
| Column | Type | Null | Rule |
|---|---|---|---|
| Id, CompanyId, ConnectionId, SalesInvoiceId | uuid | no | invoice the money was meant for |
| Provider | varchar(20) | no | |
| ProviderPaymentId | varchar(64) | no | UNIQUE `(CompanyId, Provider, ProviderPaymentId)` — PG-D18 key and double-confirmation backstop |
| UpiPaymentAttemptId / PaymentLinkId | uuid | yes | CK exactly one set |
| Method | varchar(20) | no | `PaymentMethod` (Upi, Card, BankTransfer) |
| Amount | numeric(18,2) | no | CK > 0; gross actually paid |
| Utr | varchar(50) | yes | as supplied, no format CK (PG-D18) |
| CardNetwork / CardLast4 | | yes | same CKs as SalesPayments (CB-D2) |
| AppliedAmount / ExcessRefundedAmount / RefundedAmount | numeric(18,2) | no | default 0 |
| ReviewStatus | varchar(20) | no | 'None','Open','Resolved' |
| MatchedSalesPaymentId | uuid | yes | PG-D19 manual-fallback match |
| PaidAt | timestamptz | no | gateway time |
| CapturedVia | varchar(10) | no | 'Webhook','Poll','FinalCheck' |

CKs: `AppliedAmount >= 0`; `AppliedAmount + ExcessRefundedAmount <= Amount`; `RefundedAmount <= Amount` (PG-D17 backstop); service keeps `ReviewStatus = 'Open'` ⇔ remainder > 0. Index `(CompanyId, ReviewStatus) WHERE ReviewStatus = 'Open'`. **Excess = Amount − AppliedAmount − ExcessRefundedAmount.**

### 6. `GatewayRefunds` (new, PG-D6/D17)
| Column | Type | Null | Rule |
|---|---|---|---|
| Id, CompanyId, GatewayPaymentId, SalesInvoiceId, ConnectionId | uuid | no | |
| Purpose | varchar(20) | no | CK IN ('SaleRefund','ReturnRefund','PaymentReversal','Excess') |
| Amount | numeric(18,2) | no | CK > 0 |
| Status | varchar(20) | no | CK IN ('Requested','Pending','Processed','Failed','NeedsReview','RecordedManually') |
| ProviderRefundId | varchar(64) | yes | UNIQUE `(ConnectionId, ProviderRefundId)` filtered |
| RefundSalesPaymentId | uuid | yes | unique FK SalesPayments (local Refund/Reversal entry, written on acceptance); NULL for Excess |
| SalesReturnId | uuid | yes | |
| Reason | varchar(500) | no | |
| ManualNote | varchar(500) | yes | required for RecordedManually (PG-D17) |
| FailureCode / FailureMessage | | yes | sanitised |
| RequestedAt, ProcessedAt, NextCheckAt, CheckFailures | | | |

CK: `Status IN ('Pending','Processed') AND Purpose <> 'Excess'` ⇒ `RefundSalesPaymentId IS NOT NULL`. Only payments are referenced, so refund-of-refund is impossible.

### 7. `GatewayWebhookEvents` (new, PG-D13/D28)
| Column | Type | Null | Rule |
|---|---|---|---|
| Id, CompanyId, ConnectionId | uuid | no | |
| Provider | varchar(20) | no | |
| ProviderEventId | varchar(100) | no | Razorpay `x-razorpay-event-id`; UNIQUE `(ConnectionId, ProviderEventId)` = idempotency key |
| EventType | varchar(60) | no | |
| ProviderEntityId | varchar(64) | yes | |
| PayloadSha256 | char(64) | no | |
| PayloadRaw / PayloadPurgedAt | text / timestamptz | yes | raw body NULL after 90 days |
| Outcome | varchar(20) | no | CK IN ('Received','Applied','Duplicate','Matched','Unmatched','Ignored','TestIgnored','Failed') |
| GatewayPaymentId / GatewayRefundId | uuid | yes | |
| ReceivedAt, ProcessedAt, Attempts, Error varchar(500) | | | |

Indexes: `(ReceivedAt) WHERE PayloadRaw IS NOT NULL` (purge); `(Outcome, ReceivedAt) WHERE Outcome IN ('Received','Failed')` (retry). Only signature-valid events are stored; an invalid signature writes `AuditEvent` `payment.gateway_webhook_rejected` (no body) and never takes the event id. Unknown connection id → 404, structured log only (no company to audit against).

### 8. `SalesPayments` (+1 column)
`GatewayPaymentId uuid NULL` FK GatewayPayments Restrict, indexed; CK `CK_SalesPayments_GatewayProvider`: `(GatewayPaymentId IS NULL) = (Provider IS NULL OR Provider = 'Manual')`.
PG-D18: `CK_SalesPayments_UpiUtr` and card/bank-transfer checks stay unchanged. The gateway payment id lives on `GatewayPayments`, never in `Reference`; a gateway row's `Reference` gets the UTR/RRN only when it fits the method's pattern, else NULL (raw value stays in `GatewayPayments.Utr`). `FinancialTransactions.SourceReference` = UTR if present, else provider payment id. UPI validation U4 excludes rows with `GatewayPaymentId`.

### 9. `PaymentReferenceClaims` (changes)
`SalesPaymentId` → nullable; + `GatewayPaymentId uuid NULL` (unique FK); CK `num_nonnulls(SalesPaymentId, GatewayPaymentId) = 1`. A gateway UTR is claimed by the GatewayPayment, so excess money still blocks the same UTR being typed by hand. `IX_PaymentReferenceClaims_Active` unchanged. Reversing a gateway-linked payment does not release the claim.

### 10. Other
`PaymentProvider` + `Razorpay, Cashfree, PhonePe`; `UpiPaymentAttemptStatus` + `NeedsReview`. Permission `Payments.GatewayManage` (module Accounts, company-only, not branch-eligible) seeded `md5('perm:Payments.GatewayManage')::uuid … ON CONFLICT DO NOTHING`; Administrator has it implicitly.

### Migration order (inside `AddPaymentGateway`, additive first)
1. Create tables 1, 2, 4, 5, 6, 7. 2. Add columns to attempts, SalesPayments, claims. 3. Drop NOT NULL on `PayeeVpa`, `PayeeName`, `SalesPaymentId`. 4. Add CKs and indexes (existing rows comply). 5. Seed catalog rows and permission. No backfill.

### Validation SQL `Migrations/Sql/<ts>_AddPaymentGateway.validation.sql` (0 rows expected)
G1 row counts of SalesPayments, UpiPaymentAttempts, PaymentReferenceClaims, FinancialTransactions unchanged · G2 Manual attempt without payee · G3 claim with both/neither owner · G4 gateway-provider SalesPayment without GatewayPaymentId or the reverse · G5 AppliedAmount ≠ Σ linked payments − reversals · G6 RefundedAmount ≠ Σ non-Failed refunds · G7 ReviewStatus inconsistent with remainder · G8 Enabled connection in Test mode or without secrets · G9 confirmed gateway attempt with no GatewayPayment or booked outside the settlement account (amounts may differ: over/underpayment) · G10 applied gateway payment whose ledger account ≠ SettlementAccountId · plus a `BEGIN … ROLLBACK` smoke test of the two unique indexes.

### Rollback
`Down()` drops the 6 tables, columns and CKs and restores NOT NULL; it fails if any gateway attempt/claim exists (intended). After go-live: snapshot restore + previous build (D10). App-only rollback is unsafe once any gateway attempt or `NeedsReview` exists (old build can't read them) — state in the release note.

## API contract
All under `/api/v1` except the webhook. Errors are ProblemDetails with `code`. "Feature" = `[RequireCompanyFeature("PaymentGateway")]` → 403 `feature_disabled`; the service also returns 400 `Status` `gateway_unavailable` when the provider is un-offered or the connection is not Enabled.

| Method | Route | Permission | Request | Response | Errors |
|---|---|---|---|---|---|
| GET | /platform/payment-gateways | Platform admin | – | `[{provider, label, isOffered, isPlanned}]` | – |
| PUT | /platform/payment-gateways/{provider} | Platform admin | `{isOffered, reason}` | 204 | 400 `Provider` (planned/unknown), `Reason` |
| GET | /platform/payment-gateways/companies | Platform admin | `?search` | `[{companyId, name, featureEnabled, provider?, mode?, status?, lastWebhookAt?, lastWebhookFailed, paymentsThisMonth, openItems}]` (no key data) | – |
| PUT | /platform/companies/{id}/features/PaymentGateway | Platform admin (existing) | existing | 204 | + 400 "no gateway is offered" when switching on (AC2) |
| GET | /settings/payment-gateway | Payments.GatewayManage + Feature | – | `GatewayConnectionDto {id?, provider, mode, status, keyIdHint, keySecretHint, webhookSecretHint, hasKeys, webhookUrl, settlementAccountId, qrValidityMinutes, useForPosUpi, useForPaymentLinks, useForCards, lastTest*, lastWebhook*, openItems, offeredProviders[], version}` | 404 none yet |
| PUT | /settings/payment-gateway | Payments.GatewayManage + Feature | `{provider, mode, keyId?, keySecret?, webhookSecret?, settlementAccountId?, qrValidityMinutes, useFor*, version?}` (blank = keep) | dto | 400 `Provider`, `KeyId` (prefix ≠ mode), `SettlementAccountId`, `QrValidityMinutes`; 409 `open_items` (PG-D30; webhook-secret rotation allowed); 409 version |
| POST | /settings/payment-gateway/test | as above | – | `{ok, latencyMs, error?}` | 400 no keys |
| POST | /settings/payment-gateway/enable \| /disable | as above | – | dto | enable: 400 `Status` (Test mode, untested, no account); disable always allowed |
| POST, GET | /settings/payment-gateway/test-qr | as above | – | `{qrPayload?, qrImageUrl?, status, label:"TEST"}` | 400 not Test mode |
| GET | /payments/gateway/availability | authenticated | – | `{available, provider?, upiAtPos, paymentLinks, cards, qrValidityMinutes, minAmount, maxAmount, unavailableReason?}` (fails closed) | – |
| POST | /sales/{id}/gateway-qr | Sales.Receive + Feature | `{expectedDue?}` + Idempotency-Key (always full due, UPI-D26) | 201 `UpiPaymentAttemptDto` | 400 `Status` (cancelled, paid, not INR, UPI at POS off, gateway_unavailable), `Amount` (PG-D29), `ExpectedDue`; 502 `gateway_error` + `fallbackAvailable`; 404 |
| GET | /sales/{id}/upi-attempts[/{attemptId}] | Sales.Receive (existing) | – | + `provider, qrImageUrl?, qrPayload?, checkState, lastCheckedAt, serverNow` | not feature-gated (PG-D16) |
| POST | /sales/{id}/upi-attempts/{attemptId}/cancel | Sales.Receive (existing) | – | attempt | gateway: also closes at the gateway (best effort, job retries) |
| POST | /sales/{id}/upi-attempts/{attemptId}/confirm | existing | – | – | new 409 `gateway_attempt` |
| POST | /sales/{id}/payment-links | Sales.Receive + Feature | `{amount, expectedDue?}` + Idempotency-Key | 201 `PaymentLinkDto {id, status, amount, shortUrl, expiresAt, allowedMethods, createdAt, createdByName}` | 400 `Amount` (≤0, >2 dp, < min, > due − open links), `Status`; 502 `gateway_error` |
| GET | /sales/{id}/payment-links | Sales.Receive | – | list | – |
| POST | /sales/{id}/payment-links/{linkId}/cancel | Sales.Receive | – | link | 409 not Active |
| GET | /sales/{id}/gateway-payments | Sales.View | – | `[{id, providerPaymentId, method, amount, applied, excess, refunded, refundable, utr?, reviewStatus, matched, paidAt}]` | – |
| GET | /payments/gateway-excess | Sales.Receive | `?status=Open&page` | rows (invoice, customer, excess, paidAt) | – |
| POST | /payments/gateway-payments/{id}/apply | Sales.Receive | `{salesInvoiceId, amount, reason}` + Idempotency-Key | sale detail | 400 `SalesInvoiceId` (other customer, walk-in, cancelled, no due), `Amount` |
| POST | /sales/{id}/gateway-refunds | Sales.Refund (PG-D24) | `{gatewayPaymentId, amount, purpose, salesReturnId?, reason, expectedRefundable?}` + Idempotency-Key | 202 `GatewayRefundDto` | 400 `Amount` (caps), `GatewayPaymentId`; 502 → Failed, books unchanged (AC28) |
| GET | /sales/{id}/gateway-refunds | Sales.View | – | list | – |
| POST | /sales/{id}/gateway-refunds/{refundId}/retry | Sales.Refund | – | dto | 409 not Failed |
| POST | /sales/{id}/gateway-refunds/{refundId}/record-manual | Sales.Refund | `{accountId, paymentMethod, note}` | sale detail | 409 not Failed; 400 `Note` |
| POST | /sales/returns | existing | refund block + `gatewayPaymentId?` (PG-D26) | + `gatewayRefund?` | return commits first, then refund requested; rejection leaves a retry |
| POST | **/api/payments/webhooks/{provider}/{connectionId}** | Anonymous, rate limit `payment-webhook` (per IP), body ≤ 256 KB | raw body + signature header | 200 `{status}` applied / duplicate / unmatched / ignored | 400 bad signature (audited); 404 unknown connection/provider; 500 processing error (gateway redelivers, job retries) |
| GET | /reports/accounts/sales-payments | existing | `search` also matches provider payment id | + `provider`, `gatewayPaymentId` | – |

**Breaking changes:** `confirm` on a gateway attempt → 409; reversing a gateway payment → 400 `PaymentId` ("use gateway refund"); `UpiPaymentAttemptDto.payeeVpa/payeeName` nullable; `SalesPaymentDto` + `gatewayPaymentId?`, `providerPaymentId?`; webhook route unversioned on purpose (registered in the gateway dashboard).

## Implementation design
**`IPaymentGateway`** (`Infrastructure/Payments/`, one adapter per provider, keyed DI `AddKeyedScoped<IPaymentGateway, RazorpayGateway>(PaymentProvider.Razorpay)` + `PaymentGatewayRegistry`): `GetLimits` (PG-D29; Razorpay min ₹1, max confirmed in spike), `TestAsync`, `CreateUpiQrAsync` / `GetQrAsync` / `CloseQrAsync`, `CreateLinkAsync` (reference_id = link id) / `GetLinkAsync` / `CancelLinkAsync`, `GetPaymentAsync`, `CreateRefundAsync` / `FindRefundAsync`, `VerifyWebhookSignature` (HMAC-SHA256, fixed-time) and `ParseEvent`. Errors: `GatewayException(Unreachable|Timeout|Auth|Rejected, providerCode, sanitisedMessage)`. Amounts converted to paise exactly after the 2-dp rule.

**HTTP:** raw named `HttpClient "razorpay"`, System.Text.Json, basic auth per call; no SDK, no Polly (FI-D10). 10 s timeout; GETs retry twice with jitter; POSTs never auto-retried (links idempotent by reference_id, refunds reconciled by `FindRefundAsync`, orphan QR on timeout cancelled locally; later money follows PG-D5). New `GatewaySecretProtector` with its own purpose.

**`PaymentGatewayService`** (single state machine):
- QR create: tx1 (invoice lock, validate, close previous Pending as `NewQr`, insert attempt) → HTTP create (no lock) → tx2 (store ids, or Cancel `GatewayError` → 502 + fallback).
- `ApplyGatewayPaymentAsync` is the only confirmation path (webhook, poll, final check): lock invoice → attempt/link → advisory lock per provider payment id; existing GatewayPayment → Duplicate; UTR matches an active manual claim → matched, remainder to excess (PG-D19); else apply `min(amount, due)` via `SalesPaymentLedger.RecordEntryAsync` on the settlement account; claim the UTR; confirm the attempt only if still Pending; remainder → ReviewStatus Open + audit + notification; unique-index violation mapped to Duplicate.
- Actor: `SalesPayment.CreatedByUserId` = attempt/link creator; audit actor `webhook`/`system`. Job and webhook run in a DI scope with `CompanyContext.Set(companyId)` and an unrestricted branch context.
- Refund: tx1 (lock, cap check, reserve `RefundedAmount`, insert Requested) → HTTP → tx2 (accepted → Pending/Processed + local Refund/Reversal entry; Excess → `ExcessRefundedAmount`, no books; rejected → Failed, reservation released; timeout → Requested, job reconciles).
- Sale cancel/return cancels open attempts and links; gateway close retried by the job.

**Background job** `Api/Payments/PaymentGatewayMaintenanceService` (modelled on `NotificationMaintenanceService`, 15 s tick): claims due rows with `UPDATE … WHERE Id IN (SELECT … FOR UPDATE SKIP LOCKED LIMIT 50) RETURNING` (multi-instance safe, AC36); HTTP outside the transaction, re-check under lock.
- QR: every 30 s while Pending; at expiry close at the gateway first, then fetch payments (paid → apply, else Expired); errors retry every 60 s; at expiry + 30 min → NeedsReview + notify `Payments.GatewayManage` holders (PG-D21). Razorpay `close_by` = expiry + 2 min.
- Links: every 60 s for 30 min, then every 15 min, plus final check at expiry.
- Refunds: Requested/Pending every 2 min. Webhook events Received/Failed older than 1 min re-processed.
- Daily purge (advisory lock) of raw payloads older than 90 days.
- On-demand: `GET attempt` runs the same check when due; the POS polls every 5 s, so confirmation works even if the App Service sleeps.

**Config:** `PaymentGateway:PublicWebhookBaseUrl` (HTTPS; without it settings shows "not configured" and Enable is refused), `PaymentGateway:Enabled` (kill switch), `PaymentGateway:JobEnabled`. No secrets in config.

**Feature off (PG-D16):** create endpoints refuse; GET, cancel, webhook, job and refund status keep working; open-items count on the platform table. **Key-change block (PG-D30):** key id/secret, mode or provider change with open items → 409 `open_items` with counts; Disable and webhook-secret rotation always allowed.

## File-level plan (checkpoints)
| CP | Owner | Files (exclusive) |
|---|---|---|
| 1 DB | database-engineer | New entities `PaymentGatewayCatalogItem`, `PaymentGatewayConnection`, `PaymentLink`, `GatewayPayment`, `GatewayRefund`, `GatewayWebhookEvent`, `PaymentGatewayEnums`; modified `UpiPaymentAttempt`, `UpiPaymentAttemptStatus`, `PaymentProvider`, `SalesPayment`, `PaymentReferenceClaim`; `PaymentGatewayConfigurations.cs` (new), `SalesConfigurations.cs` (attempt/claim/payment parts), `SelloraDbContext.cs`; migration `AddPaymentGateway` + snapshot + validation SQL; `PermissionCatalog.cs`, `CompanyFeatureCatalog.cs` |
| 1T | test-engineer | Postgres: migration Up/Down with existing UPI rows, CK matrix, unique indexes, validation SQL clean |
| 2 Backend | backend-engineer | `Domain/Payments/GatewayModels.cs`, `Domain/Abstractions/IPaymentGatewayServices.cs`, `Infrastructure/Payments/*` (gateway, Razorpay adapter, registry, options, secret protector, connection/payment/refund/webhook services); modified `UpiPaymentService`, `SalesService`, `SalesPaymentLedger`, `PaymentReferences`, `CompanyFeatureService`, `DependencyInjection`, `PlatformAuditEvent`, audit constants; Api contracts, controllers `PlatformPaymentGatewaysController`, `PaymentGatewaySettingsController`, `PaymentWebhooksController`, `SalesController.Gateway.cs` (new partial), `SalesController.Upi.cs`, `SalesController.cs`, payments report; `Payments/PaymentGatewayMaintenanceService.cs`, `Payments/WebhookRateLimit.cs`, `Program.cs`, `appsettings.json` |
| 2T | test-engineer | `tests/Sellora.Tests/Payments/*`: `FakePaymentGateway`, signature/parse fixtures, state machine (AC12–AC28), excess/apply, refund cap, PG-D30, feature-off, no secrets in DTO/log/audit; Postgres: webhook vs poll race, two job instances, UTR match race, duplicate event |
| 3 Frontend | frontend-engineer | New `features/platform/platform-payment-gateways.*`, `features/masters/settings/payment-gateway-section/*`, `features/sales/payment-links/*`, `features/sales/gateway-excess-card/*`, `features/sales/gateway-refund-dialog/*`, `shared/payments/gateway-availability.service.ts`; modified `upi-qr-dialog/*`, `pos/pos.ts`, `sales-detail/*`, sales/settings/platform models + services + routes, receipt/payment reference display |
| 3T | test-engineer | Vitest specs for new/changed components and services; secrets never rendered; links hidden when the switch is off |
| 4 | devops-release-engineer | Release note (breaking items, rollback caveat), `PublicWebhookBaseUrl` per environment, Razorpay webhook registration runbook |

CP2 starts after CP1 is merged; CP3 wires HTTP only after the contract is approved.

## Decisions
- PG-D1 (owner, 2026-12-15): each company uses its own merchant account; money settles to the company's bank; Sellora never holds funds (no aggregator role).
- PG-D2 (owner, 2026-12-15): first adapter Razorpay; code behind a gateway abstraction (one adapter per provider; shared service for attempts, expiry, claims, ledger, audit); Cashfree is the second adapter later.
- PG-D3 (owner, 2026-12-15): all payment methods may go through the gateway; UPI is primary. v1 = gateway UPI dynamic QR at POS and sale detail, payment links (UPI/card/net banking on the customer's phone), card via gateway checkout/link. Physical card machine (EDC) integration is out (stays manual per CB-D1).
- PG-D4 (owner, 2026-12-15): confirmation both ways: webhook auto-confirm, plus background status check every ~30–60 s while Pending, plus a final check at expiry before marking Expired. QR validity is a company setting (5–30 min, default 15) for gateway QRs; this replaces UPI-D7/UPI-D9 lazy expiry for gateway attempts only (Level 1 unchanged).
- PG-D5 (owner, 2026-12-15): money arriving after expiry/cancel, or after the invoice was paid otherwise, is always recorded, never dropped: if the invoice still has a due, apply it; otherwise flag as excess payment for the user to refund via gateway, keep as customer advance, or apply.
- PG-D6 (owner, 2026-12-15): refunds of gateway payments go through the gateway API, full and partial.
- PG-D7 (owner, 2026-12-15): payment links are created from sale detail; v1 is copy/share link; WhatsApp/SMS sending depends on the notifications feature (later).
- PG-D8 (owner, 2026-12-15): v1 records the full (gross) amount into the settlement bank account (like CB-D3); gateway fees/MDR and settlement reconciliation are v2.
- PG-D9 (owner, 2026-12-15): one active gateway per company in v1.
- PG-D10 (owner, 2026-12-15): gateway down / POS offline falls back to the Level 1 shop UPI QR with manual UTR; UTR uniqueness via `PaymentReferenceClaims` prevents double counting.
- PG-D11 (owner, 2026-12-15): per-company "use gateway for" settings: UPI at POS (default off, because of the ~2% fee), payment links (default on), card (default on).
- PG-D12 (owner, 2026-12-15): merchant keys are entered only by the client admin with the new permission `Payments.GatewayManage`; keys encrypted at rest (Data Protection), never returned, last-4 hint only. Platform admins manage only the offered-gateway catalog and the per-company feature switch (new catalog code `PaymentGateway`), audited in `PlatformAuditEvents`.
- PG-D13 (owner, 2026-12-15): the webhook endpoint is anonymous but signature-verified per company, idempotent (same event twice = no change), and maps to the company via the connection id in the URL.
- PG-D14 (owner, 2026-12-15, Q1): no customer-advance concept in v1. Excess payments offer: refund through the gateway, apply to this invoice's due, or apply to another due invoice of the same customer. "Keep as customer advance" is hidden until the "allocate one receipt to many invoices" feature (CB-D5).
- PG-D15 (owner, 2026-12-15, Q2): one company-level gateway connection and one settlement account in v1; per-branch connections are revisited with multi-location.
- PG-D16 (owner, 2026-12-15, Q3): switching the feature off stops new attempts and links at once; webhooks and the background job keep processing existing attempts, links and refunds until they finish or expire; the platform admin sees the count of open items.
- PG-D17 (owner, 2026-12-15, Q4): refunds are capped at original amount minus already refunded; Pending/Failed refund status with retry; no refund of a refund; if the gateway refuses, a manual refund record is allowed only with an explicit "refunded outside Sellora" note.
- PG-D18 (owner, 2026-12-15, Q5): the gateway payment id is the primary unique reference for gateway payments; the UTR/RRN is stored when supplied. The Level 1 12-digit UTR check is adjusted for gateway providers in the design.
- PG-D19 (owner, 2026-12-15, Q6): a gateway report is matched to a manual fallback payment on UTR; with no UTR it is raised as excess for manual review, never guessed.
- PG-D20 (owner, 2026-12-15, Q7): test-mode payments record nothing in the books; test mode is for setup only (Test connection and a clearly labelled test QR).
- PG-D21 (owner, 2026-12-15, Q8): a failing final expiry check is retried for 30 minutes after expiry, then the attempt is marked Needs review and the admin is notified; later money still follows PG-D5.
- PG-D22 (owner, 2026-12-15, Q9): the gateway UPI QR on POS and on sale detail follows the "UPI at POS" switch; payment links follow their own switch.
- PG-D23 (owner, 2026-12-15, Q10): payment links: customer optional; several open links allowed but their total open amount may not exceed the due; fixed 7-day validity in v1.
- PG-D24 (owner, 2026-12-15, Q11): gateway refunds use the existing sales-refund permission, no extra approval in v1, always audited.
- PG-D25 (owner, 2026-12-15, Q12): allowed methods are passed to the gateway where its API supports it; otherwise the switch only hides Sellora's own entry point.
- PG-D26 (owner, 2026-12-15, Q13): on sale return/cancel the user chooses the refund method, defaulting to the original gateway method.
- PG-D27 (owner, 2026-12-15, Q14): the gateway's own customer receipts/SMS stay at gateway defaults; the company name comes from the merchant account.
- PG-D28 (owner, 2026-12-15, Q15): webhook events store the needed fields plus a payload hash; raw bodies are kept 90 days, then purged.
- PG-D29 (owner, 2026-12-15, Q16): minimum/maximum amounts come from each adapter; Sellora rejects out-of-range amounts before calling the gateway.
- PG-D30 (owner, 2026-12-15, Q17): key, mode or merchant-account changes are blocked while attempts, links or refunds are open; Disable is always allowed.
- PG-D31 (owner, 2026-12-15, DQ1): excess money stays off the ledger until resolved; "apply" creates the payment, an excess refund never touches the books.
- PG-D32 (owner, 2026-12-15, DQ2): card at the POS goes through a payment link only (shown as QR/link); no embedded Razorpay Checkout.js.
- PG-D33 (owner, 2026-12-15, DQ3): a refund that fails after the gateway accepted it is marked NeedsReview and notified; the local refund entry stays; retry reuses the same local entry or the admin records "refunded outside Sellora".
- PG-D34 (owner, 2026-12-15, DQ4): new gateway refunds stay allowed while the connection holds keys, even with the feature off or the gateway un-offered.
- PG-D35 (owner, 2026-12-15, DQ5): gateway payments with no Sellora QR/link are stored as Unmatched webhook events only; no money is recorded.
- PG-D36 (owner, 2026-12-15, DQ6): net banking maps to the existing method BankTransfer with Provider = gateway; no new method.
- PG-D37 (lead, CP1T): `CK_PaymentGatewayConnections_Enabled` let a NULL `LastTestResult` pass (a NULL CHECK counts as true); fixed with `COALESCE` in migration `FixPaymentGatewayEnabledCheck` (separate migration, the model snapshot is not hand-edited). The validation smoke insert now sets `ClosedAt`.
- PG-D38 (lead, CP2): routes follow the code: the return route is `/sales-returns`; availability, excess list and apply-excess live in `SalesController.Gateway` with absolute routes. Refund retry and record-manual also accept `NeedsReview` (PG-D33).
- PG-D39 (lead, CP2): the settlement account must be a company-level Bank account (branch accounts refused), per PG-D15.
- PG-D40 (lead, CP2): a gateway payment matched to a manual fallback payment (PG-D19) counts min(Amount, matched payment) as settled; validation G7 updated to match.
- PG-D41 (lead, CP2): an excess refund reserves `ExcessRefundedAmount` when requested and releases it on failure; gateway refunds act only on payments of the same invoice; job/webhook notifications to `Payments.GatewayManage` holders are written without an actor; an unmatched webhook stays `Received` for 5 minutes before `Unmatched` so a just-created QR id can be saved.
- PG-D42 (lead, CP2): Razorpay QR responses give only `image_url`, so `qrPayload` is null for Razorpay (the UI shows the image). Wallet/EMI/paylater have no mapping in v1: a QR payment maps to Upi, a link payment to BankTransfer. To confirm in the Razorpay sandbox: QR body fields and `close_by` minimum, notes copied to payments, `qr_code.credited`/`payment_link.paid` payloads, UTR source fields (`acquirer_data.rrn`, `upi_transaction_id`, `bank_transaction_id`), link `options.checkout.method` and `reference_id` lookup, amount limits (assumed ₹1–₹1,00,000), refund `receipt` echo and late `refund.failed`, "already closed" error wording, payments left `authorized` without auto-capture.
- PG-D43 (lead, CP3): the frontend follows the C# contracts where the spec table is silent (webhook URL fields; 409 `open_items` counts `attempts`/`links`/`refunds` at the problem body's top level). The settlement picker filters `GET /financial-accounts/options` to company-level Bank accounts. Refund and apply-excess stay visible when the gateway is unavailable (PG-D16/D34); only QR and link creation are hidden. "Apply to another invoice" lists the same customer's completed invoices with a due.
- PG-D44 (lead, review): code review found no Blocker/Major. Fixed: the sales invoice print now lists each non-reversed payment's proof (UPI/bank transfer UTR, card network + last 4 + approval code, or the gateway payment id when no UTR) — a gap that predates this feature (UPI-D15/D25, CB-D7).
- PG-D45 (lead, review): accepted as follow-ups, not v1 blockers (money is safe in each): (1) a re-processed stored webhook event may be relabelled Applied→Duplicate; (2) bad-signature audit rows are throttled only by the per-IP rate limit; (3) the event id comes from the unsigned `X-Razorpay-Event-Id` header, so a replayed body with a new id stores another event row (bookings still dedup on the provider payment id) — dedup on `PayloadSha256` later; (4) settings GET returns 404 with no offered-provider list, the UI defaults to Razorpay (only offered provider); (5) `FixPaymentGatewayEnabledCheck` has no data repair — safe because neither migration has been deployed.
- PG-D46 (lead, CI #127): a gateway PaymentReversal no longer lowers `GatewayPayments.AppliedAmount`; it stays the gross amount booked and the reversed money is counted in `RefundedAmount`. Lowering it made a fully reversed payment show its whole amount as excess (refundable a second time from the excess card). Validation G5 now checks Applied = gross of linked Payment entries.
- PG-D47 (lead, CI #127): `AddPaymentGateway.Down` restores NOT NULL on `PayeeVpa`, `PayeeName` and `PaymentReferenceClaims.SalesPaymentId` without placeholder defaults (the Down guard already refuses while gateway rows exist), so Down returns exactly the previous schema. Follow-up: an HTTP-level two-company isolation test for the gateway endpoints (the isolation world has the feature off).

## Deployment notes
- Migrations: `AddPaymentGateway`, then `FixPaymentGatewayEnabledCheck`. Data validation G1b–G10 runs on every deploy from `backend/db/validation/V__payment-gateway-validation.sql` (Sellora.DbMigrator, on-violation warn); the one-off G1 row-count comparison and the unique-index smoke test stay in `Migrations/Sql/20261215083037_AddPaymentGateway.validation.sql` for a manual run. Never rely on startup auto-migrate (D10).
- Config per environment: `PaymentGateway:PublicWebhookBaseUrl` (HTTPS), `PaymentGateway:Enabled`, `PaymentGateway:JobEnabled`. Data Protection keys must stay persisted (they decrypt merchant keys).
- New permission `Payments.GatewayManage` (Administrator has it implicitly). New company feature `PaymentGateway` (off by default).
- Breaking API changes (API and frontend ship together): manual confirm on a gateway attempt → 409 `gateway_attempt`; reversing a gateway payment → 400 `PaymentId`; nullable `payeeVpa`/`payeeName`/`intentUri` and status `NeedsReview` on UPI attempts; new DTO fields on attempts, sales payments, returns and the sales-payments report.
- App-only rollback is unsafe once any gateway attempt or `NeedsReview` row exists: restore the snapshot and the previous build.
