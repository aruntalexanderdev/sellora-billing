using System.Collections.Concurrent;
using System.Data.Common;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.DbMigrator;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Search;

/// <summary>A command the API sent to PostgreSQL while a search request ran (text + cloned parameters), kept to replay under EXPLAIN.</summary>
internal sealed record CapturedCommand(string Text, IReadOnlyList<NpgsqlParameter> Parameters);

/// <summary>EF interceptor that records every SQL command while <see cref="Capturing"/> is on (global search plan tests).</summary>
internal sealed class CommandCapture : DbCommandInterceptor
{
    public ConcurrentQueue<CapturedCommand> Commands { get; } = new();
    public volatile bool Capturing;

    private void Record(DbCommand command)
    {
        if (!Capturing) return;
        var parameters = command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToList();
        Commands.Enqueue(new CapturedCommand(command.CommandText, parameters));
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// The real API over a database of the caller's choosing, with global search enabled for the seeded company, the search rate limit raised (the
/// limiter is not what these tests measure) and optional SQL capture. The admin of the seeded company is logged in.
/// </summary>
internal sealed class SearchHost : IAsyncDisposable
{
    public static readonly Guid CompanyId = Sellora.Domain.Companies.DefaultTenant.CompanyId;

    private readonly SelloraApiFactory _inner;
    private readonly WebApplicationFactory<Program> _factory;

    public TestDatabase Database { get; }
    public HttpClient Client { get; }
    public CommandCapture Capture { get; }

    private SearchHost(TestDatabase database, SelloraApiFactory inner, WebApplicationFactory<Program> factory, HttpClient client, CommandCapture capture)
    {
        Capture = capture;
        Database = database;
        _inner = inner;
        _factory = factory;
        Client = client;
    }

    public static async Task<SearchHost> StartAsync(TestDatabase database, IReadOnlyDictionary<string, string>? extraSettings = null, Action<IServiceCollection>? configureServices = null)
    {
        var capture = new CommandCapture();
        var inner = new SelloraApiFactory(database.ConnectionString, new Dictionary<string, string>(
            new Dictionary<string, string> { ["Search:PermitLimit"] = "1000000", ["Search:WindowSeconds"] = "60" }.Concat(extraSettings ?? new Dictionary<string, string>())));
        var factory = inner.WithWebHostBuilder(builder =>
        {
            // Production does not log every EF command at Information (the Testing environment's console logger would, and distorts latency).
            builder.UseSetting("Logging:LogLevel:Default", "Warning");
            builder.UseSetting("Logging:LogLevel:Microsoft", "Warning");
            builder.UseSetting("Logging:LogLevel:Sellora", "Warning");
            builder.ConfigureServices(services =>
            {
                services.ConfigureDbContext<SelloraDbContext>(options => options.AddInterceptors(capture));
                configureServices?.Invoke(services);
            });
        });
        using (factory.CreateClient()) { } // builds the host: startup migration check + seed

        await Sql.ExecuteAsync(database, $"""
            INSERT INTO "CompanyFeatures" ("Id", "CompanyId", "FeatureCode", "IsEnabled", "CreatedAt", "UpdatedAt")
            VALUES (gen_random_uuid(), '{CompanyId}', 'GlobalSearch', true, now(), now())
            ON CONFLICT DO NOTHING
            """);

        using var login = factory.CreateClient();
        var response = await login.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(ApiHost.AdminEmail, ApiHost.AdminPassword), ApiHost.Json);
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<AuthResponse>(ApiHost.Json))!.AccessToken;
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return new SearchHost(database, inner, factory, client, capture);
    }

    public static string Url(string q, string? types = null, bool company = false) =>
        $"/api/v1/search?q={Uri.EscapeDataString(q)}{(types is null ? "" : "&types=" + types)}{(company ? "&scope=company" : "")}";

    /// <summary>One search call; returns the parsed body plus the wall time.</summary>
    public async Task<(JsonElement Body, TimeSpan Elapsed, int Status)> SearchAsync(string q, string? types = null, bool company = false)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var response = await Client.GetAsync(Url(q, types, company));
        var raw = await response.Content.ReadAsStringAsync();
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        var body = raw.Length > 0 && raw[0] is '{' ? JsonSerializer.Deserialize<JsonElement>(raw) : default;
        return (body, elapsed, (int)response.StatusCode);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();
        await _inner.DisposeAsync();
    }
}

