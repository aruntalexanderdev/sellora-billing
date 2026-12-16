-- Payment gateway (docs/features/payment-gateway.md, Database design) validation. Run by the release engineer after applying AddPaymentGateway. NOT executed by the migration.
-- Every query below must return 0 rows unless stated. Migration is additive: no backfill, existing rows must satisfy every new CK.

-- G1 row counts of the touched tables: run BEFORE and AFTER the migration and compare (must be identical; new tables must be empty except the catalog).
SELECT 'SalesPayments' t, count(*) FROM "SalesPayments" UNION ALL SELECT 'UpiPaymentAttempts', count(*) FROM "UpiPaymentAttempts"
UNION ALL SELECT 'PaymentReferenceClaims', count(*) FROM "PaymentReferenceClaims" UNION ALL SELECT 'FinancialTransactions', count(*) FROM "FinancialTransactions"
UNION ALL SELECT 'GatewayPayments', count(*) FROM "GatewayPayments" UNION ALL SELECT 'PaymentGatewayConnections', count(*) FROM "PaymentGatewayConnections"
UNION ALL SELECT 'PaymentGatewayCatalogItems (expect 3)', count(*) FROM "PaymentGatewayCatalogItems";

-- G1b seed: catalog rows and permission present (0 rows = ok).
SELECT x.p FROM (VALUES ('Razorpay'),('Cashfree'),('PhonePe')) x(p) WHERE NOT EXISTS (SELECT 1 FROM "PaymentGatewayCatalogItems" c WHERE c."Provider" = x.p);
SELECT 'permission-missing' WHERE NOT EXISTS (SELECT 1 FROM "Permissions" WHERE "Code" = 'Payments.GatewayManage');

-- G2 Manual attempt without payee snapshot.
SELECT "Id" FROM "UpiPaymentAttempts" WHERE "Provider" = 'Manual' AND ("PayeeVpa" IS NULL OR "PayeeName" IS NULL);

-- G3 claim with both or neither owner.
SELECT "Id" FROM "PaymentReferenceClaims" WHERE num_nonnulls("SalesPaymentId", "GatewayPaymentId") <> 1;

-- G4 gateway-provider SalesPayment without GatewayPaymentId, or the reverse.
SELECT "Id" FROM "SalesPayments" WHERE ("GatewayPaymentId" IS NULL) <> ("Provider" IS NULL OR "Provider" = 'Manual');

-- G5 AppliedAmount differs from the gross of linked payment entries (PG-D46: a reversal is counted in RefundedAmount, not subtracted here).
SELECT g."Id", g."AppliedAmount", COALESCE(s.gross, 0) AS linked_gross FROM "GatewayPayments" g
LEFT JOIN (SELECT p."GatewayPaymentId" gid, SUM(p."Amount") AS gross
           FROM "SalesPayments" p
           WHERE p."GatewayPaymentId" IS NOT NULL AND p."Kind" = 'Payment' GROUP BY p."GatewayPaymentId") s ON s.gid = g."Id"
WHERE g."AppliedAmount" <> COALESCE(s.gross, 0);

-- G6 RefundedAmount differs from the sum of non-Failed refunds.
SELECT g."Id" FROM "GatewayPayments" g
LEFT JOIN (SELECT "GatewayPaymentId" gid, SUM("Amount") a FROM "GatewayRefunds" WHERE "Status" <> 'Failed' GROUP BY 1) r ON r.gid = g."Id"
WHERE g."RefundedAmount" <> COALESCE(r.a, 0);

-- G7 ReviewStatus inconsistent with the remainder (Open <=> Amount - Applied - ExcessRefunded - matched manual payment > 0).
--    A payment matched to a manual fallback payment (PG-D19) counts that payment's amount, capped at Amount, as settled.
SELECT g."Id" FROM "GatewayPayments" g
LEFT JOIN "SalesPayments" m ON m."Id" = g."MatchedSalesPaymentId"
WHERE (g."ReviewStatus" = 'Open') <> (g."Amount" - g."AppliedAmount" - g."ExcessRefundedAmount" - LEAST(g."Amount", COALESCE(m."Amount", 0)) > 0);

-- G8 Enabled connection in Test mode or without secrets.
SELECT "Id" FROM "PaymentGatewayConnections"
WHERE "Status" = 'Enabled' AND ("Mode" <> 'Live' OR "LastTestResult" IS DISTINCT FROM 'Success' OR "SettlementAccountId" IS NULL
   OR "KeyIdProtected" IS NULL OR "KeySecretProtected" IS NULL OR "WebhookSecretProtected" IS NULL);

