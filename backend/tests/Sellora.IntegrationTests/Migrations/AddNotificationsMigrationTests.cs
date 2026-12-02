using Npgsql;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.TestData.CompanyMigrations;

namespace Sellora.IntegrationTests.Migrations;

/// <summary>
/// Notifications N1 <c>AddNotifications</c> (docs/features/notifications.md, Database design and Deployment notes): purely additive (four empty tables, no backfill),
/// the CHECK constraints that bind Kind / Priority / Category / ActionType / IsOpen, the partial unique indexes (one open action per subject, one DedupKey per company),
/// the audience / read cascades, the three validation queries of the deployment notes, and Down.
/// </summary>
[Collection(PostgresCollection.Name)]
public class AddNotificationsMigrationTests(PostgresFixture postgres)
{
    private const string Previous = "20261201104823_AddConsignmentSendBacks";
    private const string This = "20261201124639_AddNotifications";

    private static string G(int n) => $"00000000-0000-0000-0000-{n:x12}";
    private static readonly string N1 = G(0xa001), N2 = G(0xa002), N3 = G(0xa003), Subject = G(0xb001), Subject2 = G(0xb002);

    /// <summary>One Notifications row; every argument is a SQL literal so a test can pass an invalid value.</summary>
    private static string Insert(string id, string kind = "'Info'", string priority = "'Info'", string category = "'Stock'", string? actionType = null, string isOpen = "false",
        string? subject = null, string company = DefaultCompany, string? dedup = null) => $"""
        INSERT INTO "Notifications" ("Id", "CompanyId", "Type", "Category", "Kind", "Priority", "ActionType", "IsOpen", "SubjectId", "DedupKey", "Payload", "CreatedAt", "PublishedAt")
        VALUES ('{id}', '{company}', 'test.event', {category}, {kind}, {priority}, {(actionType is null ? "NULL" : $"'{actionType}'")}, {isOpen},
                {(subject is null ? "NULL" : $"'{subject}'")}, {(dedup is null ? "NULL" : $"'{dedup}'")}, jsonb_build_object(), now(), now());
        """;

    private static string Action(string id, string subject, string isOpen = "true", string actionType = "transfer.approve") =>
        Insert(id, "'Action'", "'Action'", actionType: actionType, isOpen: isOpen, subject: subject);

