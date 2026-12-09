using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;

namespace Sellora.Infrastructure.Ai;

/// <summary>
/// Monthly (UTC) AI usage per company. <see cref="TryReserveAsync"/> is the atomic cap check (INSERT ... ON CONFLICT DO UPDATE ... WHERE ... RETURNING)
/// executed before the provider call: no row returned means a cap is reached. Tokens and failures are added afterwards. Raw SQL carries the CompanyId
/// explicitly (the query filter does not apply). Non-relational providers (unit tests) fall back to a plain, non-atomic EF path.
/// </summary>
public sealed class AiUsageMeter(SelloraDbContext db, TimeProvider clock)
{
    public DateOnly CurrentMonth() => FirstOfMonth(clock.GetUtcNow());

    public static DateOnly FirstOfMonth(DateTimeOffset utc) => new(utc.UtcDateTime.Year, utc.UtcDateTime.Month, 1);

    public async Task<bool> TryReserveAsync(Guid companyId, int? requestCap, long? tokenCap, CancellationToken ct, DateOnly? periodMonth = null)
    {
        var month = periodMonth ?? CurrentMonth();
        if (!db.Database.IsRelational()) return await TryReserveFallbackAsync(companyId, month, requestCap, tokenCap, ct);

        const string sql = """
            INSERT INTO "AiUsageCounters" ("CompanyId","PeriodMonth","Requests","FailedRequests","InputTokens","OutputTokens","UpdatedAt")
            VALUES (@c, @m, 1, 0, 0, 0, now())
            ON CONFLICT ("CompanyId","PeriodMonth") DO UPDATE
               SET "Requests" = "AiUsageCounters"."Requests" + 1, "UpdatedAt" = now()
             WHERE (@reqCap IS NULL OR "AiUsageCounters"."Requests" < @reqCap)
               AND (@tokCap IS NULL OR "AiUsageCounters"."InputTokens" + "AiUsageCounters"."OutputTokens" < @tokCap)
            RETURNING "Requests";
            """;
        var result = await ExecuteScalarAsync(sql, companyId, month, requestCap, tokenCap, ct);
        return result is not null and not DBNull;
    }

    /// <summary>Adds the tokens (and one failure) after the call. A reservation that never reached the provider is given back with <see cref="ReleaseAsync"/>.</summary>
    public async Task AddResultAsync(Guid companyId, long inputTokens, long outputTokens, bool failed, CancellationToken ct, DateOnly? periodMonth = null)
    {
        var month = periodMonth ?? CurrentMonth();
        if (!db.Database.IsRelational())
        {
            var row = await db.AiUsageCounters.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.PeriodMonth == month, ct);
            if (row is null) return;
            row.InputTokens += inputTokens; row.OutputTokens += outputTokens; if (failed) row.FailedRequests++;
            await db.SaveChangesAsync(ct);
            return;
        }
        const string sql = """
            UPDATE "AiUsageCounters"
               SET "InputTokens" = "InputTokens" + @inT, "OutputTokens" = "OutputTokens" + @outT,
                   "FailedRequests" = LEAST("FailedRequests" + @failed, "Requests"), "UpdatedAt" = now()
             WHERE "CompanyId" = @c AND "PeriodMonth" = @m;
            """;
        await ExecuteNonQueryAsync(sql, companyId, month, ct, ("inT", inputTokens), ("outT", outputTokens), ("failed", failed ? 1 : 0));
    }

    public async Task ReleaseAsync(Guid companyId, CancellationToken ct, DateOnly? periodMonth = null)
    {
        var month = periodMonth ?? CurrentMonth();
        if (!db.Database.IsRelational())
        {
            var row = await db.AiUsageCounters.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.PeriodMonth == month, ct);
            if (row is null) return;
            row.Requests = Math.Max(0, row.Requests - 1);
            row.FailedRequests = Math.Min(row.FailedRequests, row.Requests);
            await db.SaveChangesAsync(ct);
            return;
        }
        const string sql = """
            UPDATE "AiUsageCounters"
               SET "Requests" = GREATEST("Requests" - 1, 0), "FailedRequests" = LEAST("FailedRequests", GREATEST("Requests" - 1, 0)), "UpdatedAt" = now()
             WHERE "CompanyId" = @c AND "PeriodMonth" = @m;
            """;
        await ExecuteNonQueryAsync(sql, companyId, month, ct);
    }

    public async Task<(int Requests, long Tokens)> GetMonthAsync(Guid companyId, CancellationToken ct)
    {
        var month = CurrentMonth();
        var row = await db.AiUsageCounters.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.PeriodMonth == month)
            .Select(x => new { x.Requests, Tokens = x.InputTokens + x.OutputTokens }).SingleOrDefaultAsync(ct);
        return row is null ? (0, 0) : (row.Requests, row.Tokens);
    }

    private async Task<bool> TryReserveFallbackAsync(Guid companyId, DateOnly month, int? requestCap, long? tokenCap, CancellationToken ct)
    {
        var row = await db.AiUsageCounters.SingleOrDefaultAsync(x => x.CompanyId == companyId && x.PeriodMonth == month, ct);
        if (row is null)
        {
            db.AiUsageCounters.Add(new AiUsageCounter { CompanyId = companyId, PeriodMonth = month, Requests = 1, UpdatedAt = clock.GetUtcNow() });
        }
        else
        {
            if (requestCap is { } rc && row.Requests >= rc) return false;
            if (tokenCap is { } tc && row.InputTokens + row.OutputTokens >= tc) return false;
            row.Requests++; row.UpdatedAt = clock.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<object?> ExecuteScalarAsync(string sql, Guid companyId, DateOnly month, int? requestCap, long? tokenCap, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = CreateCommand(sql, companyId, month);
            cmd.Parameters.Add(new NpgsqlParameter("reqCap", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)requestCap ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("tokCap", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)tokenCap ?? DBNull.Value });
            return await cmd.ExecuteScalarAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task ExecuteNonQueryAsync(string sql, Guid companyId, DateOnly month, CancellationToken ct, params (string Name, object Value)[] extra)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = CreateCommand(sql, companyId, month);
            foreach (var (name, value) in extra) cmd.Parameters.Add(new NpgsqlParameter(name, value));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private DbCommand CreateCommand(string sql, Guid companyId, DateOnly month)
    {
        var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        cmd.Parameters.Add(new NpgsqlParameter("c", companyId));
        cmd.Parameters.Add(new NpgsqlParameter("m", NpgsqlTypes.NpgsqlDbType.Date) { Value = month });
        return cmd;
    }
}