-- G9 confirmed gateway attempt with no linked GatewayPayment, or booked to another account than the connection's settlement account.
--    The paid amount may differ from the QR amount (edge case: overpaid -> excess, underpaid -> due stays), so amounts are not compared.
SELECT a."Id" FROM "UpiPaymentAttempts" a
LEFT JOIN "GatewayPayments" g ON g."UpiPaymentAttemptId" = a."Id"
WHERE a."Provider" <> 'Manual' AND a."Status" = 'Confirmed' AND (g."Id" IS NULL OR a."AccountId" IS DISTINCT FROM
      (SELECT c."SettlementAccountId" FROM "PaymentGatewayConnections" c WHERE c."Id" = a."ConnectionId"));

-- G10 applied gateway payment whose ledger account differs from the connection's settlement account.
SELECT p."Id" FROM "SalesPayments" p
JOIN "GatewayPayments" g ON g."Id" = p."GatewayPaymentId"
JOIN "PaymentGatewayConnections" c ON c."Id" = g."ConnectionId"
JOIN "FinancialTransactions" f ON f."SalesPaymentId" = p."Id"
WHERE f."AccountId" IS DISTINCT FROM c."SettlementAccountId";

-- Smoke test of the unique indexes (PG-D18, D13): needs an existing company, invoice and user; rolls back everything.
-- Expected: both inserts of the pair fail with unique_violation (the DO block raises NOTICE 'ok'); nothing persists.
BEGIN;
DO $$
DECLARE c uuid; u uuid; conn uuid := gen_random_uuid(); inv uuid; acct uuid; att uuid := gen_random_uuid(); gp uuid := gen_random_uuid(); fails int := 0;
BEGIN
  SELECT "CompanyId", "Id" INTO c, inv FROM "SalesInvoices" LIMIT 1;
  IF c IS NULL THEN RAISE NOTICE 'skipped: no sales invoice to hang the smoke rows on'; RETURN; END IF;
  SELECT "Id" INTO u FROM "Users" LIMIT 1;
  INSERT INTO "PaymentGatewayConnections" ("Id","CompanyId","Provider","CreatedAt","CreatedByUserId") VALUES (conn, c, 'Razorpay', now(), u)
    ON CONFLICT DO NOTHING;
  IF NOT EXISTS (SELECT 1 FROM "PaymentGatewayConnections" WHERE "Id" = conn) THEN RAISE NOTICE 'skipped: company already has a connection'; RETURN; END IF;
  INSERT INTO "UpiPaymentAttempts" ("Id","CompanyId","SalesInvoiceId","AccountId","Provider","Status","Amount","ExpiresAt","CreatedAt","CreatedByUserId","ConnectionId","ProviderQrId","ClosedAt")
    SELECT att, c, inv, f."Id", 'Razorpay', 'Cancelled', 1, now(), now(), u, conn, 'qr_smoke', now() FROM "FinancialAccounts" f WHERE f."CompanyId" = c LIMIT 1;
  INSERT INTO "GatewayPayments" ("Id","CompanyId","ConnectionId","SalesInvoiceId","Provider","ProviderPaymentId","UpiPaymentAttemptId","Method","Amount","PaidAt","CapturedVia","CreatedAt")
    VALUES (gp, c, conn, inv, 'Razorpay', 'pay_smoke', att, 'Upi', 1, now(), 'Webhook', now());
  BEGIN
    INSERT INTO "GatewayPayments" ("Id","CompanyId","ConnectionId","SalesInvoiceId","Provider","ProviderPaymentId","UpiPaymentAttemptId","Method","Amount","PaidAt","CapturedVia","CreatedAt")
      VALUES (gen_random_uuid(), c, conn, inv, 'Razorpay', 'pay_smoke', att, 'Upi', 1, now(), 'Webhook', now());
  EXCEPTION WHEN unique_violation THEN fails := fails + 1; END;
  BEGIN
    INSERT INTO "GatewayWebhookEvents" ("Id","CompanyId","ConnectionId","Provider","ProviderEventId","EventType","PayloadSha256","Outcome","ReceivedAt","Attempts")
      VALUES (gen_random_uuid(), c, conn, 'Razorpay', 'evt_smoke', 'payment.captured', repeat('a',64), 'Received', now(), 0);
    INSERT INTO "GatewayWebhookEvents" ("Id","CompanyId","ConnectionId","Provider","ProviderEventId","EventType","PayloadSha256","Outcome","ReceivedAt","Attempts")
      VALUES (gen_random_uuid(), c, conn, 'Razorpay', 'evt_smoke', 'payment.captured', repeat('a',64), 'Received', now(), 0);
  EXCEPTION WHEN unique_violation THEN fails := fails + 1; END;
  IF fails = 2 THEN RAISE NOTICE 'ok: both unique indexes enforced'; ELSE RAISE EXCEPTION 'smoke test failed: % of 2 unique violations raised', fails; END IF;
END $$;
ROLLBACK;
