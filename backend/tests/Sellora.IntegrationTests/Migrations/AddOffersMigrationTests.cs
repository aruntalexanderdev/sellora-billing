using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// R5a <c>AddOffers</c> + <c>ValidateOfferConstraints</c>: additive (old invoices keep every value and read "no offer", the previous build can still insert), the CHECKs and
/// foreign keys of the design hold, V__offers-validation.sql is clean on carried-forward data and finds broken rows, Down restores the previous schema and refuses
/// once an invoice used an offer.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddOffersMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261218095635_AddUserDashboardLayouts";
    private const string Add = "20261228094649_AddOffers";
    private const string Validate = "20261228094801_ValidateOfferConstraints";
    private const string ValidationFile = "offers-validation.sql";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static readonly string User = G(12);
    private static readonly string Pen = G(20), PenPiece = G(30), RiceKg = G(32), Invoice = G(83), Line = G(96);

    private async Task<TestDatabase> AtAsync(string target)
    {
        var database = await CreateWithSecondCompanyAtAsync(postgres, Previous);
        await DefaultRawInsertsToDefaultCompanyAsync(database);
        if (target != Previous) await MigrateToAsync(database, target);
        return database;
    }

    /// <summary>A valid approved company offer (10% off lines, all branches); <paramref name="set"/> replaces columns.</summary>
    private static string Offer(int id, params (string Column, string Sql)[] set)
    {
        var columns = new Dictionary<string, string>
        {
            ["Id"] = $"'{G(id)}'", ["CompanyId"] = $"'{DefaultCompany}'", ["BranchId"] = "NULL", ["AllBranches"] = "true", ["Name"] = "'Snack Week'", ["Kind"] = "'LinePercent'", ["Value"] = "10",
            ["StartsAt"] = "'2026-12-26 00:00'", ["EndsAt"] = "'2027-01-03 00:00'", ["Status"] = "'Approved'",
            ["CreatedAt"] = "now()", ["CreatedByUserId"] = $"'{User}'", ["UpdatedAt"] = "now()", ["UpdatedByUserId"] = $"'{User}'",
        };
        foreach (var (column, sql) in set) columns[column] = sql;
        return $"INSERT INTO \"Offers\" ({string.Join(", ", columns.Keys.Select(c => $"\"{c}\""))}) VALUES ({string.Join(", ", columns.Values)});";
    }

    private static string Target(int offer, string type, string? product = null, string? unit = null, string? category = null) => $"""
        INSERT INTO "OfferTargets" ("Id", "OfferId", "TargetType", "ProductId", "ProductUnitId", "CategoryId")
        VALUES (gen_random_uuid(), '{G(offer)}', '{type}', {Q(product)}, {Q(unit)}, {Q(category)});
        """;

    private static string Q(string? id) => id is null ? "NULL" : $"'{id}'";
    private static string Level(int offer) => $"""INSERT INTO "OfferPriceLevels" ("OfferId", "PriceLevel") VALUES ('{G(offer)}', 'Retail');""";

    private static async Task RejectedAsync(TestDatabase d, string sqlState, string constraint, string sql)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(d, sql));
        Assert.True((sqlState, constraint) == (ex.SqlState, ex.ConstraintName), $"expected {sqlState}/{constraint} but got {ex.SqlState}/{ex.ConstraintName}: {ex.MessageText}");
    }

    [Fact]
    public async Task Up_KeepsEveryInvoiceValue_ReadsNoOffer_AndEveryConstraintEndsValidated()
    {
        await using var d = await AtAsync(Previous);
        const string invoices = """SELECT md5(string_agg(concat_ws('|', "Id", "Subtotal", "DiscountTotal", "TaxTotal", "GrandTotal", "BillDiscountAmount"), ',' ORDER BY "Id")) FROM "SalesInvoices" """;
        const string lines = """SELECT md5(string_agg(concat_ws('|', "Id", "Qty", "UnitPrice", "Discount", "TaxableValue", "LineTotal"), ',' ORDER BY "Id")) FROM "SalesInvoiceLines" """;
        var before = (await ScalarAsync<string>(d, invoices), await ScalarAsync<string>(d, lines), string.Join(",", await RowCountsAsync(d, CountedTables)));

        await MigrateToAsync(d, Add);
        Assert.Equal(6L, await ScalarAsync<long>(d, """SELECT count(*) FROM pg_constraint WHERE NOT convalidated AND conname LIKE '%Offer%' """)
            + await ScalarAsync<long>(d, """SELECT count(*) FROM pg_constraint WHERE NOT convalidated AND conname = 'CK_SalesInvoiceLines_Discounts_WithinGross' """));
        await MigrateToAsync(d, Validate);

        Assert.Equal(before, (await ScalarAsync<string>(d, invoices), await ScalarAsync<string>(d, lines), string.Join(",", await RowCountsAsync(d, CountedTables))));
        Assert.Equal(0L, await ScalarAsync<long>(d, """SELECT count(*) FROM "SalesInvoiceLines" WHERE "OfferId" IS NOT NULL OR "OfferDiscount" <> 0 OR "BillOfferShare" <> 0"""));
        Assert.Equal(0L, await ScalarAsync<long>(d, """SELECT count(*) FROM pg_constraint WHERE NOT convalidated"""));
        Assert.Equal(2L, await ScalarAsync<long>(d, """SELECT count(*) FROM pg_indexes WHERE indexname IN ('IX_SalesInvoices_CompanyId_BillOfferId', 'IX_SalesInvoiceLines_OfferId') AND indexdef LIKE '%IS NOT NULL%' """));
        await ValidationScripts.AssertZeroRowsAsync(d, ValidationFile, 6, "after Up");
    }

    [Fact]
    public async Task PreviousBuild_CanStillInsertASaleLine_WithoutNamingTheNewColumns()
    {
        await using var d = await AtAsync(Previous);
        await MigrateToAsync(d, Validate);
        // Every column the previous build knew, copied from an existing line; the offer columns are left to their defaults.
        await ExecuteAsync(d, $$"""
            DO $x$
            DECLARE cols text;
            BEGIN
                SELECT string_agg(quote_ident(column_name), ', ') INTO cols FROM information_schema.columns
                WHERE table_name = 'SalesInvoiceLines' AND column_name NOT IN ('Id', 'OfferId', 'OfferName', 'OfferKind', 'OfferValue', 'OfferDiscount', 'BillOfferShare');
                EXECUTE format('INSERT INTO "SalesInvoiceLines" ("Id", %s) SELECT %L, %s FROM "SalesInvoiceLines" WHERE "Id" = %L', cols, '{{G(700)}}', cols, '{{Line}}');
            END $x$;
            """);
        Assert.Equal(0m, await ScalarAsync<decimal>(d, $"""SELECT "OfferDiscount" + "BillOfferShare" FROM "SalesInvoiceLines" WHERE "Id" = '{G(700)}' """));
    }

    [Fact]
    public async Task Offers_ChecksRejectEveryRuleOfTheDesign()
    {
        await using var d = await AtAsync(Validate);
        var branch = ("BranchId", $"'{DefaultBranch}'");
        var notAll = ("AllBranches", "false");
        (string Constraint, (string, string)[] Set)[] bad =
        [
            ("CK_Offers_Kind_Valid", [("Kind", "'Gift'")]),
            ("CK_Offers_Status_Valid", [("Status", "'Active'")]),
            ("CK_Offers_Name_NotBlank", [("Name", "'  '")]),
            ("CK_Offers_Value_Range", [("Value", "0")]),
            ("CK_Offers_Value_Range", [("Value", "100.01")]),
            ("CK_Offers_MaxDiscount_PercentOnly", [("Kind", "'LineAmount'"), ("MaxDiscount", "5")]),
            ("CK_Offers_MaxDiscount_PercentOnly", [("MaxDiscount", "0")]),
            ("CK_Offers_MinBillAmount_BillOnly", [("MinBillAmount", "100")]),
            ("CK_Offers_MinBillAmount_BillOnly", [("Kind", "'BillPercent'")]),
            ("CK_Offers_MinBillAmount_BillOnly", [("Kind", "'BillAmount'"), ("MinBillAmount", "0")]),
            ("CK_Offers_Period", [("EndsAt", "'2026-12-26 00:00'")]),
            ("CK_Offers_Weekdays_Range", [("Weekdays", "0")]),
            ("CK_Offers_Weekdays_Range", [("Weekdays", "128")]),
            ("CK_Offers_Window_Pair", [("WindowStart", "'17:00'")]),
            ("CK_Offers_Window_Pair", [("WindowStart", "'17:00'"), ("WindowEnd", "'17:00'")]),
            ("CK_Offers_BranchOffer_Limits", [branch]),
            ("CK_Offers_BranchOffer_Limits", [branch, notAll, ("AllowBelowCost", "true")]),
            ("CK_Offers_CompanyOffer_NoApproval", [("Status", "'Pending'")]),
            ("CK_Offers_Rejected_HasReason", [branch, notAll, ("Status", "'Rejected'")]),
            ("CK_Offers_PausedByCompany_WhenPaused", [("PausedByCompany", "true")]),
            ("CK_Offers_Submitted_Pair", [("SubmittedAt", "now()")]),
            ("CK_Offers_Decided_Pair", [("DecidedByUserId", $"'{User}'")]),
        ];
        foreach (var (constraint, set) in bad) await RejectedAsync(d, "23514", constraint, Offer(800, set));
        await RejectedAsync(d, "23503", "FK_Offers_Branches_CompanyId_BranchId", Offer(800, ("CompanyId", $"'{OtherCompany}'"), branch, notAll)); // another company's branch

        await ExecuteAsync(d, Offer(801) + Offer(802, ("Kind", "'LineAmount'"), ("Value", "500")) + Offer(803, ("Kind", "'BillPercent'"), ("MinBillAmount", "2000"), ("MaxDiscount", "50"))
            + Offer(804, ("WindowStart", "'22:00'"), ("WindowEnd", "'02:00'"), ("AllowBelowCost", "true")) + Offer(805, branch, notAll, ("Status", "'Rejected'"), ("RejectionReason", "'Too high'")));
        Assert.Equal(127, (int)await ScalarAsync<short>(d, $"""SELECT "Weekdays" FROM "Offers" WHERE "Id" = '{G(801)}' """));
    }

    [Fact]
    public async Task Targets_IdsMatchTheirType_AreUnique_AndGoWithTheirOffer()
    {
        await using var d = await AtAsync(Validate);
        await ExecuteAsync(d, Offer(810) + Target(810, "Product", Pen) + Target(810, "Product", Pen, PenPiece) + Level(810));

        await RejectedAsync(d, "23514", "CK_OfferTargets_Ids_MatchType", Target(810, "Category", Pen));
        await RejectedAsync(d, "23514", "CK_OfferTargets_Ids_MatchType", Target(810, "Product"));
        await RejectedAsync(d, "23514", "CK_OfferTargets_TargetType_Valid", Target(810, "Brand"));
        await RejectedAsync(d, "23505", "UX_OfferTargets_Offer_Target", Target(810, "Product", Pen));
        await RejectedAsync(d, "23503", "FK_OfferTargets_ProductUnits_ProductId_ProductUnitId", Target(810, "Product", Pen, RiceKg)); // the unit of another product
        await RejectedAsync(d, "23514", "CK_OfferPriceLevels_PriceLevel_Valid", $"""INSERT INTO "OfferPriceLevels" ("OfferId", "PriceLevel") VALUES ('{G(810)}', 'Gold');""");

        await ExecuteAsync(d, $"""DELETE FROM "Offers" WHERE "Id" = '{G(810)}';""");
        Assert.Equal(["OfferTargets=0", "OfferPriceLevels=0", "OfferBranches=0"], await RowCountsAsync(d, "OfferTargets", "OfferPriceLevels", "OfferBranches"));
    }

    [Fact]
    public async Task InvoiceSnapshots_AreAllOrNothing_StayWithinTheGross_AndProtectAUsedOffer()
    {
        await using var d = await AtAsync(Validate);
        await ExecuteAsync(d, Offer(820) + Offer(821, ("Kind", "'BillAmount'"), ("MinBillAmount", "20"), ("Value", "3")));
        string LineSet(string set) => $"""UPDATE "SalesInvoiceLines" SET {set} WHERE "Id" = '{Line}';""";       // 2 x 6 = 12, no manual discount
        string BillSet(string set) => $"""UPDATE "SalesInvoices" SET {set} WHERE "Id" = '{Invoice}';""";
        var line = $"""  "OfferId" = '{G(820)}', "OfferName" = 'Snack Week', "OfferKind" = 'LinePercent', "OfferValue" = 10 """;
        var bill = $"""  "BillOfferId" = '{G(821)}', "BillOfferName" = 'Saver', "BillOfferKind" = 'BillAmount', "BillOfferValue" = 3, "BillOfferMinAmount" = 20 """;

        await RejectedAsync(d, "23514", "CK_SalesInvoiceLines_Offer_Snapshot", LineSet("\"OfferDiscount\" = 1"));
        await RejectedAsync(d, "23514", "CK_SalesInvoiceLines_Offer_Snapshot", LineSet($"\"OfferId\" = '{G(820)}'"));
        await RejectedAsync(d, "23514", "CK_SalesInvoiceLines_Offer_Snapshot", LineSet(line.Replace("'LinePercent'", "'BillAmount'")));
        await RejectedAsync(d, "23514", "CK_SalesInvoiceLines_OfferAmounts_NonNegative", LineSet(line + ", \"OfferDiscount\" = -1"));
        await RejectedAsync(d, "23514", "CK_SalesInvoiceLines_Discounts_WithinGross", LineSet(line + ", \"Discount\" = 2, \"OfferDiscount\" = 10.01"));
        await RejectedAsync(d, "23514", "CK_SalesInvoices_BillOffer_Snapshot", BillSet("\"BillOfferAmount\" = 3"));
        await RejectedAsync(d, "23514", "CK_SalesInvoices_BillOffer_Snapshot", BillSet(bill.Replace("= 20", "= NULL")));

        await ExecuteAsync(d, LineSet(line + ", \"OfferDiscount\" = 1.2, \"BillOfferShare\" = 3") + BillSet(bill + ", \"BillOfferAmount\" = 3"));
        await RejectedAsync(d, "23503", "FK_SalesInvoiceLines_Offers_OfferId", $"""DELETE FROM "Offers" WHERE "Id" = '{G(820)}';""");
        await RejectedAsync(d, "23503", "FK_SalesInvoices_Offers_CompanyId_BillOfferId", $"""DELETE FROM "Offers" WHERE "Id" = '{G(821)}';""");
    }

    [Fact]
    public async Task ValidationSql_PassesOnGoodOffers_AndFindsEachBrokenRow()
    {
        await using var d = await AtAsync(Validate);
        await ExecuteAsync(d, Offer(830) + Target(830, "Product", Pen) + Level(830)
            + Offer(831, ("AllBranches", "false"), ("Kind", "'BillAmount'"), ("MinBillAmount", "20"), ("Value", "3")) + Level(831)
            + $"""INSERT INTO "OfferBranches" ("OfferId", "BranchId") VALUES ('{G(831)}', '{DefaultBranch}');"""
            + Offer(832, ("Status", "'Draft'")));                                                                  // an unfinished draft is fine
        await ValidationScripts.AssertZeroRowsAsync(d, ValidationFile, 6, "good offers");

        async Task<List<string>> FailingAsync()
        {
            var ids = new List<string>();
            foreach (var (id, sql) in ValidationScripts.Statements(ValidationFile))
            {
                if ((await QueryAsync(d, sql, r => r.GetString(0))).Count > 0) ids.Add(id);
            }
            return ids;
        }

        await ExecuteAsync(d, $"""UPDATE "SalesInvoiceLines" SET "BillOfferShare" = 1 WHERE "Id" = '{Line}';""");
        Assert.Equal(["O1"], await FailingAsync());
        await ExecuteAsync(d, $"""UPDATE "SalesInvoiceLines" SET "BillOfferShare" = 0 WHERE "Id" = '{Line}';""");

        await ExecuteAsync(d, Offer(833, ("CompanyId", $"'{OtherCompany}'")) + Target(833, "Product", Pen) + Level(833)
            + $"""UPDATE "SalesInvoiceLines" SET "OfferId" = '{G(833)}', "OfferName" = 'x', "OfferKind" = 'LinePercent', "OfferValue" = 10 WHERE "Id" = '{Line}';""");
        Assert.Equal(["O2", "O4"], await FailingAsync());
        await ExecuteAsync(d, $"""UPDATE "SalesInvoiceLines" SET "OfferId" = NULL, "OfferName" = NULL, "OfferKind" = NULL, "OfferValue" = NULL WHERE "Id" = '{Line}'; DELETE FROM "Offers" WHERE "Id" = '{G(833)}';""");

        await ExecuteAsync(d, Offer(834, ("Kind", "'LineAmount'")) + Target(834, "Product", Pen) + Level(834));     // a flat amount needs a unit
        Assert.Equal(["O5"], await FailingAsync());
        await ExecuteAsync(d, $"""DELETE FROM "Offers" WHERE "Id" = '{G(834)}'; DELETE FROM "OfferBranches";""");
        Assert.Equal(["O6"], await FailingAsync());
    }

    [Fact]
    public async Task Down_RestoresThePreviousSchema_ButRefusesOnceAnInvoiceUsedAnOffer()
    {
        await using var d = await AtAsync(Previous);
        var expected = await SchemaSignatureAsync(d);
        await MigrateToAsync(d, Validate);
        await ExecuteAsync(d, Offer(840) + $"""UPDATE "SalesInvoiceLines" SET "OfferId" = '{G(840)}', "OfferName" = 'x', "OfferKind" = 'LinePercent', "OfferValue" = 10 WHERE "Id" = '{Line}';""");

        var ex = await Assert.ThrowsAsync<PostgresException>(() => MigrateToAsync(d, Previous));
        Assert.Contains("invoices use offers", ex.MessageText);
        Assert.Contains(Add, await AppliedAsync(d));

        await ExecuteAsync(d, $"""UPDATE "SalesInvoiceLines" SET "OfferId" = NULL, "OfferName" = NULL, "OfferKind" = NULL, "OfferValue" = NULL WHERE "Id" = '{Line}';""");
        await MigrateToAsync(d, Previous);
        Assert.Equal(expected, await SchemaSignatureAsync(d));
    }

    [Fact]
    public async Task Ef_RoundTripsAnOffer_RefusesAStaleEdit_AndHidesOtherCompaniesAndBranches()
    {
        await using var d = await AtAsync(Validate);
        await MigrateToAsync(d);
        var id = Guid.Parse(G(850));
        await using (var db = d.CreateDbContext())
        {
            db.Offers.Add(new Offer
            {
                Id = id, BranchId = Guid.Parse(DefaultBranch), Name = "Evening", Kind = OfferKind.LinePercent, Value = 12.5m, StartsAt = new DateTime(2026, 12, 28, 9, 30, 0), EndsAt = new DateTime(2027, 1, 3),
                Weekdays = 31, WindowStart = new TimeOnly(17, 0), WindowEnd = new TimeOnly(19, 0), CreatedByUserId = Guid.Parse(User), UpdatedByUserId = Guid.Parse(User),
                Targets = { new OfferTarget { Id = Guid.NewGuid(), TargetType = OfferTargetType.Product, ProductId = Guid.Parse(Pen) } }, PriceLevels = { new OfferPriceLevel { PriceLevel = PriceLevel.Retail } },
            });
            await db.SaveChangesAsync();
        }

        await using var first = d.CreateDbContext();
        await using var second = d.CreateDbContext();
        var mine = await first.Offers.Include(o => o.Targets).Include(o => o.PriceLevels).SingleAsync(o => o.Id == id);
        var stale = await second.Offers.SingleAsync(o => o.Id == id);
        Assert.Equal((new DateTime(2026, 12, 28, 9, 30, 0), new TimeOnly(17, 0), 1, 1), (mine.StartsAt, mine.WindowStart, mine.Targets.Count, mine.PriceLevels.Count)); // wall-clock time, not shifted
        mine.Name = "Evening deal";
        await first.SaveChangesAsync();
        stale.Name = "Lost update";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        await using var other = d.CreateDbContext(Guid.Parse(OtherCompany));
        Assert.Equal((0, 0, 0), (await other.Offers.CountAsync(), await other.OfferTargets.CountAsync(), await other.OfferPriceLevels.CountAsync()));
        await using var otherBranch = d.CreateDbContext(branch: BranchContext.None);
        Assert.Equal(0, await otherBranch.Offers.CountAsync());
    }
}
