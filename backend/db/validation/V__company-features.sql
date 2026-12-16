-- sellora:description CompanyFeatures only holds feature codes from CompanyFeatureCatalog
-- sellora:on-violation block
-- Any returned row is a violation. Keep the list in step with Sellora.Domain/Features/CompanyFeatureCatalog.cs when a feature is added
-- (CompanyFeatureValidationScriptTests fails the build when a catalog code is missing here).
SELECT "CompanyId", "FeatureCode" FROM "CompanyFeatures" WHERE "FeatureCode" NOT IN ('GlobalSearch', 'PaymentGateway');
