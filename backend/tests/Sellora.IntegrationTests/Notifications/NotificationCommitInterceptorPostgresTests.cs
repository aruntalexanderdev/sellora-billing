using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.IntegrationTests.Infrastructure;
using Sellora.IntegrationTests.TestData;

namespace Sellora.IntegrationTests.Notifications;

/// <summary>
/// Notifications N2 (AC29, AC31): the commit interceptor against real PostgreSQL transactions, which InMemory cannot provide. A signal is raised only after the
/// notification rows are committed, once per company however many saves the transaction made; a rollback or a failed save signals nothing; a save without
/// Notification rows signals nothing. The interceptor is wired into the context directly, exactly as AddInfrastructure does (one instance per context).
/// </summary>
[Collection(PostgresCollection.Name)]
public class NotificationCommitInterceptorPostgresTests(PostgresFixture postgres)
{
    private sealed class RecordingSignal : INotificationSignal
    {
        public List<Guid> Signals { get; } = [];
        public void Signal(Guid companyId) => Signals.Add(companyId);
    }

    private static SelloraDbContext NewDb(TestDatabase database, INotificationSignal signal, Guid? companyId = null)
    {
        var interceptor = new NotificationCommitInterceptor(signal, NullLogger<NotificationCommitInterceptor>.Instance);
        var options = new DbContextOptionsBuilder<SelloraDbContext>().UseNpgsql(database.ConnectionString).AddInterceptors(interceptor).Options;
        return new SelloraDbContext(options, TestCompany.For(companyId ?? TestCompany.DefaultId), TestCompany.Branch);
    }

    private static Notification NewNotification(Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), CompanyId = TestCompany.DefaultId, Type = "test.event", Category = "Stock", Kind = "Info", Priority = "Info", Payload = "{}",
    };

    [Fact]
    public async Task SaveChanges_WithNotificationRowAndNoTransaction_SignalsTheCompanyOnce()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        await using var db = NewDb(database, signal);

        db.Notifications.Add(NewNotification());
        await db.SaveChangesAsync();

        Assert.Equal([TestCompany.DefaultId], signal.Signals);
    }

    [Fact]
    public async Task SaveChanges_InsideTransaction_SignalsNothingUntilCommit_ThenOnceForSeveralSaves()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        await using var db = NewDb(database, signal);

        await using var tx = await db.Database.BeginTransactionAsync();
        db.Notifications.Add(NewNotification());
        await db.SaveChangesAsync();
        db.Notifications.Add(NewNotification());
        await db.SaveChangesAsync();
        Assert.Empty(signal.Signals);

        await tx.CommitAsync();

        Assert.Equal([TestCompany.DefaultId], signal.Signals);
        await using var check = database.CreateDbContext();
        Assert.Equal(2, await check.Notifications.CountAsync());
    }

    [Fact]
    public async Task SaveChanges_InsideTransactionThatRollsBack_SignalsNothing_AndNothingIsPersisted()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        await using var db = NewDb(database, signal);

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Notifications.Add(NewNotification());
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }

        Assert.Empty(signal.Signals);
        await using var check = database.CreateDbContext();
        Assert.Equal(0, await check.Notifications.CountAsync());
    }

    [Fact]
    public async Task SaveChanges_AfterARollback_DoesNotLeakStagedCompaniesIntoALaterSave()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        await using var db = NewDb(database, signal);

        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Notifications.Add(NewNotification());
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        db.Branches.Add(BranchBuilder.Extra("NRB1"));
        await db.SaveChangesAsync();

        Assert.Empty(signal.Signals);
    }

    [Fact]
    public async Task SaveChanges_WithoutNotificationRows_SignalsNothing_InAndOutOfATransaction()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        await using var db = NewDb(database, signal);

        db.Branches.Add(BranchBuilder.Extra("NIB1"));
        await db.SaveChangesAsync();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Branches.Add(BranchBuilder.Extra("NIB2"));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        Assert.Empty(signal.Signals);
    }

    [Fact]
    public async Task SaveChanges_ThatFailsOnTheDatabase_SignalsNothing()
    {
        await using var database = await postgres.CreateDatabaseAsync();
        var signal = new RecordingSignal();
        var id = Guid.NewGuid();
        await using (var seed = database.CreateDbContext())
        {
            seed.Notifications.Add(NewNotification(id));
            await seed.SaveChangesAsync();
        }
        await using var db = NewDb(database, signal);

        db.Notifications.Add(NewNotification(id)); // duplicate primary key
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Empty(signal.Signals);
    }
}
