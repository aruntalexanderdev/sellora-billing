-- sellora:description R5a offers O1-O6 (invoice snapshots add up, one company per offer, branch offer limits)
-- sellora:on-violation warn
-- Applied by Sellora.DbMigrator on every deploy (docs/features/db-release-automation.md); can still be run by hand with psql.
-- docs/features/r5a-offers.md, "Database design". Read-only; EVERY query must return no rows.

-- O1 the header bill offer is not the sum of the line shares.
SELECT 'O1' AS chk, i."CompanyId", i."Id" AS "SalesInvoiceId", i."BillOfferAmount", COALESCE(sum(l."BillOfferShare"), 0) AS "LineShares"
FROM "SalesInvoices" i
LEFT JOIN "SalesInvoiceLines" l ON l."SalesInvoiceId" = i."Id"
GROUP BY i."CompanyId", i."Id", i."BillOfferAmount"
HAVING i."BillOfferAmount" <> COALESCE(sum(l."BillOfferShare"), 0);

-- O2 a line offer that belongs to another company, or to another branch than the invoice's.
SELECT 'O2' AS chk, i."CompanyId", l."Id" AS "SalesInvoiceLineId", l."OfferId"
FROM "SalesInvoiceLines" l
JOIN "SalesInvoices" i ON i."Id" = l."SalesInvoiceId"
JOIN "Offers" o ON o."Id" = l."OfferId"
WHERE o."CompanyId" <> i."CompanyId" OR (o."BranchId" IS NOT NULL AND o."BranchId" <> i."BranchId");

-- O3 a bill offer of another branch (the company is guaranteed by the foreign key).
SELECT 'O3' AS chk, i."CompanyId", i."Id" AS "SalesInvoiceId", i."BillOfferId"
FROM "SalesInvoices" i
JOIN "Offers" o ON o."Id" = i."BillOfferId"
WHERE o."BranchId" IS NOT NULL AND o."BranchId" <> i."BranchId";

-- O4 a target or a chosen branch that belongs to another company than its offer.
SELECT 'O4' AS chk, o."CompanyId", o."Id" AS "OfferId", x."What"
FROM "Offers" o
JOIN (
    SELECT t."OfferId", 'Product' AS "What", p."CompanyId" FROM "OfferTargets" t JOIN "Products" p ON p."Id" = t."ProductId"
    UNION ALL SELECT t."OfferId", 'Category', c."CompanyId" FROM "OfferTargets" t JOIN "ProductCategories" c ON c."Id" = t."CategoryId"
    UNION ALL SELECT t."OfferId", 'Subcategory', s."CompanyId" FROM "OfferTargets" t JOIN "ProductSubcategories" s ON s."Id" = t."SubcategoryId"
    UNION ALL SELECT ob."OfferId", 'Branch', b."CompanyId" FROM "OfferBranches" ob JOIN "Branches" b ON b."Id" = ob."BranchId"
) x ON x."OfferId" = o."Id"
WHERE x."CompanyId" <> o."CompanyId";

-- O5 an offer past Draft that can never match, or whose parts do not fit its kind (rules the service owns).
SELECT 'O5' AS chk, o."CompanyId", o."Id" AS "OfferId", o."Kind", o."Status"
FROM "Offers" o
WHERE o."Status" <> 'Draft'
  AND (NOT EXISTS (SELECT 1 FROM "OfferPriceLevels" p WHERE p."OfferId" = o."Id")
    OR (o."Kind" IN ('LinePercent', 'LineAmount')) <> EXISTS (SELECT 1 FROM "OfferTargets" t WHERE t."OfferId" = o."Id")
    OR (o."Kind" = 'LineAmount' AND EXISTS (SELECT 1 FROM "OfferTargets" t WHERE t."OfferId" = o."Id" AND t."ProductUnitId" IS NULL)));

-- O6 the branch list does not fit the owner: a chosen-branches company offer without one, or a list on an all-branches or branch offer.
SELECT 'O6' AS chk, o."CompanyId", o."Id" AS "OfferId", o."AllBranches", o."BranchId"
FROM "Offers" o
WHERE o."Status" <> 'Draft'
  AND (o."BranchId" IS NULL AND NOT o."AllBranches") <> EXISTS (SELECT 1 FROM "OfferBranches" b WHERE b."OfferId" = o."Id");
