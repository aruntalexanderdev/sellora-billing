-- Issue #80 Option B validation (run by the release engineer after applying AddBusinessTimeZone). NOT executed by the migration. Every query must return 0 rows.
-- The migration is additive only: two nullable columns, no backfill (NULL = automatic from the country, the Option A behaviour).
SELECT 'missing-or-not-nullable' AS chk, x.t, x.c FROM (VALUES ('BusinessSettings','TimeZoneId'),('Branches','TimeZoneId')) AS x(t, c) WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns k WHERE k.table_schema = current_schema() AND k.table_name = x.t AND k.column_name = x.c AND k.is_nullable = 'YES' AND k.character_maximum_length = 64);
-- Right after the release nothing is set yet (only the API writes it, after validating the IANA id).
SELECT "Id" FROM "BusinessSettings" WHERE "TimeZoneId" IS NOT NULL AND btrim("TimeZoneId") = '';
SELECT "Id" FROM "Branches" WHERE "TimeZoneId" IS NOT NULL AND btrim("TimeZoneId") = '';
-- Also compare before/after: SELECT count(*) FROM "BusinessSettings", "Branches" (unchanged by this migration).
