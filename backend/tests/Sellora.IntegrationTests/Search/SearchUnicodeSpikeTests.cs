using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Npgsql;
using Sellora.Api.Search;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using Xunit.Abstractions;

namespace Sellora.IntegrationTests.Search;

/// <summary>Known gaps of the phase-1 design (GS-D25: only the query is NFC-normalised): measured and reported, never failing the suite. Opt in with <c>SELLORA_SPIKE_GAPS=1</c>.</summary>
public sealed class KnownGapTheoryAttribute : TheoryAttribute
{
    public KnownGapTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("SELLORA_SPIKE_GAPS") != "1")
            Skip = "Known gap (GS-D25): chillu / Arabic folding / stored-NFD are not unified in phase 1; this is a measurement. Set SELLORA_SPIKE_GAPS=1 to print it; the owner decides folding after spike S2.";
    }
}

/// <summary>
/// Spike S2 (OQ4, AC26): does global search work on Malayalam and Arabic names? A database is created with each locale (the precedent is
/// <c>AddCountryStateMastersMigrationTests</c>: "C" and "C.UTF-8"; the Testcontainers image's own default, en_US.utf8, is the third), migrated, given the real
/// trigram indexes (DbMigrator scripts) and ~240 plausible Malayalam and Arabic product and customer names in-file (plus 30k Latin filler rows per table so the planner
/// has a reason to choose an index). Recall is measured through the real <c>/api/v1/search</c> endpoint. For a query that matches more than five rows the endpoint
/// can only return five, so recall is |returned ∩ expected| / min(5, |expected|) with the expected set computed in C# (ordinal, ignore case), and any returned row that
/// is not expected counts as a false positive.
/// </summary>
[Collection(PostgresCollection.Name)]
public class SearchUnicodeSpikeTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConcurrentDictionary<string, SpikeWorld?> Worlds = new();

    private sealed record Row(Guid Id, string Name, string Type, string Script, string Kind);   // Kind: core | tashkeel | tatweel | nfd | legacy-chillu

    private sealed record SpikeWorld(string Locale, SearchHost Host, List<Row> Rows);

    private sealed record Measurement(string Id, string Label, int Hits, int Total, string Note = "")
    {
        public double Percent => Total == 0 ? 0 : 100.0 * Hits / Total;
        public override string ToString() => $"({Id}) {Label}: {Hits}/{Total} = {Percent:F1}%{(Note.Length > 0 ? "  " + Note : "")}";
    }

    // ---- data ---------------------------------------------------------------------------------------------------------------------

    private static string Nfc(string s) => s.Normalize(NormalizationForm.FormC);

    private static readonly string[] MlItems =
    [
        "അരി", "പഞ്ചസാര", "വെളിച്ചെണ്ണ", "ചായപ്പൊടി", "മുളകുപൊടി", "മഞ്ഞൾപ്പൊടി", "ഉപ്പ്", "ഗോതമ്പ് മാവ്", "തുവര പരിപ്പ്", "ചെറുപയർ", "കടല", "നെയ്യ്", "പാൽ", "തൈര്",
        "വെണ്ണ", "ബിസ്കറ്റ്", "സോപ്പ്", "ടൂത്ത്പേസ്റ്റ്", "ഷാംപൂ", "കുരുമുളക്", "ഏലക്ക", "ഗ്രാമ്പൂ", "കറുവപ്പട്ട", "ഉള്ളി", "തക്കാളി", "ഉരുളക്കിഴങ്ങ്", "മുട്ട", "ഓട്സ്", "തേൻ",
        "അവൽ", "കപ്പ", "ചക്ക", "പഴം", "ശർക്കര", "റവ", "മൈദ", "പപ്പടം", "അച്ചാർ", "ചമ്മന്തിപ്പൊടി", "ഇഡ്ഡലി മാവ്", "പുട്ടുപൊടി", "കശുവണ്ടി", "ബദാം",
    ];

    private static readonly string[] MlBrands =
    [
        "മലബാർ", "കേരള", "തൃശൂർ", "കൊച്ചിൻ", "വയനാടൻ", "പാലക്കാടൻ", "നാടൻ", "ഹൈറേഞ്ച്", "ശ്രീ", "അമൃത്", "ഫ്രഷ്", "പ്രീമിയം", "സൂപ്പർ", "റോയൽ", "സ്പെഷ്യൽ", "ഓർഗാനിക്",
        "കണ്ണൂർ", "ആലപ്പുഴ", "കോട്ടയം", "ഇടുക്കി",
    ];

    private static readonly string[] MlSizes = ["1 കിലോ", "500 ഗ്രാം", "250 ഗ്രാം", "1 ലിറ്റർ", "200 മില്ലി", "5 കിലോ"];

    private static readonly string[] MlFirst =
    [
        "രാജു", "സുരേഷ്", "അനിൽ", "ബിജു", "ജോസ്", "മുഹമ്മദ്", "ഫാത്തിമ", "ലക്ഷ്മി", "സജീവൻ", "രമേശൻ", "ഷാജി", "ഗോപാലൻ", "വിനോദ്", "സതീഷ്", "മായ", "ദീപ", "രാധ",
        "ഉണ്ണികൃഷ്ണൻ", "അബ്ദുൾ", "ഹസ്സൻ",
    ];

    private static readonly string[] MlLast = ["നായർ", "മേനോൻ", "പിള്ള", "കുര്യൻ", "തോമസ്", "വർഗീസ്", "പണിക്കർ", "വാര്യർ", "നമ്പ്യാർ", "ഇബ്രാഹിം", "സ്റ്റോഴ്സ്", "ട്രേഡേഴ്സ്"];

    private static readonly string[] ArItems =
    [
        "أرز بسمتي", "سكر أبيض", "زيت زيتون", "زيت عباد الشمس", "شاي أحمر", "قهوة عربية", "دقيق القمح", "حليب كامل الدسم", "لبن زبادي", "جبنة بيضاء", "تمر مجدول", "عسل طبيعي",
        "مياه معدنية", "عصير برتقال", "بسكويت بالشوكولاتة", "صابون", "شامبو", "معجون أسنان", "منظف أطباق", "مكرونة", "طحينة", "حمص", "عدس أصفر", "فول مدمس", "بهارات مشكلة",
        "هيل أخضر", "زعفران", "أرز مصري", "آيس كريم", "مربى فراولة", "قشطة", "زبدة", "بيض", "موز", "تفاح", "خيار", "طماطم", "بصل", "بطاطس", "ملح", "فلفل أسود", "قرفة", "زنجبيل",
        "نعناع", "ليمون", "ماء ورد", "معمول", "كنافة",
    ];

    private static readonly string[] ArBrands =
    [
        "الصافي", "المراعي", "الإماراتية", "المدينة", "النخلة", "الريان", "الفجر", "الأصيل", "الوطنية", "الحرمين", "الشرق", "الواحة", "النور", "السلطان", "الأمير", "أبو ظبي", "الخليج",
        "دبي", "الشارقة", "عجمان",
    ];

    private static readonly string[] ArSizes = ["1 كيلو", "500 جرام", "250 جرام", "1 لتر", "2 لتر", "5 كيلو"];

    private static readonly string[] ArFirst =
    [
        "محمد", "أحمد", "فاطمة", "عبد الله", "مصطفى", "عيسى", "ليلى", "إبراهيم", "آمنة", "يحيى", "موسى", "خالد", "سارة", "مريم", "عمر", "علي", "حسن", "زينب", "نورة", "سلمى",
    ];

    private static readonly string[] ArLast = ["المنصوري", "الكعبي", "الشامسي", "النعيمي", "الهاشمي", "القاسمي", "العلي", "الزهراني", "الأحمد", "السيد"];

    private static readonly string[] ArShops = ["مؤسسة النور للتجارة", "شركة الأمل", "مخبز الواحة", "بقالة الإمارات", "سوبر ماركت الخليج"];

    private static string ToLegacyChillu(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            var baseConsonant = c switch { 'ൺ' => 'ണ', 'ൻ' => 'ന', 'ർ' => 'ര', 'ൽ' => 'ല', 'ൾ' => 'ള', 'ൿ' => 'ക', _ => '\0' };
            if (baseConsonant == '\0') sb.Append(c);
            else sb.Append(baseConsonant).Append('്').Append('‍');   // consonant + VIRAMA + ZWJ
        }
        return sb.ToString();
    }

    private static bool HasChillu(string s) => s.Any(c => c is >= 'ൺ' and <= 'ൿ');

    private static bool HasMlDecomposable(string s) => Nfc(s) != s.Normalize(NormalizationForm.FormD);

    private static string AddTashkeel(string s)
    {
        var sb = new StringBuilder();
        var letters = 0;
        foreach (var c in s)
        {
            sb.Append(c);
            if (c is >= 'ء' and <= 'ي') { letters++; sb.Append(letters % 2 == 1 ? 'َ' : 'ْ'); }   // fatha / sukun
        }
        return sb.ToString();
    }

    private static string AddTatweel(string s)
    {
        var words = s.Split(' ');
        words[0] = words[0].Length > 1 ? words[0][..1] + 'ـ' + words[0][1..] : words[0];
        return string.Join(' ', words);
    }

    private static List<Row> BuildRows()
    {
        var rows = new List<Row>();
        var used = new HashSet<string>();
        Row Add(string name, string type, string script, string kind)
        {
            var row = new Row(Guid.NewGuid(), name, type, script, kind);
            rows.Add(row);
            used.Add(name);
            return row;
        }

        // Malayalam products: candidates by brand x item x size; the first 60 are core, then 20 stored NFD, 20 stored in the legacy chillu spelling.
        var mlProducts = new List<string>();
        for (var i = 0; i < 600; i++) mlProducts.Add(Nfc($"{MlBrands[i % MlBrands.Length]} {MlItems[(i * 7 + 3) % MlItems.Length]} {MlSizes[i % MlSizes.Length]}"));
        var distinct = mlProducts.Distinct().ToList();
        foreach (var n in distinct.Take(60)) Add(n, SearchTypes.Products, "ml", "core");
        foreach (var n in distinct.Skip(60).Where(HasMlDecomposable).Take(20)) Add(n.Normalize(NormalizationForm.FormD), SearchTypes.Products, "ml", "nfd");
        foreach (var n in distinct.Skip(60).Where(n => HasChillu(n) && !used.Contains(n)).Take(20)) Add(ToLegacyChillu(n), SearchTypes.Products, "ml", "legacy-chillu");
        // Malayalam customers (40): person names and shops.
        for (var i = 0; rows.Count(r => r.Script == "ml" && r.Type == SearchTypes.Customers) < 40; i++)
        {
            var n = Nfc($"{MlFirst[i % MlFirst.Length]} {MlLast[(i * 5 + 1) % MlLast.Length]}");
            if (!used.Contains(n)) Add(n, SearchTypes.Customers, "ml", "core");
        }

        // Arabic products: 50 core, 20 stored with tashkeel, 20 with tatweel. Customers (35).
        var arProducts = new List<string>();
        for (var i = 0; i < 600; i++) arProducts.Add(Nfc($"{ArBrands[i % ArBrands.Length]} {ArItems[(i * 7 + 3) % ArItems.Length]} {ArSizes[i % ArSizes.Length]}"));
        var arDistinct = arProducts.Distinct().ToList();
        foreach (var n in arDistinct.Take(50)) Add(n, SearchTypes.Products, "ar", "core");
        foreach (var n in arDistinct.Skip(50).Take(20)) Add(AddTashkeel(n), SearchTypes.Products, "ar", "tashkeel");
        foreach (var n in arDistinct.Skip(70).Take(20)) Add(AddTatweel(n), SearchTypes.Products, "ar", "tatweel");
        for (var i = 0; i < ArFirst.Length; i++) Add(Nfc($"{ArFirst[i]} {ArLast[(i * 3) % ArLast.Length]}"), SearchTypes.Customers, "ar", "core");
        foreach (var shop in ArShops) Add(Nfc(shop), SearchTypes.Customers, "ar", "core");
        foreach (var first in new[] { "مصطفى", "عيسى", "ليلى", "يحيى", "موسى" }) Add(Nfc($"{first} كمال"), SearchTypes.Customers, "ar", "core");
        return rows;
    }

    // ---- world --------------------------------------------------------------------------------------------------------------------

    private async Task<SpikeWorld?> WorldAsync(string locale)
    {
        await Gate.WaitAsync();
        try
        {
            if (Worlds.TryGetValue(locale, out var cached)) return cached;
            var world = await BuildAsync(locale);
            Worlds[locale] = world;
            return world;
        }
        finally { Gate.Release(); }
    }

    private async Task<SpikeWorld?> BuildAsync(string locale)
    {
        var name = "sellora_test_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlConnection(postgres.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE '{locale}' LC_CTYPE '{locale}'", admin);
            try { await create.ExecuteNonQueryAsync(); }
            catch (PostgresException ex)
            {
                output.WriteLine($"locale {locale} is not available in this PostgreSQL image: {ex.MessageText}");
                return null;
            }
        }
        postgres.Track(name);
        var database = new TestDatabase(name, PostgresFixture.ConnectionStringFor(postgres.ConnectionString, name), postgres.ConnectionString);
        await using (var db = database.CreateDbContext()) await db.MigrateToHeadAsync();
        await Sql.ApplyReleaseScriptsAsync(database);
        var host = await SearchHost.StartAsync(database);
        var company = SearchHost.CompanyId;

        var rows = BuildRows();
        foreach (var type in new[] { SearchTypes.Products, SearchTypes.Customers })
        {
            var values = string.Join(",", rows.Where(r => r.Type == type).Select((r, i) => $"({i + 1},'{r.Name.Replace("'", "''")}','{r.Id}'::uuid)"));
            var over = new Dictionary<string, string> { ["Id"] = "id", ["Name"] = "nm" };
            if (type == SearchTypes.Products) over["Sku"] = "'S-' || g";
            await BulkSeed.InsertAsync(database, type == SearchTypes.Products ? "Products" : "Customers", 0, company, over, $"(VALUES {values}) AS src(g, nm, id)");
        }
        // Latin filler so that the planner has a reason to prefer the trigram index over a sequential scan.
        await BulkSeed.InsertAsync(database, "Products", 30_000, company, new Dictionary<string, string> { ["Name"] = "'Filler Product ' || g || ' Basmati'", ["Sku"] = "'F-' || g" });
        await BulkSeed.InsertAsync(database, "Customers", 30_000, company, new Dictionary<string, string> { ["Name"] = "'Filler Customer ' || g || ' Nair'" });
        await Sql.ExecuteAsync(database, "VACUUM (ANALYZE)");

        var info = await Sql.QueryAsync(database, "SELECT datctype, pg_encoding_to_char(encoding), version() FROM pg_database WHERE datname = current_database()", r => $"lc_ctype={r.GetString(0)} encoding={r.GetString(1)} {r.GetString(2)[..20]}");
        output.WriteLine($"[{locale}] {string.Join(" ", info)}; rows: {rows.Count} named rows + 60000 filler");
        return new SpikeWorld(locale, host, rows);
    }

    // ---- measurement helpers ------------------------------------------------------------------------------------------------------

    private static async Task<(HashSet<Guid> Ids, bool Partial)> ResultAsync(SpikeWorld w, string query, string type)
    {
        var (body, _, status) = await w.Host.SearchAsync(query, type);
        Assert.Equal(200, status);
        var ids = new HashSet<Guid>();
        foreach (var group in body.GetProperty("groups").EnumerateArray())
            foreach (var item in group.GetProperty("items").EnumerateArray()) ids.Add(item.GetProperty("id").GetGuid());
        return (ids, body.GetProperty("partial").GetBoolean());
    }

    /// <summary>Hit rate of "the endpoint returns the row the query was derived from" (full-name style queries).</summary>
    private static async Task<Measurement> TargetHitsAsync(SpikeWorld w, string id, string label, IEnumerable<(Row Target, string Query)> cases, string note = "")
    {
        int hits = 0, total = 0;
        var misses = new List<string>();
        foreach (var (target, query) in cases)
        {
            total++;
            var (ids, _) = await ResultAsync(w, query, target.Type);
            if (ids.Contains(target.Id)) hits++;
            else if (misses.Count < 3) misses.Add($"'{Printable(query)}'");
        }
        return new Measurement(id, label, hits, total, note + (misses.Count > 0 ? " e.g. missed " + string.Join(", ", misses) : ""));
    }

    /// <summary>Recall of a partial query against the C# oracle (see class summary), with false positives reported.</summary>
    private static async Task<Measurement> OracleRecallAsync(SpikeWorld w, string id, string label, IEnumerable<(Row Source, string Query)> cases)
    {
        int hits = 0, total = 0, falsePositives = 0, queries = 0;
        foreach (var (source, query) in cases)
        {
            queries++;
            var expected = w.Rows.Where(r => r.Type == source.Type && r.Name.Contains(Nfc(query), StringComparison.OrdinalIgnoreCase)).Select(r => r.Id).ToHashSet();
            var (ids, _) = await ResultAsync(w, query, source.Type);
            hits += ids.Count(expected.Contains);
            total += Math.Min(expected.Count, 5);
            falsePositives += ids.Count(i => !expected.Contains(i));
        }
        return new Measurement(id, label, hits, total, $"over {queries} queries, {falsePositives} false positives");
    }

    private static string Printable(string s) => string.Concat(s.Select(c => c < 0x80 ? c.ToString() : c is >= 'ഀ' and <= 'ൿ' or >= '؀' and <= 'ۿ' ? c.ToString() : $"\\u{(int)c:X4}"));

    private static string FirstWord(string name) => name.Split(' ')[0];

    /// <summary>Up to four grapheme clusters from the second cluster on (a user types whole letters), at least three UTF-16 units; null when the name has no such part.</summary>
    private static string? Substring3(string name)
    {
        var elements = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(name.Replace(" ", ""));
        while (e.MoveNext()) elements.Add((string)e.Current);
        for (var start = Math.Min(1, elements.Count - 1); start >= 0; start--)
        {
            var take = elements.Skip(start).Take(4).ToList();
            var text = string.Concat(take);
            if (text.Length >= 3) return text;
            take = elements.Skip(start).ToList();
            text = string.Concat(take);
            if (text.Length >= 3) return text;
        }
        return null;
    }

    private void Report(string locale, IEnumerable<Measurement> measurements)
    {
        foreach (var m in measurements) output.WriteLine($"[{locale}] {m}");
    }

    private static IEnumerable<Row> Core(SpikeWorld w, string script) => w.Rows.Where(r => r.Script == script && r.Kind == "core");

    // ---- (a) trigrams exist ---------------------------------------------------------------------------------------------------------

    private async Task<List<Measurement>> MeasureTrigramsAsync(SpikeWorld w)
    {
        var results = new List<Measurement>();
        foreach (var (script, label) in new[] { ("ml", "Malayalam"), ("ar", "Arabic") })
        {
            var words = Core(w, script).SelectMany(r => r.Name.Split(' ')).Where(x => x.Length >= 3 && !x.All(char.IsDigit)).Distinct().ToArray();
            var counts = await Sql.QueryAsync(w.Host.Database, "SELECT w, cardinality(show_trgm(w)) FROM unnest(ARRAY[" + string.Join(",", words.Select(x => "'" + x + "'")) + "]::text[]) AS w",
                r => (Word: r.GetString(0), Count: r.GetInt32(1)));
            var empty = counts.Where(c => c.Count == 0).Select(c => c.Word).ToList();
            results.Add(new Measurement("a", $"{label} words (3+ chars) with at least one trigram", counts.Count - empty.Count, counts.Count,
                $"avg {counts.Average(c => c.Count):F1} trigrams/word{(empty.Count > 0 ? "; none for e.g. " + string.Join(", ", empty.Take(3)) : "")}"));
        }
        return results;
    }

    [Theory]
    [InlineData("en_US.utf8")]
    [InlineData("C.UTF-8")]
    public async Task S2a_ShowTrgm_YieldsTrigramsForMalayalamAndArabicWords(string locale)
    {
        var w = await WorldAsync(locale);
        if (w is null) return;
        var results = await MeasureTrigramsAsync(w);
        Report(locale, results);
        Assert.All(results, m => Assert.True(m.Hits == m.Total, $"[{locale}] {m}"));
    }

    // ---- (b)(c)(d)(f1) recall through the endpoint -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("en_US.utf8")]
    [InlineData("C.UTF-8")]
    [InlineData("C")]
    public async Task S2bcd_Recall_FullName100Percent_FirstWordPrefix100Percent_Substring95Percent_AndNfdQueryFindsNfcData(string locale)
    {
        var w = await WorldAsync(locale);
        if (w is null) return;
        var results = new List<Measurement>();
        foreach (var (script, label) in new[] { ("ml", "Malayalam"), ("ar", "Arabic") })
        {
            var core = Core(w, script).ToList();
            results.Add(await TargetHitsAsync(w, "b", $"{label} full name", core.Select(r => (r, r.Name))));
            results.Add(await OracleRecallAsync(w, "c", $"{label} first-word prefix", core.Select(r => (r, FirstWord(r.Name)))));
            results.Add(await OracleRecallAsync(w, "d", $"{label} 3+ char substring", core.Select(r => (r, Substring3(r.Name)!)).Where(c => c.Item2 is not null)));
            var decomposable = core.Where(r => r.Name != r.Name.Normalize(NormalizationForm.FormD)).ToList();
            results.Add(await TargetHitsAsync(w, "f1", $"{label} full name typed in NFD, data stored NFC", decomposable.Select(r => (r, r.Name.Normalize(NormalizationForm.FormD)))));
        }
        Report(locale, results);

        Assert.All(results.Where(m => m.Id is "b" or "c" or "f1"), m => Assert.True(m.Total > 0 && m.Hits == m.Total, $"[{locale}] {m}"));
        Assert.All(results.Where(m => m.Id == "d"), m => Assert.True(m.Total > 0 && m.Percent >= 95, $"[{locale}] {m}"));
    }

    // ---- (e) the planner uses the trigram indexes ----------------------------------------------------------------------------------------

    private async Task<(int Samples, int Default, int NoSeq, List<string> NotUsing)> MeasureExplainAsync(SpikeWorld w, string locale)
    {
        var samples = new List<(string Script, Row Row, string Query)>();
        foreach (var script in new[] { "ml", "ar" })
            foreach (var type in new[] { SearchTypes.Products, SearchTypes.Customers })
                foreach (var row in Core(w, script).Where(r => r.Type == type).Take(4))
                    if (Substring3(row.Name) is { } s) samples.Add((script, row, s));
        samples.Add(("latin", new Row(Guid.Empty, "", SearchTypes.Products, "latin", "core"), "Basmati"));   // baseline: the same plan machinery on a Latin term

        var withIndexDefault = 0;
        var withIndexNoSeq = 0;
        var notUsing = new List<string>();
        foreach (var (script, row, query) in samples)
        {
            w.Host.Capture.Commands.Clear();
            w.Host.Capture.Capturing = true;
            await w.Host.SearchAsync(query, row.Type);
            w.Host.Capture.Capturing = false;
            var contains = Plans.SearchStatements(w.Host.Capture).Where(c => c.Parameters.Any(p => p.Value is string s && s.StartsWith('%'))).ToList();
            Assert.NotEmpty(contains);   // a 3+ char term reaches the contains tier only when the first tiers found fewer than six rows: true for every sample
            foreach (var statement in contains)
            {
                var normal = await Plans.ExplainAsync(w.Host.Database, statement);
                var noSeq = await Plans.ExplainAsync(w.Host.Database, statement, seqScanOff: true);
                var usesDefault = normal.Indexes.Any(i => i.EndsWith("_Trgm", StringComparison.Ordinal));
                var usesNoSeq = noSeq.Indexes.Any(i => i.EndsWith("_Trgm", StringComparison.Ordinal));
                if (script != "latin") { if (usesDefault) withIndexDefault++; if (usesNoSeq) withIndexNoSeq++; }
                if (script != "latin" && !usesDefault) notUsing.Add($"{script}/{row.Type} '{Printable(query)}' (default plan: {string.Join(">", normal.Nodes.Distinct())})");
                output.WriteLine($"[{locale}] {script,-5} {row.Type,-9} '{Printable(query)}' default: {(usesDefault ? "TRGM" : "no trgm")} [{string.Join(",", normal.Indexes.Distinct())}] {normal.ExecutionMs:F1} ms; seqscan=off: {(usesNoSeq ? "TRGM" : "no trgm")}");
            }
        }
        var total = samples.Count(s => s.Script != "latin");
        output.WriteLine($"[{locale}] (e) trigram index in the default plan: {withIndexDefault} statements; with seqscan=off: {withIndexNoSeq}; samples {total}");
        return (total, withIndexDefault, withIndexNoSeq, notUsing);
    }

    [Theory]
    [InlineData("en_US.utf8")]
    [InlineData("C.UTF-8")]
    public async Task S2e_Explain_UsesTheTrigramIndex_ForMalayalamAndArabicSubstringQueries(string locale)
    {
        var w = await WorldAsync(locale);
        if (w is null) return;
        var (_, _, _, notUsing) = await MeasureExplainAsync(w, locale);
        Assert.True(notUsing.Count == 0, $"[{locale}] (e) the default plan does not use a _Trgm index for:\n" + string.Join("\n", notUsing));
    }

    // ---- (f2)(g)(h): known gaps of phase 1, measured only ---------------------------------------------------------------------------------

    /// <summary>
    /// A database whose LC_CTYPE is "C" gives non-ASCII letters no trigram at all (show_trgm returns nothing for Malayalam and Arabic words), so the trigram indexes cannot
    /// serve those terms; ILIKE still finds every row (recall 100% in S2bcd) by scanning. The repository does not record the production locale; this measures the case.
    /// </summary>
    [KnownGapTheory]
    [InlineData("C")]
    public async Task S2ae_LocaleC_NoTrigramsForNonAsciiWords_IsMeasuredNotAsserted(string locale)
    {
        var w = await WorldAsync(locale);
        if (w is null) return;
        Report(locale, await MeasureTrigramsAsync(w));
        var (samples, withDefault, withNoSeq, _) = await MeasureExplainAsync(w, locale);
        output.WriteLine($"[{locale}] (e) default plan uses _Trgm for {withDefault}/{samples}; with seqscan=off {withNoSeq}/{samples}");
    }

    [KnownGapTheory]
    [InlineData("en_US.utf8")]
    [InlineData("C.UTF-8")]
    [InlineData("C")]
    public async Task S2fgh_KnownGaps_StoredNfd_ChilluSpellings_ArabicFolding_AreMeasuredNotAsserted(string locale)
    {
        var w = await WorldAsync(locale);
        if (w is null) return;
        var results = new List<Measurement>();
        var mlCore = Core(w, "ml").ToList();
        var arCore = Core(w, "ar").ToList();

        // (f2) stored NFD, query NFC (only the query is normalised in phase 1)
        var nfdRows = w.Rows.Where(r => r.Kind == "nfd").ToList();
        results.Add(await TargetHitsAsync(w, "f2", "Malayalam name stored NFD, typed NFC", nfdRows.Select(r => (r, Nfc(r.Name))), "known gap: stored data is not normalised"));

        // (g) atomic chillu U+0D7A-U+0D7F versus consonant + VIRAMA + ZWJ (not unified by NFC)
        var atomic = mlCore.Where(r => HasChillu(r.Name)).ToList();
        results.Add(await TargetHitsAsync(w, "g1", "stored atomic chillu, query typed with consonant+virama+ZWJ", atomic.Select(r => (r, ToLegacyChillu(r.Name))), "known gap"));
        var legacy = w.Rows.Where(r => r.Kind == "legacy-chillu").ToList();
        results.Add(await TargetHitsAsync(w, "g2", "stored consonant+virama+ZWJ, query typed with atomic chillu", legacy.Select(r => (r, ToAtomicChillu(r.Name))), "known gap"));
        results.Add(await TargetHitsAsync(w, "g0", "control: stored consonant+virama+ZWJ, query typed the same way", legacy.Select(r => (r, r.Name)), "must be 100%: same spelling"));

        // (h) Arabic
        var alef = arCore.Where(r => r.Name.IndexOfAny(['أ', 'إ', 'آ']) >= 0).ToList();
        results.Add(await TargetHitsAsync(w, "h1", "alef with hamza/madda stored, query typed with bare alef", alef.Select(r => (r, r.Name.Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا'))), "known gap"));
        var ta = arCore.Where(r => r.Name.Contains('ة')).ToList();
        results.Add(await TargetHitsAsync(w, "h2", "ta marbuta stored, query typed with ha", ta.Select(r => (r, r.Name.Replace('ة', 'ه'))), "known gap"));
        var maksura = arCore.Where(r => r.Name.Contains('ى')).ToList();
        results.Add(await TargetHitsAsync(w, "h3", "alef maksura stored, query typed with ya", maksura.Select(r => (r, r.Name.Replace('ى', 'ي'))), "known gap"));
        var tashkeel = w.Rows.Where(r => r.Kind == "tashkeel").ToList();
        results.Add(await TargetHitsAsync(w, "h4a", "tashkeel stored, query typed without", tashkeel.Select(r => (r, StripMarks(r.Name))), "known gap"));
        results.Add(await TargetHitsAsync(w, "h4b", "stored plain, query typed with tashkeel", arCore.Where(r => r.Type == SearchTypes.Products).Take(30).Select(r => (r, AddTashkeel(r.Name))), "known gap"));
        var tatweel = w.Rows.Where(r => r.Kind == "tatweel").ToList();
        results.Add(await TargetHitsAsync(w, "h5a", "tatweel stored, query typed without", tatweel.Select(r => (r, r.Name.Replace("ـ", ""))), "known gap"));
        results.Add(await TargetHitsAsync(w, "h5b", "stored plain, query typed with tatweel", arCore.Where(r => r.Type == SearchTypes.Products).Take(30).Select(r => (r, AddTatweel(r.Name))), "known gap"));
        results.Add(await TargetHitsAsync(w, "h0", "control: Arabic stored with tashkeel, query typed the same way", tashkeel.Select(r => (r, r.Name)), "must be 100%: same spelling"));

        Report(locale, results);
        Assert.All(results.Where(m => m.Id is "g0" or "h0"), m => Assert.True(m.Total > 0 && m.Hits == m.Total, $"[{locale}] control failed: {m}"));
    }

    private static string StripMarks(string s) => new(s.Where(c => c is not ('َ' or 'ِ' or 'ُ' or 'ْ' or 'ّ' or 'ً' or 'ٌ' or 'ٍ')).ToArray());

    private static string ToAtomicChillu(string s) => s
        .Replace("ണ്‍", "ൺ").Replace("ന്‍", "ൻ").Replace("ര്‍", "ർ")
        .Replace("ല്‍", "ൽ").Replace("ള്‍", "ൾ").Replace("ക്‍", "ൿ");
}
