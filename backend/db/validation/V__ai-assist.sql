-- sellora:description AI assist (migration AddAiAssist): tables, indexes and the Ai.Assist permission row exist; xmin is not a physical column
-- sellora:on-violation block
-- Any returned row is a violation. Safe to re-run at any time (no check depends on data an admin may later create).
-- Not checked here (informational, after first use): SELECT count(*) FROM "DataProtectionKeys" -- expect >= 1.
-- Manual smoke test of the partial unique index (run in BEGIN ... ROLLBACK, second insert must fail with 23505):
--   INSERT two enabled defaults with the same Capability into "AiProviderConnections".

SELECT 'missing table ' || t AS violation
FROM unnest(ARRAY['AiProviderConnections','CompanyAiSettings','AiUsageCounters','DataProtectionKeys']) AS t
WHERE to_regclass(format('public.%I', t)) IS NULL
UNION ALL
SELECT 'missing index ' || i
FROM unnest(ARRAY['IX_AiProviderConnections_Default_Capability','IX_AiProviderConnections_Capability_IsEnabled','IX_AiProviderConnections_Name',
                  'IX_CompanyAiSettings_CompanyId','IX_AuditEvents_Company_Action_OccurredAt']) AS i
WHERE NOT EXISTS (SELECT 1 FROM pg_indexes WHERE schemaname = 'public' AND indexname = i)
UNION ALL
SELECT 'Ai.Assist permission rows: ' || count(*) FROM "Permissions" WHERE "Code" = 'Ai.Assist' HAVING count(*) <> 1
UNION ALL
SELECT 'xmin materialised as a column on ' || table_name FROM information_schema.columns
WHERE table_schema = 'public' AND table_name IN ('AiProviderConnections','CompanyAiSettings') AND column_name = 'Version';
