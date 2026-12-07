using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sellora.Infrastructure.Data.Migrations
{
    /// <summary>
    /// Global search GS-D16: <c>CREATE EXTENSION IF NOT EXISTS pg_trgm</c> (a no-op where ops pre-installed it; Azure needs PG_TRGM in azure.extensions).
    /// The 13 GIN trigram indexes are NOT here (GS-D18 fallback, spike S1): they are Sellora.DbMigrator scripts
    /// backend/db/scripts/2026.12.07.001..013__search-trgm-*.sql ("transaction: none", one CONCURRENTLY index each), which run after EF migrations.
    /// </summary>
    public partial class EnablePgTrgmExtension : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally a no-op: the extension is ops-owned and the DbMigrator trigram indexes (backend/db/scripts/2026.12.07.*) depend on it.
            // Rolling the indexes back is manual, see the rollback comment of each script.
        }
    }
}