internal static class Sql
{
    public static async Task ExecuteAsync(TestDatabase database, string sql, int timeoutSeconds = 1800)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public static async Task<List<T>> QueryAsync<T>(TestDatabase database, string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) rows.Add(map(reader));
        return rows;
    }

    public static string RepoDbRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "db");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("backend/db not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Runs the real DbMigrator over backend/db (the 13 trigram index scripts are "transaction: none" scripts that EF-only databases lack).</summary>
    public static async Task ApplyReleaseScriptsAsync(TestDatabase database)
    {
        var options = new MigratorOptions(database.ConnectionString, RepoDbRoot(),
            new RunInfo("test", null, null, "Deploy", "integration-test", null, null),
            ViolationMode.Block, TimeSpan.FromSeconds(30), EfBundlePath: null, PlanOnly: false);
        var runner = new MigrationRunner(options, new StringWriter());
        var exit = await runner.RunAsync(CancellationToken.None);
        Assert.Equal(ExitCode.Succeeded, exit);
        Assert.Equal(13, runner.Outcomes.Count(o => o.Name.Contains("__search-trgm-") && o.Status == "Succeeded"));
    }
}

/// <summary>EXPLAIN (ANALYZE, FORMAT JSON) of a captured command, walked into the facts the plan assertions need.</summary>
internal sealed record PlanFacts(string Relation, double ExecutionMs, List<string> Nodes, List<string> Indexes, List<string> SeqScans, string Sql);

internal static class Plans
{
    public static async Task<PlanFacts> ExplainAsync(TestDatabase database, CapturedCommand captured, bool seqScanOff = false)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        if (seqScanOff)
        {
            await using var off = new NpgsqlCommand("SET enable_seqscan = off", connection);
            await off.ExecuteNonQueryAsync();
        }
        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, FORMAT JSON) " + captured.Text, connection) { CommandTimeout = 600 };
        foreach (var p in captured.Parameters) command.Parameters.Add(p.Clone());
        var json = (string)(await command.ExecuteScalarAsync())!;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement[0];
        var nodes = new List<string>();
        var indexes = new List<string>();
        var seqScans = new List<string>();
        Walk(root.GetProperty("Plan"), nodes, indexes, seqScans);
        var relation = Regex.Match(captured.Text, "FROM \"(\\w+)\"").Groups[1].Value;
        return new PlanFacts(relation, root.GetProperty("Execution Time").GetDouble(), nodes, indexes, seqScans, captured.Text);
    }

    private static void Walk(JsonElement node, List<string> nodes, List<string> indexes, List<string> seqScans)
    {
        var type = node.GetProperty("Node Type").GetString()!;
        nodes.Add(type);
        if (node.TryGetProperty("Index Name", out var index)) indexes.Add(index.GetString()!);
        if (type == "Seq Scan" && node.TryGetProperty("Relation Name", out var relation)) seqScans.Add(relation.GetString()!);
        if (node.TryGetProperty("Plans", out var children))
            foreach (var child in children.EnumerateArray()) Walk(child, nodes, indexes, seqScans);
    }

    /// <summary>The captured statements that are search matches (ILIKE), i.e. the tiered provider queries; helper queries (labels, barcode, permissions) are not search plans.</summary>
    public static List<CapturedCommand> SearchStatements(CommandCapture capture) =>
        capture.Commands.Where(c => c.Text.Contains("ILIKE", StringComparison.Ordinal)).ToList();
}

