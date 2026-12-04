-- sellora:description Card and bank transfer payments C1-C6 (reference, Bank account, claim, card details, ReceivedOn, purchase reference)
-- sellora:on-violation warn
-- Applied by Sellora.DbMigrator on every deploy (docs/features/db-release-automation.md); can still be run by hand with psql.
-- docs/features/card-bank-transfer-payments.md, "Database design". Read-only; EVERY query must return no rows.
-- Payments that predate the feature have no Provider and may have no Reference and are never flagged: "created after deploy" = "Provider IS NOT NULL" (every new card / bank transfer payment is Manual).
-- Not expressible as static SQL (run by the release engineer BEFORE the migration; expected 0 rows, otherwise the new CHECK constraints fail):
--   SELECT p."Id", p."PaymentMethod", p."Reference" FROM "SalesPayments" p
--   WHERE p."Kind" = 'Payment' AND p."Reference" IS NOT NULL
--     AND ((p."PaymentMethod" = 'BankTransfer' AND p."Reference" !~ '^[A-Z0-9]{6,22}$')
--       OR (p."PaymentMethod" = 'Card' AND p."Reference" !~ '^[A-Z0-9]{4,12}$'));
-- Row counts, run before and after the migration, results must be equal:
--   SELECT 'SalesPayments' t, count(*) FROM "SalesPayments" UNION ALL SELECT 'PurchasePayments', count(*) FROM "PurchasePayments" UNION ALL SELECT 'PaymentReferenceClaims', count(*) FROM "PaymentReferenceClaims" UNION ALL SELECT 'FinancialTransactions', count(*) FROM "FinancialTransactions";

-- C1 a card / bank transfer payment created after deploy (Provider set) without a reference, or not booked on a Bank account.
SELECT 'C1' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId", p."PaymentMethod"
FROM "SalesPayments" p
LEFT JOIN "FinancialTransactions" t ON t."SalesPaymentId" = p."Id" AND t."Type" = 'CustomerPayment'
LEFT JOIN "FinancialAccounts" a ON a."Id" = t."AccountId"
WHERE p."PaymentMethod" IN ('Card', 'BankTransfer') AND p."Kind" = 'Payment' AND p."Provider" IS NOT NULL
  AND (p."Reference" IS NULL OR a."Id" IS NULL OR a."Kind" <> 'Bank');

-- C2 a bank transfer payment created after deploy without its UTR claim (card references are never claimed, CB-D6).
SELECT 'C2' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId"
FROM "SalesPayments" p
LEFT JOIN "PaymentReferenceClaims" c ON c."SalesPaymentId" = p."Id"
WHERE p."PaymentMethod" = 'BankTransfer' AND p."Kind" = 'Payment' AND p."Provider" IS NOT NULL
  AND c."Id" IS NULL;

-- C3 card details or ReceivedOn on the wrong rows (also enforced by CK_SalesPayments_CardDetails / CK_SalesPayments_ReceivedOn).
SELECT 'C3' AS chk, p."Id" AS "SalesPaymentId", p."PaymentMethod", p."Kind"
FROM "SalesPayments" p
WHERE ((p."CardLast4" IS NOT NULL OR p."CardNetwork" IS NOT NULL) AND (p."PaymentMethod" <> 'Card' OR p."Kind" <> 'Payment'))
   OR (p."ReceivedOn" IS NOT NULL AND (p."PaymentMethod" <> 'BankTransfer' OR p."Kind" <> 'Payment'));

-- C4 ReceivedOn before the invoice date or later than the day after the payment was recorded (CB-D10: information only).
SELECT 'C4' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId", p."ReceivedOn"
FROM "SalesPayments" p
JOIN "SalesInvoices" i ON i."Id" = p."SalesInvoiceId"
WHERE p."ReceivedOn" IS NOT NULL
  AND (p."ReceivedOn" < i."InvoiceDate" OR p."ReceivedOn" > (p."CreatedAt" AT TIME ZONE 'UTC')::date + 1);

-- C5 the ledger entry's SourceReference differs from the payment's reference (card / bank transfer payments created after deploy).
SELECT 'C5' AS chk, p."Id" AS "SalesPaymentId", t."Id" AS "TransactionId"
FROM "SalesPayments" p
JOIN "FinancialTransactions" t ON t."SalesPaymentId" = p."Id" AND t."Type" = 'CustomerPayment'
WHERE p."PaymentMethod" IN ('Card', 'BankTransfer') AND p."Kind" = 'Payment' AND p."Provider" IS NOT NULL
  AND t."SourceReference" IS DISTINCT FROM p."Reference";

-- C6 a purchase payment reference on a method other than Card / BankTransfer or on a refund / reversal (also enforced by CK_PurchasePayments_Reference).
SELECT 'C6' AS chk, p."Id" AS "PurchasePaymentId", p."PurchaseOrderId", p."PaymentMethod", p."Kind"
FROM "PurchasePayments" p
WHERE p."Reference" IS NOT NULL
  AND (p."Kind" <> 'Payment' OR p."PaymentMethod" NOT IN ('Card', 'BankTransfer'));
