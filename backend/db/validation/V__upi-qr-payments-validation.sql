-- sellora:description UPI QR payments U1-U7 (VPA on Bank only, UTR claims, attempt/payment consistency)
-- sellora:on-violation warn
-- Applied by Sellora.DbMigrator on every deploy (docs/features/db-release-automation.md); can still be run by hand with psql.
-- docs/features/upi-qr-payments.md, "Database design". Read-only; EVERY query must return no rows.
-- Payments that predate the feature have no Provider and no Reference (AC20) and are never flagged: "created after deploy" = "Provider IS NOT NULL" (every new UPI payment is Manual).
-- Not expressible as static SQL (run by the release engineer before and after the migration, results must be equal):
--   SELECT 'SalesPayments' t, count(*) FROM "SalesPayments" UNION ALL SELECT 'FinancialAccounts', count(*) FROM "FinancialAccounts" UNION ALL SELECT 'FinancialTransactions', count(*) FROM "FinancialTransactions";

-- U1 a VPA / payee on a non-Bank account, or only one of the two (also enforced by CK_FinancialAccounts_Upi).
SELECT 'U1' AS chk, a."CompanyId", a."Id" AS "AccountId", a."Kind"
FROM "FinancialAccounts" a
WHERE ("UpiVpa" IS NULL) <> ("UpiPayeeName" IS NULL)
   OR ("UpiVpa" IS NOT NULL AND a."Kind" <> 'Bank');

-- U2 duplicate active claims for one (company, method, reference).
SELECT 'U2' AS chk, c."CompanyId", c."PaymentMethod", c."Reference", count(*) AS "ActiveClaims"
FROM "PaymentReferenceClaims" c
WHERE c."ReleasedAt" IS NULL
GROUP BY c."CompanyId", c."PaymentMethod", c."Reference"
HAVING count(*) > 1;

-- U3 an active claim on a reversed payment, or a claim whose reference / method differs from its payment.
SELECT 'U3' AS chk, c."CompanyId", c."Id" AS "ClaimId", c."SalesPaymentId"
FROM "PaymentReferenceClaims" c
JOIN "SalesPayments" p ON p."Id" = c."SalesPaymentId"
WHERE (c."ReleasedAt" IS NULL AND EXISTS (SELECT 1 FROM "SalesPayments" r WHERE r."ReversesPaymentId" = p."Id"))
   OR c."Reference" IS DISTINCT FROM p."Reference"
   OR c."PaymentMethod" <> p."PaymentMethod";

-- U4 a UPI payment created after deploy (Provider set) without UTR, claim or Bank account.
SELECT 'U4' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId"
FROM "SalesPayments" p
LEFT JOIN "PaymentReferenceClaims" c ON c."SalesPaymentId" = p."Id"
LEFT JOIN "FinancialTransactions" t ON t."SalesPaymentId" = p."Id" AND t."Type" = 'CustomerPayment'
LEFT JOIN "FinancialAccounts" a ON a."Id" = t."AccountId"
WHERE p."PaymentMethod" = 'Upi' AND p."Kind" = 'Payment' AND p."Provider" IS NOT NULL
  AND (p."Reference" IS NULL OR c."Id" IS NULL OR a."Id" IS NULL OR a."Kind" <> 'Bank');

-- U5 a confirmed attempt whose payment differs in amount, account or VPA.
SELECT 'U5' AS chk, u."CompanyId", u."Id" AS "AttemptId", u."ConfirmedSalesPaymentId"
FROM "UpiPaymentAttempts" u
JOIN "SalesPayments" p ON p."Id" = u."ConfirmedSalesPaymentId"
LEFT JOIN "FinancialTransactions" t ON t."SalesPaymentId" = p."Id" AND t."Type" = 'CustomerPayment'
WHERE u."Status" = 'Confirmed'
  AND (p."Amount" <> u."Amount" OR t."AccountId" IS DISTINCT FROM u."AccountId" OR p."UpiVpa" IS DISTINCT FROM u."PayeeVpa");

-- U6 more than one Pending attempt per invoice, or a Confirmed attempt for another invoice's payment (also enforced by index / FK).
SELECT 'U6' AS chk, u."SalesInvoiceId", count(*) AS "Pending"
FROM "UpiPaymentAttempts" u
WHERE u."Status" = 'Pending'
GROUP BY u."SalesInvoiceId"
HAVING count(*) > 1
UNION ALL
SELECT 'U6', u."SalesInvoiceId", 1
FROM "UpiPaymentAttempts" u
JOIN "SalesPayments" p ON p."Id" = u."ConfirmedSalesPaymentId"
WHERE p."SalesInvoiceId" <> u."SalesInvoiceId";

-- U7 a claim released without its reversal entry, or the other way round (also enforced by CK_PaymentReferenceClaims_Released).
SELECT 'U7' AS chk, c."CompanyId", c."Id" AS "ClaimId", c."SalesPaymentId"
FROM "PaymentReferenceClaims" c
WHERE (c."ReleasedAt" IS NULL) <> (c."ReleasedBySalesPaymentId" IS NULL);