/// <summary>
/// Generic bulk row generator for the search tests: inserts <c>count</c> rows into <c>table</c> with <c>generate_series</c>. Every NOT NULL column without a
/// default that the caller does not override gets a type-appropriate dummy; NOT NULL foreign keys point at the first row of the referenced table (of the same
/// company when that table has a CompanyId); text columns with a CHECK "IN (...)" take the first listed literal. Overrides are SQL expressions that may use the
/// series column <c>g</c> (1..count) or, with a custom <c>source</c>, its columns.
/// </summary>
internal static class BulkSeed
{
    public static async Task<long> InsertAsync(TestDatabase database, string table, long count, Guid company, IDictionary<string, string> overrides, string? source = null)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        var columns = new List<(string Name, string Type, bool NotNull, bool HasDefault, bool Generated)>();
        await using (var cmd = new NpgsqlCommand($"""
            SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, a.atthasdef, (a.attidentity <> '' OR a.attgenerated <> '')
            FROM pg_attribute a WHERE a.attrelid = '"{table}"'::regclass AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attnum
            """, connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4)));

        var foreignKeys = new Dictionary<string, (string Table, string Column, bool Scoped)>();
        await using (var cmd = new NpgsqlCommand($"""
            SELECT a.attname, rt.relname, ra.attname,
                   EXISTS (SELECT 1 FROM pg_attribute c WHERE c.attrelid = rt.oid AND c.attname = 'CompanyId' AND NOT c.attisdropped)
            FROM pg_constraint k
            CROSS JOIN LATERAL unnest(k.conkey, k.confkey) AS u(ck, rk)
            JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = u.ck
            JOIN pg_class rt ON rt.oid = k.confrelid
            JOIN pg_attribute ra ON ra.attrelid = k.confrelid AND ra.attnum = u.rk
            WHERE k.contype = 'f' AND k.conrelid = '"{table}"'::regclass AND a.attname <> 'CompanyId'
            """, connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) foreignKeys[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2), reader.GetBoolean(3));

        var checks = new List<string>();
        await using (var cmd = new NpgsqlCommand($"""SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'c' AND conrelid = '"{table}"'::regclass""", connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) checks.Add(reader.GetString(0));

        var names = new List<string>();
        var values = new List<string>();
        foreach (var (name, type, notNull, hasDefault, generated) in columns)
        {
            if (generated) continue;
            string? expression = null;
            if (overrides.TryGetValue(name, out var over)) expression = over;
            else if (name == "CompanyId") expression = $"'{company}'::uuid";
            else if (notNull && !hasDefault)
            {
                if (foreignKeys.TryGetValue(name, out var fk))
                    expression = $"(SELECT \"{fk.Column}\" FROM \"{fk.Table}\"{(fk.Scoped ? $" WHERE \"CompanyId\" = '{company}'" : "")} ORDER BY 1 LIMIT 1)";
                else expression = DefaultFor(name, type, checks);
            }
            if (expression is null) continue;
            names.Add($"\"{name}\"");
            values.Add(expression);
        }

        var from = source ?? $"generate_series(1, {count}) AS g";
        var sql = $"INSERT INTO \"{table}\" ({string.Join(", ", names)}) SELECT {string.Join(", ", values)} FROM {from}";
        await using var insert = new NpgsqlCommand(sql, connection) { CommandTimeout = 3600 };
        try { return await insert.ExecuteNonQueryAsync(); }
        catch (PostgresException ex) { throw new InvalidOperationException($"seeding {table}: {ex.MessageText} ({ex.ConstraintName}) :: {ex.Detail}", ex); }
    }

    private static string DefaultFor(string name, string type, List<string> checks)
    {
        if (type == "uuid") return "gen_random_uuid()";
        if (type.StartsWith("text") || type.StartsWith("character"))
        {
            var rx = new Regex("\"?" + Regex.Escape(name) + "\"?\\)?(::text)? = ANY \\(\\(?ARRAY\\[\\(?'([^']*)'");
            foreach (var check in checks)
            {
                var m = rx.Match(check);
                if (m.Success) return $"'{m.Groups[2].Value}'";
                var inList = Regex.Match(check, "\"?" + Regex.Escape(name) + "\"? IN \\('([^']*)'");
                if (inList.Success) return $"'{inList.Groups[1].Value}'";
            }
            return "'x'";
        }
        if (type is "integer" or "bigint" or "smallint" || type.StartsWith("numeric")) return "0";
        if (type == "boolean") return name == "IsActive" ? "true" : "false";
        if (type.StartsWith("timestamp")) return "now()";
        if (type == "date") return "current_date";
        if (type is "jsonb" or "json") return "'{}'";
        if (type == "bytea") return "'\\x'::bytea";
        throw new InvalidOperationException($"no dummy for {name} ({type})");
    }
}
