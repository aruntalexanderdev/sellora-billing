-- sellora:description Payment gateway G1b-G10 (catalog + permission seed, attempt/claim/payment ownership, applied/refunded/excess money, settlement account)
-- sellora:on-violation warn
-- Applied by Sellora.DbMigrator on every deploy (docs/features/db-release-automation.md); can still be run by hand with psql.
-- docs/features/payment-gateway.md, "Database design" and Decisions PG-D18/D19/D40/D46. Read-only; EVERY query must return no rows.
-- Same checks as Migrations/Sql/20261215083037_AddPaymentGateway.validation.sql without its two one-off parts, which a read-only rerun cannot do:
--   G1 (row counts before and after the migration must be equal) and the BEGIN ... ROLLBACK smoke test of the unique indexes.

-- G1b seed: the three catalog rows and the Payments.GatewayManage permission exist.
SELECT 'G1b' AS chk, 'catalog row missing: ' || x.p AS detail
FROM (VALUES ('Razorpay'), ('Cashfree'), ('PhonePe')) x(p)
WHERE NOT EXISTS (SELECT 1 FROM "PaymentGatewayCatalogItems" c WHERE c."Provider" = x.p)
UNION ALL
SELECT 'G1b', 'permission missing: Payments.GatewayManage'
WHERE NOT EXISTS (SELECT 1 FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage');

-- G2 a Manual attempt without its payee snapshot.
SELECT 'G2' AS chk, u."CompanyId", u."Id" AS "AttemptId"
FROM "UpiPaymentAttempts" u
WHERE u."Provider" = 'Manual' AND (u."PayeeVpa" IS NULL OR u."PayeeName" IS NULL);

-- G3 a reference claim with both or neither owner.
SELECT 'G3' AS chk, c."CompanyId", c."Id" AS "ClaimId"
FROM "PaymentReferenceClaims" c
WHERE num_nonnulls(c."SalesPaymentId", c."GatewayPaymentId") <> 1;

-- G4 a sales payment with a gateway provider but no gateway payment, or the reverse.
SELECT 'G4' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId"
FROM "SalesPayments" p
WHERE (p."GatewayPaymentId" IS NULL) <> (p."Provider" IS NULL OR p."Provider" = 'Manual');

-- G5 AppliedAmount differs from the gross of linked Payment entries (PG-D46: a reversal is counted in RefundedAmount, not subtracted here).
SELECT 'G5' AS chk, g."CompanyId", g."Id" AS "GatewayPaymentId", g."AppliedAmount", COALESCE(s.gross, 0) AS "LinkedGross"
FROM "GatewayPayments" g
LEFT JOIN (SELECT p."GatewayPaymentId" AS gid, SUM(p."Amount") AS gross
           FROM "SalesPayments" p
           WHERE p."GatewayPaymentId" IS NOT NULL AND p."Kind" = 'Payment'
           GROUP BY p."GatewayPaymentId") s ON s.gid = g."Id"
WHERE g."AppliedAmount" <> COALESCE(s.gross, 0);

-- G6 RefundedAmount differs from the sum of refunds that did not fail.
SELECT 'G6' AS chk, g."CompanyId", g."Id" AS "GatewayPaymentId", g."RefundedAmount", COALESCE(r.total, 0) AS "RefundsNotFailed"
FROM "GatewayPayments" g
LEFT JOIN (SELECT "GatewayPaymentId" AS gid, SUM("Amount") AS total FROM "GatewayRefunds" WHERE "Status" <> 'Failed' GROUP BY "GatewayPaymentId") r ON r.gid = g."Id"
WHERE g."RefundedAmount" <> COALESCE(r.total, 0);

-- G7 ReviewStatus is Open exactly when money is left to decide on: Amount - Applied - ExcessRefunded - the matched manual payment (PG-D19/D40, capped at Amount) > 0.
SELECT 'G7' AS chk, g."CompanyId", g."Id" AS "GatewayPaymentId", g."ReviewStatus"
FROM "GatewayPayments" g
LEFT JOIN "SalesPayments" m ON m."Id" = g."MatchedSalesPaymentId"
WHERE (g."ReviewStatus" = 'Open') <> (g."Amount" - g."AppliedAmount" - g."ExcessRefundedAmount" - LEAST(g."Amount", COALESCE(m."Amount", 0)) > 0);

-- G8 an Enabled connection in Test mode, untested, or without a settlement account or a secret (also CK_PaymentGatewayConnections_Enabled).
SELECT 'G8' AS chk, c."CompanyId", c."Id" AS "ConnectionId"
FROM "PaymentGatewayConnections" c
WHERE c."Status" = 'Enabled'
  AND (c."Mode" <> 'Live' OR c."LastTestResult" IS DISTINCT FROM 'Success' OR c."SettlementAccountId" IS NULL
       OR c."KeyIdProtected" IS NULL OR c."KeySecretProtected" IS NULL OR c."WebhookSecretProtected" IS NULL);

-- G9 a confirmed gateway QR with no gateway payment, or booked to another account than the connection's settlement account.
--    The paid amount may differ from the QR amount (overpaid -> excess, underpaid -> the due stays), so amounts are not compared.
SELECT 'G9' AS chk, a."CompanyId", a."Id" AS "AttemptId"
FROM "UpiPaymentAttempts" a
LEFT JOIN "GatewayPayments" g ON g."UpiPaymentAttemptId" = a."Id"
WHERE a."Provider" <> 'Manual' AND a."Status" = 'Confirmed'
  AND (g."Id" IS NULL OR a."AccountId" IS DISTINCT FROM (SELECT c."SettlementAccountId" FROM "PaymentGatewayConnections" c WHERE c."Id" = a."ConnectionId"));

-- G10 an applied gateway payment whose ledger entry is on another account than the connection's settlement account.
SELECT 'G10' AS chk, p."Id" AS "SalesPaymentId", p."SalesInvoiceId"
FROM "SalesPayments" p
JOIN "GatewayPayments" g ON g."Id" = p."GatewayPaymentId"
JOIN "PaymentGatewayConnections" c ON c."Id" = g."ConnectionId"
JOIN "FinancialTransactions" f ON f."SalesPaymentId" = p."Id"
WHERE f."AccountId" IS DISTINCT FROM c."SettlementAccountId";
