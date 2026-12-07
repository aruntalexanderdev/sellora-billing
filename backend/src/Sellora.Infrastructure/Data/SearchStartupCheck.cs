using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Sellora.Infrastructure.Data;

/// <summary>
/// Global search (GS-D16): the trigram indexes need the pg_trgm extension. Read-only (reads pg_extension), independent of
/// Database:ApplyMigrationsOnStartup, and never throws: a missing extension is logged as an error, the API keeps starting.
/// </summary>
public static class SearchStartupCheck
{
    public static async Task<bool> VerifyPgTrgmAsync(SelloraDbContext db, ILogger logger, CancellationToken ct = default)
    {
        try
        {
            var present = (await db.Database
                .SqlQueryRaw<bool>("SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_trgm') AS \"Value\"")
                .ToListAsync(ct)).Single();
            if (!present)
            {
                logger.LogError(
                    "PostgreSQL extension pg_trgm is not installed. Global search needs it (CREATE EXTENSION pg_trgm; on Azure also allow PG_TRGM in azure.extensions); " +
                    "until then search queries will be slow or fail.");
            }
            return present;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check the database for the pg_trgm extension at startup.");
            return false;
        }
    }
}