    [Fact]
    public async Task Up_FromPrevious_CreatesFourEmptyTables_AndTheValidationQueriesReturnNoRows()
    {
        await using var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, Previous); // MigrateToAsync prepares the legacy fixture for the AddTaxProfiles preflight
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT count(*) FROM information_schema.tables WHERE table_name LIKE 'Notification%'"""));

        await MigrateToAsync(database, This);

        foreach (var table in new[] { "Notifications", "NotificationAudiences", "NotificationReads", "NotificationReadStates" })
            Assert.Equal(0L, await ScalarAsync<long>(database, $"""SELECT count(*) FROM "{table}" """));
        Assert.Equal(4L, await ScalarAsync<long>(database, """SELECT count(*) FROM information_schema.tables WHERE table_name LIKE 'Notification%'"""));
        Assert.Equal(2L, await ScalarAsync<long>(database, """SELECT count(*) FROM pg_indexes WHERE indexname IN ('UX_Notifications_OpenAction', 'UX_Notifications_DedupKey')"""));
        await AssertValidationQueriesEmptyAsync(database);
    }

    private static async Task AssertValidationQueriesEmptyAsync(TestDatabase database)
    {
        // Deployment notes, "N1 migration": all three must return 0 rows.
        Assert.Empty(await QueryAsync(database, """SELECT "CompanyId" FROM "Notifications" WHERE "IsOpen" GROUP BY "CompanyId","ActionType","SubjectId" HAVING count(*)>1""", r => r.GetGuid(0)));
        Assert.Empty(await QueryAsync(database, """SELECT n."Id" FROM "Notifications" n WHERE NOT EXISTS (SELECT 1 FROM "NotificationAudiences" a WHERE a."NotificationId"=n."Id")""", r => r.GetGuid(0)));
        Assert.Empty(await QueryAsync(database, """
            SELECT a."NotificationId" FROM "NotificationAudiences" a JOIN "Notifications" n ON n."Id"=a."NotificationId"
            WHERE a."PublishedAt"<>n."PublishedAt" OR a."CompanyId"<>n."CompanyId"
            """, r => r.GetGuid(0)));
    }

    [Fact]
    public async Task CheckConstraints_RejectInvalidKindPriorityCategoryAndActionCombinations()
    {
        await using var database = await postgres.CreateDatabaseAsync();

        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, kind: "'Alert'")), "CK_Notifications_Kind");
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, priority: "'Urgent'")), "CK_Notifications_Priority");
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, category: "'Sales'")), "CK_Notifications_Category");
        // Kind = Action needs an ActionType, Info must not carry one.
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, kind: "'Action'", priority: "'Action'")), "CK_Notifications_ActionType_Kind");
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, actionType: "transfer.approve")), "CK_Notifications_ActionType_Kind");
        // Only an Action can be open.
        await AssertRaisesAsync(() => ExecuteAsync(database, Insert(N1, isOpen: "true")), "CK_Notifications_IsOpen_Kind");
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT count(*) FROM "Notifications" """));

        // The valid shapes of each kind are accepted, for every category and priority of the catalogue.
        await ExecuteAsync(database, Insert(N1, category: "'Announcements'", priority: "'Warning'"));
        await ExecuteAsync(database, Action(N2, Subject));
        await ExecuteAsync(database, Action(N3, Subject2, isOpen: "false"));
        Assert.Equal(3L, await ScalarAsync<long>(database, """SELECT count(*) FROM "Notifications" """));
    }

    [Fact]
    public async Task OpenActionIndex_RejectsASecondOpenActionForTheSameSubject_ButNotAClosedOrOtherOne()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await ExecuteAsync(database, Action(N1, Subject));

        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, Action(N2, Subject)));
        Assert.Equal("23505", ex.SqlState);
        Assert.Contains("UX_Notifications_OpenAction", ex.MessageText);

        await ExecuteAsync(database, Action(N2, Subject, isOpen: "false"));                                // a closed row of the same subject
        await ExecuteAsync(database, Action(N3, Subject, actionType: "transfer.dispatch"));               // another action type, same subject
        await ExecuteAsync(database, Action(G(0xa004), Subject2));                                         // another subject
        await ExecuteAsync(database, $"""UPDATE "Notifications" SET "IsOpen" = false, "ClosedAt" = now() WHERE "Id" = '{N1}'""");
        await ExecuteAsync(database, Action(G(0xa005), Subject));                                          // reopened after the close
        Assert.Equal(5L, await ScalarAsync<long>(database, """SELECT count(*) FROM "Notifications" """));
        // Validation query 1 (no duplicate open action) holds; the bare rows here have no audiences, which query 2 is meant to flag (tested separately).
        Assert.Empty(await QueryAsync(database, """SELECT "CompanyId" FROM "Notifications" WHERE "IsOpen" GROUP BY "CompanyId","ActionType","SubjectId" HAVING count(*)>1""", r => r.GetGuid(0)));
    }

    [Fact]
    public async Task OpenActionIndex_IsPerCompany()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var other = "0c0a1f00-0000-4000-8000-0000000000c9";
        await ExecuteAsync(database, $"""INSERT INTO "Companies" ("Id", "Code", "Name", "IsActive", "CreatedAt") VALUES ('{other}', 'N', 'Other', true, now())""");
        await ExecuteAsync(database, Action(N1, Subject));
        await ExecuteAsync(database, Insert(N2, "'Action'", "'Action'", actionType: "transfer.approve", isOpen: "true", subject: Subject, company: other));

        Assert.Equal(2L, await ScalarAsync<long>(database, """SELECT count(*) FROM "Notifications" WHERE "IsOpen" """));
    }

    [Fact]
    public async Task DedupKeyIndex_RejectsTheSameKeyInOneCompany_AllowsManyNulls()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await ExecuteAsync(database, Insert(N1, dedup: "shipment.planned:1"));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, Insert(N2, dedup: "shipment.planned:1")));
        Assert.Equal("23505", ex.SqlState);
        Assert.Contains("UX_Notifications_DedupKey", ex.MessageText);

        await ExecuteAsync(database, Insert(N2));
        await ExecuteAsync(database, Insert(N3));
    }

    [Fact]
    public async Task AudiencesAndReads_CascadeWithTheirNotification_AndTheValidationQueryFlagsAnOrphanedOrMismatchedRow()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await ExecuteAsync(database, Insert(N1));
        await ExecuteAsync(database, $"""
            INSERT INTO "NotificationAudiences" ("NotificationId", "AudienceKey", "CompanyId", "PermissionCode", "PublishedAt")
            SELECT "Id", 'wide:Sales.View', "CompanyId", 'Sales.View', "PublishedAt" FROM "Notifications" WHERE "Id" = '{N1}';
            INSERT INTO "NotificationReads" ("UserId", "NotificationId", "CompanyId", "ReadAt") VALUES ('{G(0xc001)}', '{N1}', '{DefaultCompany}', now());
            """);
        await AssertValidationQueriesEmptyAsync(database);

        // The guard queries do find a violation: an audience whose PublishedAt drifted, and a notification without any audience.
        await ExecuteAsync(database, $"""UPDATE "NotificationAudiences" SET "PublishedAt" = "PublishedAt" - interval '1 day' WHERE "NotificationId" = '{N1}'""");
        Assert.Single(await QueryAsync(database, """SELECT a."NotificationId" FROM "NotificationAudiences" a JOIN "Notifications" n ON n."Id"=a."NotificationId" WHERE a."PublishedAt"<>n."PublishedAt" OR a."CompanyId"<>n."CompanyId" """, r => r.GetGuid(0)));
        await ExecuteAsync(database, Insert(N2));
        Assert.Single(await QueryAsync(database, """SELECT n."Id" FROM "Notifications" n WHERE NOT EXISTS (SELECT 1 FROM "NotificationAudiences" a WHERE a."NotificationId"=n."Id")""", r => r.GetGuid(0)));

        await ExecuteAsync(database, $"""DELETE FROM "Notifications" WHERE "Id" = '{N1}'""");
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT count(*) FROM "NotificationAudiences" """));
        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT count(*) FROM "NotificationReads" """));
    }

    [Fact]
    public async Task Down_DropsTheFourTables_AndLeavesThePreviousSchemaIntact()
    {
        await using var database = await CreateAtAsync(postgres);
        await MigrateToAsync(database, This);
        await ExecuteAsync(database, Insert(N1));

        await using (var db = database.CreateDbContext())
        {
            await Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db).MigrateAsync(Previous);
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, """SELECT count(*) FROM information_schema.tables WHERE table_name LIKE 'Notification%'"""));
        Assert.Equal(1L, await ScalarAsync<long>(database, """SELECT count(*) FROM information_schema.tables WHERE table_name = 'ConsignmentSendBacks'"""));
    }
}
