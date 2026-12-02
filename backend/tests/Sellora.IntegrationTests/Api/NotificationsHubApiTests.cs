using System.Net;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Sellora.Api.Notifications;
using Sellora.Domain.Entities;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// Notifications N2 end to end (AC29 to AC33): the real API on PostgreSQL with a SignalR client over the TestServer. The hub requires a token, a connection joins
/// only its own company's group (company from the validated token, never client input), a committed notification yields exactly one argument-less
/// <c>refresh</c> per coalescing window to that company's clients and nothing to another company's. Long polling is used because it runs over the TestServer
/// handler without a WebSocket upgrade.
/// </summary>
[Collection(PostgresCollection.Name)]
public class NotificationsHubApiTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    private sealed class Probe(HubConnection connection) : IAsyncDisposable
    {
        private int _refreshes;
        private int _closed;
        public HubConnection Connection { get; } = connection;
        public int Refreshes => Volatile.Read(ref _refreshes);
        public bool Closed => Volatile.Read(ref _closed) != 0;
        public void Hook()
        {
            // A zero-parameter handler: if the server ever sent an argument the client could not bind it and would close the connection (checked via Closed).
            Connection.On(NotificationsHub.RefreshMethod, () => Interlocked.Increment(ref _refreshes));
            Connection.Closed += _ => { Interlocked.Exchange(ref _closed, 1); return Task.CompletedTask; };
        }
        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }

    private static HubConnection Build(ApiHost host, string? token) => new HubConnectionBuilder()
        .WithUrl(new Uri(host.Factory.Server.BaseAddress, NotificationsHub.Route), o =>
        {
            o.HttpMessageHandlerFactory = _ => host.Factory.Server.CreateHandler();
            o.Transports = HttpTransportType.LongPolling;
            if (token is not null) o.AccessTokenProvider = () => Task.FromResult<string?>(token);
        })
        .Build();

    private static async Task<Probe> ConnectAsync(ApiHost host, string token)
    {
        var probe = new Probe(Build(host, token));
        probe.Hook();
        using var cts = new CancellationTokenSource(Generous);
        await probe.Connection.StartAsync(cts.Token);
        return probe;
    }

    private static async Task PublishAsync(ApiHost host, Guid companyId, int saves = 1)
    {
        using var scope = host.Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<CompanyContext>().Set(companyId);
        var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
        for (var i = 0; i < saves; i++)
        {
            db.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Type = "test.event", Category = "Stock", Kind = "Info", Priority = "Info", Payload = "{}",
            });
            await db.SaveChangesAsync();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(50);
    }

    [Fact]
    public async Task Connect_WithoutAToken_IsRefusedWith401()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var connection = Build(world.Host, token: null);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
    }

    [Fact]
    public async Task Connect_WithAnInvalidToken_IsRefusedWith401()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var connection = Build(world.Host, token: "not-a-jwt");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }

    [Fact]
    public async Task Connect_WithAValidToken_Connects()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var a = await ConnectAsync(world.Host, world.TokenA);

        Assert.Equal(HubConnectionState.Connected, a.Connection.State);
    }

    [Fact]
    public async Task AccessToken_InTheQueryString_IsRefusedOnRest()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        using var client = world.Host.NewClient();

        var response = await client.GetAsync($"/api/v1/notifications/unread-count?access_token={world.TokenA}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CommittedNotification_DeliversExactlyOneArgumentlessRefresh_ToThatCompanyOnly()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var a = await ConnectAsync(world.Host, world.TokenA);
        await using var b = await ConnectAsync(world.Host, world.TokenB);

        await PublishAsync(world.Host, world.CompanyA);
        await WaitForAsync(() => a.Refreshes > 0, Generous);
        await Task.Delay(Window + TimeSpan.FromSeconds(1.5)); // a second window: nothing more may arrive

        Assert.Equal(1, a.Refreshes);
        Assert.Equal(0, b.Refreshes);
        Assert.False(a.Closed); // a refresh carrying arguments would not bind to the zero-parameter handler and would close the connection
        Assert.Equal(HubConnectionState.Connected, a.Connection.State);
    }

    [Fact]
    public async Task ManyCommitsInOneWindow_AreCoalescedIntoOneRefresh()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var a = await ConnectAsync(world.Host, world.TokenA);

        await PublishAsync(world.Host, world.CompanyA, saves: 5);
        await WaitForAsync(() => a.Refreshes > 0, Generous);
        await Task.Delay(Window + TimeSpan.FromSeconds(1.5));

        Assert.Equal(1, a.Refreshes);
    }

    [Fact]
    public async Task CommittedNotificationOfCompanyB_IsNotDeliveredToCompanyA_AndIsDeliveredToB()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var a = await ConnectAsync(world.Host, world.TokenA);
        await using var b = await ConnectAsync(world.Host, world.TokenB);

        await PublishAsync(world.Host, world.CompanyB);
        await WaitForAsync(() => b.Refreshes > 0, Generous);
        await Task.Delay(Window + TimeSpan.FromSeconds(1.5));

        Assert.Equal(1, b.Refreshes);
        Assert.Equal(0, a.Refreshes);
    }

    [Fact]
    public async Task SaveWithoutNotificationRows_DeliversNothing()
    {
        await using var world = await HubWorld.BuildAsync(postgres);
        await using var a = await ConnectAsync(world.Host, world.TokenA);

        using (var scope = world.Host.Factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<CompanyContext>().Set(world.CompanyA);
            var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
            db.Branches.Add(Sellora.IntegrationTests.TestData.BranchBuilder.Extra("HUB1", companyId: world.CompanyA));
            await db.SaveChangesAsync();
        }
        await Task.Delay(Window + TimeSpan.FromSeconds(1.5));

        Assert.Equal(0, a.Refreshes);
    }

    /// <summary>Two companies on the shared isolation world (A = seeded default company admin, B = its own owner), each with a bearer token for the hub.</summary>
    private sealed class HubWorld : IAsyncDisposable
    {
        public required ApiHost Host { get; init; }
        public required Guid CompanyA { get; init; }
        public required Guid CompanyB { get; init; }
        public required string TokenA { get; init; }
        public required string TokenB { get; init; }

        public static async Task<HubWorld> BuildAsync(PostgresFixture postgres)
        {
            var w = await IsolationWorld.BuildAsync(postgres);
            return new HubWorld { Host = w.Host, CompanyA = w.A.Company, CompanyB = w.B.Company, TokenA = w.A.Token, TokenB = w.B.Token };
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }
}
