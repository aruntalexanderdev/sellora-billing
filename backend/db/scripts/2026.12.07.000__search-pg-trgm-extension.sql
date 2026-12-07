-- sellora:description Global search (GS-D16): make sure pg_trgm exists before the trigram index scripts 2026.12.07.001..013 run.
-- The EF migration EnablePgTrgmExtension normally created it already; IF NOT EXISTS makes this a no-op then (and where ops pre-installed it).
-- Kept as its own script so the index scripts never depend on the EF migration order. Safe to re-run.
CREATE EXTENSION IF NOT EXISTS pg_trgm;
