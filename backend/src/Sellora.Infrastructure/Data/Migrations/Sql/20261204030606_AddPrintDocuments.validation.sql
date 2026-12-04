-- print-documents validation (run by the release engineer after applying AddPrintDocuments). NOT executed by the migration. Every query must return 0 rows.
SELECT "Id" FROM "SalesInvoices" WHERE "CustomerName" IS NULL;
SELECT "Id" FROM "SalesInvoiceLines" WHERE "ProductName" IS NULL;
SELECT "Id" FROM "BusinessSettings" WHERE "GstRegistrationType" IS NULL OR "GstRegistrationType" NOT IN ('Regular', 'Composition');
SELECT "CompanyId" FROM "PrintSettings" WHERE "BranchId" IS NULL GROUP BY 1 HAVING COUNT(*) > 1;
SELECT p."Id" FROM "PrintSettings" p JOIN "Branches" b ON b."Id" = p."BranchId" WHERE b."CompanyId" <> p."CompanyId";
-- Also compare before/after: SELECT count(*) FROM "BusinessSettings", "SalesInvoices", "SalesInvoiceLines", "Customers" (unchanged by this migration).
