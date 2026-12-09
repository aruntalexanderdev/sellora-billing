using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Ai;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Ai;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Ai;

/// <summary>AI assist on real PostgreSQL: atomic cap reservation, UTC month row, the one-default partial index, the Data Protection key ring and the xmin concurrency token.</summary>
[Collection(PostgresCollection.Name)]
public class AiPostgresTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static Guid Company => TestCompany.DefaultId;

    private static AiConnectionService ConnectionService(SelloraDbContext db, ISecretProtector? protector = null) => new(
        db, protector ?? new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()), new ScriptedClientFactory(new ScriptedChatClient()),
        new AiEndpointGuard(new FixedOptions<AiOptions>(new AiOptions())), new FixedOptions<AiOptions>(new AiOptions()), new AiKeyRingInfo(false), new FixedClock(Now));

    private static UpsertAiConnectionInput Input(string name = "Primary", bool isDefault = true, string? key = "sk-test-0123456789", uint? version = null,
        AiProviderType type = AiProviderType.OpenAi) => new(name, type, AiCapability.Text, null, "gpt-test", key, 15, 4, true, isDefault, version);

    private static AiProviderConnection Row(string name, bool enabled = true, bool isDefault = true, AiCapability capability = AiCapability.Text) => new()
    {
        Id = Guid.NewGuid(), Name = name, ProviderType = AiProviderType.OpenAi, Capability = capability, ModelName = "m", ApiKeyProtected = "x",
        IsEnabled = enabled, IsDefault = isDefault,
    };

    /// <summary>PlatformAuditEvents.ActorUserId is a foreign key: the platform admin who saves a connection is a real user.</summary>
    private static async Task<Guid> ActorAsync(TestDatabase database)
    {
        await using var db = database.CreateDbContext();
        var id = Guid.NewGuid();
        db.Users.Add(new User { Id = id, FirstName = "Platform", LastName = "Admin", Username = "pa" + id.ToString("N")[..8], Email = id.ToString("N")[..8] + "@example.test", PasswordHash = "x" });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<int> ScalarAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    // ---- AiUsageMeter: cap reservation ----

    [Theory]
    [InlineData(5, 25)]
    [InlineData(1, 12)]
    [InlineData(10, 10)]
    public async Task TryReserve_ParallelRequestsAgainstARequestCap_ExactlyCapSucceed(int cap, int parallel)
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var clock = new FixedClock(Now);
        var start = new TaskCompletionSource();

        var tasks = Enumerable.Range(0, parallel).Select(async _ =>
        {
            await using var db = database.CreateDbContext();
            await start.Task;
            return await new AiUsageMeter(db, clock).TryReserveAsync(Company, cap, null, default);
        }).ToList();
        start.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(Math.Min(cap, parallel), results.Count(r => r));
        await using var read = database.CreateDbContext();
        Assert.Equal(Math.Min(cap, parallel), (await read.AiUsageCounters.SingleAsync()).Requests);
    }

    [Fact]
    public async Task TryReserve_ParallelRequestsOnAnExistingRow_ExactlyTheRemainingCapSucceed()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var clock = new FixedClock(Now);
        await using (var seed = database.CreateDbContext())
        {
            for (var i = 0; i < 3; i++) Assert.True(await new AiUsageMeter(seed, clock).TryReserveAsync(Company, 8, null, default));
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            await using var db = database.CreateDbContext();
            return await new AiUsageMeter(db, clock).TryReserveAsync(Company, 8, null, default);
        }));

        Assert.Equal(5, results.Count(r => r));
        await using var read = database.CreateDbContext();
        Assert.Equal(8, (await read.AiUsageCounters.SingleAsync()).Requests);
    }

    [Fact]
    public async Task TryReserve_TokenCapReached_IsRefusedEvenWhenTheRequestCapIsFree()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var clock = new FixedClock(Now);
        await using var db = database.CreateDbContext();
        var meter = new AiUsageMeter(db, clock);
        Assert.True(await meter.TryReserveAsync(Company, 100, 1000, default));
        await meter.AddResultAsync(Company, 600, 400, failed: false, default);   // tokens now 1000 = the soft cap

        Assert.False(await meter.TryReserveAsync(Company, 100, 1000, default));
        Assert.True(await meter.TryReserveAsync(Company, 100, 1001, default));   // raising the cap reopens it
    }

    [Fact]
    public async Task TryReserve_NoCaps_NeverRefuses()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var clock = new FixedClock(Now);

        var results = await Task.WhenAll(Enumerable.Range(0, 15).Select(async _ =>
        {
            await using var db = database.CreateDbContext();
            return await new AiUsageMeter(db, clock).TryReserveAsync(Company, null, null, default);
        }));

        Assert.All(results, Assert.True);
        Assert.Equal(15, await ScalarAsync(database, """SELECT "Requests" FROM "AiUsageCounters" """));
    }

    [Fact]
    public async Task Release_GivesAReservationBackAndNeverGoesBelowZero()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        var meter = new AiUsageMeter(db, new FixedClock(Now));
        await meter.TryReserveAsync(Company, 5, null, default);

        await meter.ReleaseAsync(Company, default);
        await meter.ReleaseAsync(Company, default);

        Assert.Equal(0, await ScalarAsync(database, """SELECT "Requests" FROM "AiUsageCounters" """));
    }

    [Fact]
    public async Task AddResult_FailedCall_CountsOneFailureAndTokens_NeverMoreFailuresThanRequests()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        var meter = new AiUsageMeter(db, new FixedClock(Now));
        await meter.TryReserveAsync(Company, null, null, default);

        await meter.AddResultAsync(Company, 10, 0, failed: true, default);
        await meter.AddResultAsync(Company, 0, 0, failed: true, default);   // would exceed Requests: capped by the CHECK-safe LEAST()

        Assert.Equal(1, await ScalarAsync(database, """SELECT "FailedRequests" FROM "AiUsageCounters" """));
        Assert.Equal(10, await ScalarAsync(database, """SELECT "InputTokens" FROM "AiUsageCounters" """));
    }

    // ---- UTC month ----

    [Theory]
    [InlineData("2026-12-31T23:59:59+00:00", "2026-12-01")]
    [InlineData("2027-01-01T00:00:00+00:00", "2027-01-01")]
    [InlineData("2027-01-01T03:00:00+05:30", "2026-12-01")]   // 21:30 UTC on 31 Dec: still December (month is UTC, not the owner's IST)
    [InlineData("2026-12-01T00:00:00+00:00", "2026-12-01")]
    public async Task TryReserve_UsesTheUtcMonthAsTheFirstDayRow(string at, string expectedMonth)
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();

        await new AiUsageMeter(db, new FixedClock(DateTimeOffset.Parse(at))).TryReserveAsync(Company, null, null, default);

        await using var read = database.CreateDbContext();
        Assert.Equal(DateOnly.Parse(expectedMonth), (await read.AiUsageCounters.SingleAsync()).PeriodMonth);
    }

    [Fact]
    public async Task TryReserve_NewMonth_StartsAFreshRowAndTheOldMonthIsKept()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        Assert.True(await new AiUsageMeter(db, new FixedClock(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero))).TryReserveAsync(Company, 1, null, default));
        Assert.False(await new AiUsageMeter(db, new FixedClock(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero))).TryReserveAsync(Company, 1, null, default));

        Assert.True(await new AiUsageMeter(db, new FixedClock(new DateTimeOffset(2027, 1, 1, 0, 0, 1, TimeSpan.Zero))).TryReserveAsync(Company, 1, null, default));

        Assert.Equal(2, await ScalarAsync(database, """SELECT count(*) FROM "AiUsageCounters" """));
    }

    [Fact]
    public async Task GetMonth_ReadsOnlyTheCurrentUtcMonthRow()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        await new AiUsageMeter(db, new FixedClock(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero))).TryReserveAsync(Company, null, null, default);
        var december = new AiUsageMeter(db, new FixedClock(Now));
        await december.TryReserveAsync(Company, null, null, default);
        await december.TryReserveAsync(Company, null, null, default);

        Assert.Equal((2, 0L), await december.GetMonthAsync(Company, default));
    }

    [Fact]
    public async Task UsageCounter_FirstOfMonthCheck_RejectsAMidMonthRow()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        db.AiUsageCounters.Add(new AiUsageCounter { CompanyId = Company, PeriodMonth = new DateOnly(2026, 12, 9), Requests = 1 });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Equal("23514", ((PostgresException)ex.InnerException!).SqlState);
    }

    // ---- partial unique index: one enabled default per capability ----

    [Fact]
    public async Task SecondEnabledDefaultForTheSameCapability_ViolatesThePartialUniqueIndex()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        db.AiProviderConnections.Add(Row("One"));
        await db.SaveChangesAsync();
        db.AiProviderConnections.Add(Row("Two"));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal("23505", pg.SqlState);
        Assert.Equal("IX_AiProviderConnections_Default_Capability", pg.ConstraintName);
    }

    [Fact]
    public async Task DefaultIndex_IgnoresNonDefaultRowsAndOtherCapabilities()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();

        db.AiProviderConnections.AddRange(
            Row("Default text"), Row("Spare 1", isDefault: false), Row("Spare 2", isDefault: false), Row("Disabled", enabled: false, isDefault: false),
            Row("Default speech", capability: AiCapability.Speech));
        await db.SaveChangesAsync();

        Assert.Equal(5, await db.AiProviderConnections.CountAsync());
    }

    [Fact]
    public async Task DefaultThatIsNotEnabled_ViolatesTheCheckConstraint()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        db.AiProviderConnections.Add(Row("Bad", enabled: false, isDefault: true));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Equal("23514", ((PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task ConnectionService_NewDefault_ClearsTheOldOneFirstSoTheIndexIsNeverViolated()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        await using (var db = database.CreateDbContext()) await ConnectionService(db).CreateAsync(Input("First"), actor, null);

        await using (var db = database.CreateDbContext()) await ConnectionService(db).CreateAsync(Input("Second"), actor, null);

        Assert.Equal(1, await ScalarAsync(database, """SELECT count(*) FROM "AiProviderConnections" WHERE "IsDefault" AND "IsEnabled" """));
        Assert.Equal("Second", await ScalarTextAsync(database, """SELECT "Name" FROM "AiProviderConnections" WHERE "IsDefault" """));
    }

    [Fact]
    public async Task ConnectionService_ParallelNewDefaults_LeaveExactlyOneDefault()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        var outcomes = new ConcurrentBag<Exception?>();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
        {
            await using var db = database.CreateDbContext();
            try { await ConnectionService(db).CreateAsync(Input("C" + i), actor, null); outcomes.Add(null); }
            catch (Exception ex) { outcomes.Add(ex); }
        }));

        Assert.Equal(1, await ScalarAsync(database, """SELECT count(*) FROM "AiProviderConnections" WHERE "IsDefault" AND "IsEnabled" """));
        // a loser may be refused by the index (23505, surfaced as DbUpdateException), never anything else (a stale clear is a DbUpdateConcurrencyException = 409)
        Assert.All(outcomes.OfType<Exception>(), ex => Assert.IsAssignableFrom<DbUpdateException>(ex));
    }

    private static async Task<string> ScalarTextAsync(TestDatabase database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    // ---- DataProtectionKeys round-trip ----

    private static ServiceProvider KeyRingProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ICompanyContext>(CompanyContext.None);   // the key manager runs in its own scope with no company (DataProtectionKeys is not company-owned)
        services.AddSingleton<IBranchContext>(TestCompany.Branch);
        services.AddDbContext<SelloraDbContext>(o => o.UseNpgsql(connectionString));
        services.AddDataProtection().SetApplicationName("Sellora").PersistKeysToDbContext<SelloraDbContext>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task KeyRing_ProtectedKey_CanBeReadByANewProviderOnTheSameDatabase()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        string payload;
        await using (var first = KeyRingProvider(database.ConnectionString))
        {
            payload = new DataProtectionSecretProtector(first.GetRequiredService<IDataProtectionProvider>()).Protect("sk-roundtrip-SECRET-4242");
        }
        Assert.True(await ScalarAsync(database, """SELECT count(*) FROM "DataProtectionKeys" """) >= 1);
        Assert.DoesNotContain("SECRET", payload);

        await using var second = KeyRingProvider(database.ConnectionString);   // "another instance" / a restart: nothing shared but the database
        var ok = new DataProtectionSecretProtector(second.GetRequiredService<IDataProtectionProvider>()).TryUnprotect(payload, out var plain);

        Assert.True(ok);
        Assert.Equal("sk-roundtrip-SECRET-4242", plain);
    }

    [Fact]
    public async Task KeyRing_DifferentDatabase_CannotReadThePayload()
    {
        await using var one = await postgres.CreateDatabaseAsync();
        await using var two = await postgres.CreateDatabaseAsync();
        string payload;
        await using (var a = KeyRingProvider(one.ConnectionString))
            payload = new DataProtectionSecretProtector(a.GetRequiredService<IDataProtectionProvider>()).Protect("sk-abcdefgh");

        await using var b = KeyRingProvider(two.ConnectionString);

        Assert.False(new DataProtectionSecretProtector(b.GetRequiredService<IDataProtectionProvider>()).TryUnprotect(payload, out _));
    }

    [Fact]
    public async Task KeyRing_ConnectionKeyStoredThroughTheService_SurvivesAProviderRestart()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        Guid id;
        await using (var a = KeyRingProvider(database.ConnectionString))
        {
            await using var db = database.CreateDbContext();
            id = (await ConnectionService(db, new DataProtectionSecretProtector(a.GetRequiredService<IDataProtectionProvider>()))
                .CreateAsync(Input(key: "sk-persisted-KEY-7777"), actor, null)).Id;
        }

        await using var b = KeyRingProvider(database.ConnectionString);
        await using var read = database.CreateDbContext();
        var stored = await read.AiProviderConnections.AsNoTracking().SingleAsync(c => c.Id == id);

        Assert.True(new DataProtectionSecretProtector(b.GetRequiredService<IDataProtectionProvider>()).TryUnprotect(stored.ApiKeyProtected!, out var plain));
        Assert.Equal("sk-persisted-KEY-7777", plain);
        Assert.Equal("7777", stored.ApiKeyHint);
    }

    // ---- xmin optimistic concurrency ----

    [Fact]
    public async Task Version_StaleWrite_ThrowsDbUpdateConcurrencyException()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        Guid id;
        await using (var seed = database.CreateDbContext())
        {
            var row = Row("Primary");
            seed.AiProviderConnections.Add(row);
            await seed.SaveChangesAsync();
            id = row.Id;
        }
        await using var a = database.CreateDbContext();
        await using var b = database.CreateDbContext();
        var first = await a.AiProviderConnections.SingleAsync(c => c.Id == id);
        var second = await b.AiProviderConnections.SingleAsync(c => c.Id == id);
        Assert.Equal(first.Version, second.Version);
        Assert.NotEqual(0u, first.Version);

        first.ModelName = "gpt-a";
        await a.SaveChangesAsync();
        second.ModelName = "gpt-b";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
        Assert.NotEqual(first.Version, second.Version);   // and the winner's save did move xmin
    }

    [Fact]
    public async Task ConnectionService_UpdateWithAStaleVersion_ThrowsDbUpdateConcurrencyExceptionAndKeepsTheWinner()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        AiProviderConnection created;
        await using (var db = database.CreateDbContext()) created = await ConnectionService(db).CreateAsync(Input(), actor, null);
        var stale = created.Version;
        Assert.NotEqual(0u, stale);
        await using (var db = database.CreateDbContext())
        {
            var updated = await ConnectionService(db).UpdateAsync(created.Id, Input(name: "Winner", key: null, version: stale), actor, null);
            Assert.NotEqual(stale, updated!.Version);
        }

        await using var loser = database.CreateDbContext();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            ConnectionService(loser).UpdateAsync(created.Id, Input(name: "Loser", key: null, version: stale), actor, null));

        Assert.Equal("Winner", await ScalarTextAsync(database, """SELECT "Name" FROM "AiProviderConnections" """));
    }

    [Fact]
    public async Task ConnectionService_UpdateWithTheCurrentVersion_Succeeds()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        AiProviderConnection created;
        await using (var db = database.CreateDbContext()) created = await ConnectionService(db).CreateAsync(Input(), actor, null);

        await using var next = database.CreateDbContext();
        var updated = await ConnectionService(next).UpdateAsync(created.Id, Input(name: "Renamed", key: null, version: created.Version), actor, null);

        Assert.Equal("Renamed", updated!.Name);
    }

    [Fact]
    public async Task Version_AnyWriteMovesIt_SoARecordedProviderErrorMakesAnOpenEditStale()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var actor = await ActorAsync(database);
        AiProviderConnection created;
        await using (var db = database.CreateDbContext()) created = await ConnectionService(db).CreateAsync(Input(), actor, null);
        await using (var db = database.CreateDbContext())
        {
            var row = await db.AiProviderConnections.SingleAsync();
            row.LastError = "HTTP 429: quota";   // what AiAssistService.RecordLastErrorAsync writes
            await db.SaveChangesAsync();
        }

        await using var editor = database.CreateDbContext();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            ConnectionService(editor).UpdateAsync(created.Id, Input(name: "Edit", key: null, version: created.Version), actor, null));
    }

    [Fact]
    public async Task CompanyAiSettings_StaleVersion_ThrowsDbUpdateConcurrencyException()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using (var seed = database.CreateDbContext())
        {
            seed.CompanyAiSettings.Add(new CompanyAiSettings { Id = Guid.NewGuid(), CompanyId = Company });
            await seed.SaveChangesAsync();
        }
        await using var a = database.CreateDbContext();
        await using var b = database.CreateDbContext();
        var first = await a.CompanyAiSettings.SingleAsync();
        var second = await b.CompanyAiSettings.SingleAsync();
        first.MonthlyRequestCap = 10;
        await a.SaveChangesAsync();
        second.MonthlyRequestCap = 20;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => b.SaveChangesAsync());
    }

    [Fact]
    public async Task CompanyAiSettings_EnabledWithoutStamp_ViolatesTheCheckConstraint()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        await using var db = database.CreateDbContext();
        db.CompanyAiSettings.Add(new CompanyAiSettings { Id = Guid.NewGuid(), CompanyId = Company, IsEnabled = true });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Equal("23514", ((PostgresException)ex.InnerException!).SqlState);
    }
}
