-- print-documents backfill (docs/features/print-documents.md, PD-D27/PD-D29). FROZEN: part of migration AddPrintDocuments.
-- Copies the CURRENT customer / state / product display data onto existing sales invoices and lines (history has no earlier values).
-- Idempotent: only rows whose snapshot is still NULL are touched. New rows are written by the sales service.
UPDATE "SalesInvoices" i
SET "CustomerName"      = c."Name",
    "CustomerPhone"     = c."Phone",
    "CustomerAddress"   = c."Address",
    "CustomerGstin"     = c."Gstin",
    "CustomerStateName" = (SELECT s."Name" FROM "States" s WHERE s."Id" = c."StateId")
FROM "Customers" c
WHERE c."Id" = i."CustomerId" AND i."CustomerName" IS NULL;

UPDATE "SalesInvoiceLines" l
SET "ProductName" = p."Name"
FROM "Products" p
WHERE p."Id" = l."ProductId" AND l."ProductName" IS NULL;
