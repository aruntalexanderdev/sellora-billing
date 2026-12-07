using System.Globalization;
using System.Net.Http.Json;
using Sellora.Api.Contracts;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using Xunit.Abstractions;

namespace Sellora.IntegrationTests.Search;

/// <summary>
/// Opt-in: the repository has no mechanism that excludes a trait from the default run (<c>scripts/verify.sh</c> runs every integration test), so these facts are skipped
/// unless <c>SELLORA_PERF=1</c> (seeds about a million rows and takes minutes). They also carry <c>[Trait("Category", "Performance")]</c>.
/// </summary>
public sealed class PerfFactAttribute : FactAttribute
{
    public PerfFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SELLORA_PERF") != "1")
            Skip = "Opt-in performance test (AC21, OQ9): set SELLORA_PERF=1. Seeds ~1M rows; takes minutes.";
    }
}

/// <summary>
/// Global search performance (AC21, OQ9, spec "Risks &amp; spikes" - Performance). Seeds one company at the OQ9 volumes (500k invoices, 100k customers, 50k products,
/// 20k suppliers; the other document types at plausible sizes) plus a noise company with its own data, applies the DbMigrator trigram-index scripts, runs ANALYZE, then
/// (1) replays the SQL every provider really sends (captured from the real endpoint) under <c>EXPLAIN (ANALYZE, FORMAT JSON)</c> for a rare term, common terms and
/// 2-character prefixes and asserts no sequential scan on a searched table, and (2) makes 200 endpoint calls at concurrency 10 and asserts p95 &lt; 300 ms.
/// <c>SELLORA_PERF_SCALE</c> (default 1) shrinks every volume for a quick dry run; the assertions only mean something at 1.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Performance")]
public class SearchPerformanceTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PerfWorld? _world;

    private sealed record PerfWorld(SearchHost Host, Guid Company, Guid Noise, string Volumes);

    private static readonly string[] SearchedTables =
        ["Customers", "Suppliers", "Products", "SalesInvoices", "SalesReturns", "PurchaseOrders", "PurchaseReturns", "StockTransfers", "Shipments", "Consignments", "Expenses"];

    // rare term (names), rare number fragment, common terms (one per document prefix: "INV" is the OQ9 common term), a common name, 2-character prefixes
    private static readonly string[] Terms = ["Zxqvortek", "0000123", "INV", "SRN", "PUR", "PRN", "TRF", "SHP", "CON", "EXP", "Nair", "IN", "Ar", "Su", "PU"];

    private async Task<PerfWorld> WorldAsync()
    {
        await Gate.WaitAsync();
        try { return _world ??= await BuildAsync(); }
        finally { Gate.Release(); }
    }

    private static double Scale => double.Parse(Environment.GetEnvironmentVariable("SELLORA_PERF_SCALE") ?? "1", CultureInfo.InvariantCulture);

    private static long N(double volume, double factor) => Math.Max(60, (long)(volume * factor * Scale));

    private async Task<PerfWorld> BuildAsync()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var database = await postgres.CreateDatabaseAsync();
        await Sql.ApplyReleaseScriptsAsync(database); // the 13 GIN trigram indexes exist before the data arrives; VACUUM ANALYZE below flushes their pending lists
        var host = await SearchHost.StartAsync(database);
        var company = SearchHost.CompanyId;

        // Branches: the seeded Main plus four more through the API, so documents spread over five branches like a small chain.
        for (var i = 0; i < 4; i++)
        {
            var code = "P" + (100 + i);
            var response = await host.Client.PostAsJsonAsync("/api/v1/branches", new CreateBranchRequest(code, "Perf " + code, null, null, null, null, null, null, null), ApiHost.Json);
            response.EnsureSuccessStatusCode();
        }
        var pairs = await BranchStoresAsync(database, company);

        // The noise company: its own branch + store (+ master data below) so every query filter has to discard foreign rows.
        var noise = Guid.Parse("0c0a1f00-0000-4000-8000-0000000000e1");
        await BulkSeed.InsertAsync(database, "Companies", 1, noise, new Dictionary<string, string> { ["Id"] = $"'{noise}'", ["Code"] = "'NOISE'", ["Name"] = "'Noise company'" });
        var noisePairs = new List<(Guid Branch, Guid Store)>();
        for (var i = 1; i <= 2; i++)
        {
            var noiseBranch = Guid.NewGuid();
            await BulkSeed.InsertAsync(database, "Branches", 1, noise, new Dictionary<string, string> { ["Id"] = $"'{noiseBranch}'", ["Code"] = $"'NB{i}'", ["Name"] = $"'Noise branch {i}'", ["IsDefault"] = i == 1 ? "true" : "false" });
            var noiseStore = Guid.NewGuid();
            await BulkSeed.InsertAsync(database, "StockLocations", 1, noise, new Dictionary<string, string>
                { ["Id"] = $"'{noiseStore}'", ["BranchId"] = $"'{noiseBranch}'", ["LocationType"] = "'BranchStore'", ["Code"] = $"'NS{i}'", ["Name"] = $"'Noise store {i}'" });
            noisePairs.Add((noiseBranch, noiseStore));
        }
        await BulkSeed.InsertAsync(database, "StockLocations", 1, noise, new Dictionary<string, string>
            { ["BranchId"] = "NULL", ["LocationType"] = "'Transit'", ["Code"] = "'NT1'", ["Name"] = "'Noise transit'" });

        await BulkSeed.InsertAsync(database, "Taxes", 1, noise, new Dictionary<string, string> { ["Name"] = "'Noise tax'" });
        await BulkSeed.InsertAsync(database, "ExpenseCategories", 1, noise, new Dictionary<string, string> { ["Name"] = "'Noise category'" });

        var volumes = new List<string>();
        await SeedCompanyAsync(database, company, 1.0, pairs, volumes);
        await SeedCompanyAsync(database, noise, 0.25, noisePairs.ToArray(), volumes);

        await Sql.ExecuteAsync(database, "VACUUM (ANALYZE)");
        var summary = string.Join(", ", volumes);
        output.WriteLine($"seeded in {started.Elapsed.TotalSeconds:F0}s (scale {Scale}): {summary}");
        return new PerfWorld(host, company, noise, summary);
    }

    private static async Task<(Guid Branch, Guid Store)[]> BranchStoresAsync(TestDatabase database, Guid company) =>
        (await Sql.QueryAsync(database, $"""
            SELECT b."Id", l."Id" FROM "Branches" b JOIN "StockLocations" l ON l."BranchId" = b."Id" AND l."LocationType" = 'BranchStore'
            WHERE b."CompanyId" = '{company}' ORDER BY b."Id"
            """, r => (r.GetGuid(0), r.GetGuid(1)))).ToArray();

    private static string Pick(string[] values, string index) =>
        $"(ARRAY[{string.Join(",", values.Select(v => "'" + v + "'"))}])[1 + (({index}) % {values.Length})]";

    private static async Task SeedCompanyAsync(TestDatabase db, Guid company, double factor, (Guid Branch, Guid Store)[] pairs, List<string> volumes)
    {
        string[] first = ["Arun", "Anil", "Biju", "Deepa", "Dinesh", "Fathima", "Gopal", "Hari", "Jose", "Kavya", "Latha", "Manoj", "Nisha", "Omar", "Priya", "Rahul", "Sajan", "Thomas", "Uma", "Vijay"];
        string[] last = ["Nair", "Menon", "Pillai", "Kurian", "Thomas", "Joseph", "Mathew", "Varghese", "Iyer", "Namboothiri", "Sharma", "Khan", "Das", "Rao", "Kumar", "Singh", "Shah", "Patel", "George", "Abraham", "Panicker", "Warrier", "Kaimal", "Pai", "Shenoy", "Nambiar", "Chacko", "Sebastian", "Ali", "Hassan"];
        string[] firms = ["Sunrise", "Alpha", "Metro", "Green Valley", "Southern", "Prime", "Royal", "Star", "Ocean", "Aroma", "Urban", "Supreme", "Pioneer", "Classic", "Fresh"];
        string[] kinds = ["Traders", "Wholesale", "Distributors", "Enterprises", "Agencies", "Foods", "Suppliers", "Stores"];
        string[] adjectives = ["Premium", "Organic", "Classic", "Fresh", "Special", "Value", "Super", "Natural", "Royal", "Everyday"];
        string[] items = ["Basmati Rice", "Sunflower Oil", "Coconut Oil", "Tea Powder", "Chilli Powder", "Turmeric Powder", "Sugar", "Salt", "Wheat Flour", "Toor Dal", "Biscuits", "Soap Bar", "Shampoo", "Toothpaste", "Detergent"];
        string[] sizes = ["100 g", "250 g", "500 g", "1 kg", "2 kg", "5 kg", "1 L", "500 ml"];
        var q = "'" + company + "'";

        string BranchOf(string i) => $"(ARRAY[{string.Join(",", pairs.Select(p => $"'{p.Branch}'"))}]::uuid[])[1 + (({i}) % {pairs.Length})]";
        string StoreOf(string i) => $"(ARRAY[{string.Join(",", pairs.Select(p => $"'{p.Store}'"))}]::uuid[])[1 + (({i}) % {pairs.Length})]";
        string Number(string prefix) => $"'{prefix}-' || lpad(g::text, 7, '0')";
        string Date(string i) => $"current_date - ((({i}) % 900)::int)";

        async Task Add(string table, long count, Dictionary<string, string> over, string? source = null)
        {
            var rows = await BulkSeed.InsertAsync(db, table, count, company, over, source);
            volumes.Add($"{(company == SearchHost.CompanyId ? "" : "noise ")}{table}={rows}");
        }

        await Add("Customers", N(100_000, factor), new() { ["Name"] = $"{Pick(first, "g")} || ' ' || {Pick(last, "g / 20")} || ' ' || g" });
        await Add("Customers", 1, new() { ["Name"] = "'Zxqvortek Rarename'" });
        await Add("Suppliers", N(20_000, factor), new() { ["Name"] = $"{Pick(firms, "g")} || ' ' || {Pick(kinds, "g / 15")} || ' ' || g" });
        await Add("Suppliers", 1, new() { ["Name"] = "'Zxqvortek Supplies'" });
        await Add("Products", N(50_000, factor), new() { ["Name"] = $"{Pick(adjectives, "g")} || ' ' || {Pick(items, "g / 10")} || ' ' || {Pick(sizes, "g / 150")}", ["Sku"] = "'SKU-' || lpad(g::text, 6, '0')" });
        await Add("Products", 1, new() { ["Name"] = "'Zxqvortek Product'", ["Sku"] = "'SKU-RARE1'" });

        await Add("SalesInvoices", N(500_000, factor), new()
            { ["InvoiceNo"] = Number("INV"), ["Status"] = "'Completed'", ["InvoiceDate"] = Date("g"), ["BranchId"] = BranchOf("g"), ["StockLocationId"] = StoreOf("g") });
        await Add("PurchaseOrders", N(150_000, factor), new()
            { ["PurchaseNo"] = Number("PUR"), ["Status"] = "'Completed'", ["SupplierInvoiceNumber"] = "CASE WHEN g % 2 = 0 THEN 'SB-' || lpad(g::text, 6, '0') END", ["PurchaseDate"] = Date("g"), ["BranchId"] = BranchOf("g"), ["StockLocationId"] = StoreOf("g") });
        await Add("Expenses", N(100_000, factor), new() { ["ExpenseNo"] = Number("EXP"), ["Status"] = "'Active'", ["ExpenseDate"] = Date("g"), ["Amount"] = "10", ["BranchId"] = BranchOf("g") });

        // Returns reference real documents (so the sales-return search can also match the original invoice number).
        await Add("SalesReturns", N(50_000, factor), new()
            { ["ReturnNo"] = Number("SRN"), ["ReturnDate"] = Date("g"), ["SalesInvoiceId"] = "inv", ["BranchId"] = "br", ["StockLocationId"] = "st" },
            $"(SELECT row_number() OVER (ORDER BY \"Id\") AS g, \"Id\" AS inv, \"BranchId\" AS br, \"StockLocationId\" AS st FROM \"SalesInvoices\" WHERE \"CompanyId\" = {q} LIMIT {N(50_000, factor)}) AS src");
        await Add("PurchaseReturns", N(30_000, factor), new()
            { ["ReturnNo"] = Number("PRN"), ["ReturnDate"] = Date("g"), ["PurchaseOrderId"] = "po", ["BranchId"] = "br", ["StockLocationId"] = "st" },
            $"(SELECT row_number() OVER (ORDER BY \"Id\") AS g, \"Id\" AS po, \"BranchId\" AS br, \"StockLocationId\" AS st FROM \"PurchaseOrders\" WHERE \"CompanyId\" = {q} LIMIT {N(30_000, factor)}) AS src");

        await Add("StockTransfers", N(50_000, factor), new()
            { ["TransferNo"] = Number("TRF"), ["Status"] = "'Draft'", ["TransitLocationId"] = $"(SELECT \"Id\" FROM \"StockLocations\" WHERE \"CompanyId\" = {q} AND \"LocationType\" = 'Transit' LIMIT 1)", ["BranchId"] = BranchOf("g"), ["SourceLocationId"] = StoreOf("g"), ["DestinationLocationId"] = StoreOf("g + 1"), ["SourceBranchId"] = BranchOf("g"), ["DestinationBranchId"] = BranchOf("g + 1") });
        await Add("Shipments", N(30_000, factor), new() { ["ShipmentNo"] = Number("SHP"), ["Status"] = "'Draft'", ["BranchId"] = BranchOf("g"), ["SourceLocationId"] = StoreOf("g") });
        await Add("Consignments", N(60_000, factor), new()
            { ["ConsignmentNo"] = Number("CON"), ["Status"] = "'Planned'", ["ShipmentId"] = "sid", ["DestinationLocationId"] = StoreOf("g + 1") },
            $"(SELECT row_number() OVER (ORDER BY \"Id\", k) AS g, \"Id\" AS sid FROM \"Shipments\" CROSS JOIN generate_series(1, 2) AS k WHERE \"CompanyId\" = {q}) AS src");
    }

    // ---- 1. plans ---------------------------------------------------------------------------------------------------------------

    [PerfFact]
    public async Task Plans_AtOq9Volumes_EveryProviderQueryAvoidsSeqScanOnTheSearchedTable_ForRareCommonAndTwoCharacterTerms()
    {
        var world = await WorldAsync();
        var host = world.Host;
        host.Capture.Capturing = true;
        var offenders = new List<string>();
        var checkedQueries = 0;
        var perRelation = new SortedDictionary<string, (int Queries, double MaxMs, HashSet<string> Indexes)>();
        try
        {
            foreach (var company in new[] { false, true })
            {
                foreach (var term in Terms)
                {
                    host.Capture.Commands.Clear();
                    var (body, elapsed, status) = await host.SearchAsync(term, company: company);
                    Assert.Equal(200, status);
                    var statements = Plans.SearchStatements(host.Capture);
                    Assert.NotEmpty(statements);
                    foreach (var statement in statements)
                    {
                        var plan = await Plans.ExplainAsync(host.Database, statement);
                        checkedQueries++;
                        var entry = perRelation.TryGetValue(plan.Relation, out var e) ? e : (0, 0, new HashSet<string>());
                        entry.Item3.UnionWith(plan.Indexes);
                        perRelation[plan.Relation] = (entry.Item1 + 1, Math.Max(entry.Item2, plan.ExecutionMs), entry.Item3);
                        var seq = plan.SeqScans.Where(s => SearchedTables.Contains(s)).Distinct().ToList();
                        output.WriteLine($"{term,-10} {(company ? "company" : "branch ")} {plan.Relation,-15} {plan.ExecutionMs,8:F1} ms  {string.Join(">", plan.Nodes.Distinct())}  idx=[{string.Join(",", plan.Indexes.Distinct())}]{(seq.Count > 0 ? "  SEQ SCAN " + string.Join(",", seq) : "")}");
                        if (seq.Count > 0) offenders.Add($"{term}/{(company ? "company" : "branch")}/{plan.Relation}: Seq Scan on {string.Join(",", seq)} ({plan.ExecutionMs:F0} ms)");
                    }
                    output.WriteLine($"  -> endpoint {elapsed.TotalMilliseconds:F0} ms for '{term}' ({(company ? "company" : "branch")} scope), partial={body.GetProperty("partial").GetBoolean()}");
                }
            }
        }
        finally { host.Capture.Capturing = false; }

        foreach (var (relation, (queries, maxMs, indexes)) in perRelation)
            output.WriteLine($"SUMMARY {relation,-15} queries={queries,3} max={maxMs,7:F1} ms indexes=[{string.Join(",", indexes.Order())}]");
        output.WriteLine($"explained {checkedQueries} statements; seq-scan offenders: {offenders.Distinct().Count()}; volumes: {world.Volumes}");

        Assert.True(offenders.Count == 0, "Seq Scan on a searched table:\n" + string.Join("\n", offenders.Distinct()));
    }

    // ---- 2. latency ---------------------------------------------------------------------------------------------------------------

    [PerfFact]
    public async Task Latency_200CallsAtConcurrency10_ServerSideP95Under300Ms_NoProviderTimesOut()
    {
        var world = await WorldAsync();
        var host = world.Host;

        for (var i = 0; i < 20; i++) await host.SearchAsync(Terms[i % Terms.Length], company: i % 3 == 0); // warm-up (JIT, pools, plan caches): not measured

        // Diagnostics (not asserted): the same mix one call at a time shows how much of the latency is query cost and how much is contention, and which type is slowest for the common term.
        var sequential = new List<double>();
        for (var i = 0; i < 45; i++) sequential.Add((await host.SearchAsync(Terms[i % Terms.Length], company: i % 3 == 0)).Elapsed.TotalMilliseconds);
        sequential.Sort();
        output.WriteLine($"SEQUENTIAL (concurrency 1) calls={sequential.Count} p50={sequential[sequential.Count / 2]:F1} ms p95={sequential[(int)Math.Ceiling(0.95 * sequential.Count) - 1]:F1} ms max={sequential[^1]:F1} ms");
        foreach (var type in Sellora.Api.Search.SearchTypes.All)
        {
            var own = new List<double>();
            for (var i = 0; i < 5; i++) own.Add((await host.SearchAsync("INV", type, company: true)).Elapsed.TotalMilliseconds);
            own.Sort();
            output.WriteLine($"  type {type,-16} term INV, company scope, one type only: median {own[2]:F1} ms");
        }

        const int calls = 200;
        var timings = new double[calls];
        var partial = 0;
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        var wall = System.Diagnostics.Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, calls), new ParallelOptions { MaxDegreeOfParallelism = 10 }, async (i, _) =>
        {
            var (body, elapsed, status) = await host.SearchAsync(Terms[i % Terms.Length], company: i % 3 == 0);
            timings[i] = elapsed.TotalMilliseconds;
            if (status != 200) failures.Add($"call {i}: HTTP {status}");
            else if (body.GetProperty("partial").GetBoolean()) Interlocked.Increment(ref partial);
        });
        wall.Stop();

        var sorted = timings.Order().ToArray();
        double Percentile(double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];
        output.WriteLine($"LATENCY calls={calls} concurrency=10 wall={wall.Elapsed.TotalSeconds:F1}s p50={Percentile(0.50):F1} ms p95={Percentile(0.95):F1} ms p99={Percentile(0.99):F1} ms max={sorted[^1]:F1} ms partial={partial} non200={failures.Count}");
        foreach (var term in Terms)
        {
            var own = Enumerable.Range(0, calls).Where(i => Terms[i % Terms.Length] == term).Select(i => timings[i]).Order().ToArray();
            output.WriteLine($"  term {term,-10} n={own.Length} p50={own[own.Length / 2]:F1} ms max={own[^1]:F1} ms");
        }

        Assert.Empty(failures);
        Assert.True(partial == 0, $"{partial} of {calls} responses were partial (a provider hit its 300 ms budget).");
        Assert.True(Percentile(0.95) < 300, $"p95 {Percentile(0.95):F1} ms is not under 300 ms (p50 {Percentile(0.50):F1}, p99 {Percentile(0.99):F1}, max {sorted[^1]:F1}).");
    }
}
