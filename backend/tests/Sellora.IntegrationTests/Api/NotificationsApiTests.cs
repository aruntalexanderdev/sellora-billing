using System.Net;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// Notifications N1 API contract over the real pipeline on PostgreSQL (spec "API contract"): authenticated-only, 400 field mapping for a bad tab / pageSize / batch,
/// 404 for an id the caller cannot see (by-id, read, target), invisible ids ignored in the batch, read-all with a future UpTo accepted (capped server-side), and the
/// empty bell / pending-actions shapes.
/// </summary>
[Collection(PostgresCollection.Name)]
public class NotificationsApiTests(PostgresFixture postgres)
{
    private const string Route = "/api/v1/notifications";

    private Task<BranchApiWorld> WorldAsync() => BranchApiWorld.GetAsync(postgres);

    [Theory]
    [InlineData("")]
    [InlineData("/unread-count")]
    [InlineData("/pending-actions")]
    public async Task Get_WithoutAToken_Is401(string suffix)
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(HttpMethod.Get, Route + suffix, client: w.Host.NewClient());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task List_BadTab_Is400OnTheTabField()
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(HttpMethod.Get, $"{Route}?tab=nope");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("tab", await BranchApiWorld.ErrorFieldsAsync(response));
    }

    [Theory]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=0")]
    public async Task List_PageSizeOutsideOneToOneHundred_Is400OnThePageSizeField(string query)
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(HttpMethod.Get, $"{Route}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("pagesize", await BranchApiWorld.ErrorFieldsAsync(response));
    }

    [Fact]
    public async Task List_PageSizeOneHundredAndEveryTab_Is200WithThePagedShape()
    {
        var w = await WorldAsync();
        foreach (var tab in new[] { "all", "action", "stock", "purchase", "masters", "announcements" })
        {
            var response = await w.SendAsync(HttpMethod.Get, $"{Route}?tab={tab}&page=1&pageSize=100");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await BranchApiWorld.JsonAsync(response);
            Assert.Equal(JsonKindArray, json.GetProperty("items").ValueKind);
            Assert.True(json.GetProperty("total").GetInt32() <= 1000);
        }
    }

    private static readonly System.Text.Json.JsonValueKind JsonKindArray = System.Text.Json.JsonValueKind.Array;

    [Fact]
    public async Task UnknownId_IsNotFound_ForGetReadAndTarget_AndTheBatchIgnoresIt()
    {
        var w = await WorldAsync();
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await w.SendAsync(HttpMethod.Get, $"{Route}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.SendAsync(HttpMethod.Get, $"{Route}/{id}/target")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.SendAsync(HttpMethod.Post, $"{Route}/{id}/read")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Post, $"{Route}/read", new { ids = new[] { id } })).StatusCode);
    }

    [Fact]
    public async Task MarkReadBatch_EmptyOrAboveTwoHundred_Is400OnIds()
    {
        var w = await WorldAsync();

        var empty = await w.SendAsync(HttpMethod.Post, $"{Route}/read", new { ids = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("ids", await BranchApiWorld.ErrorFieldsAsync(empty));

        var tooMany = await w.SendAsync(HttpMethod.Post, $"{Route}/read", new { ids = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("ids", await BranchApiWorld.ErrorFieldsAsync(tooMany));
    }

    [Fact]
    public async Task ReadAll_WithNoBodyOrAFutureUpTo_Is204_AndTheBellStaysReadable()
    {
        var w = await WorldAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Post, $"{Route}/read-all", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Post, $"{Route}/read-all", new { upTo = DateTimeOffset.UtcNow.AddDays(10) })).StatusCode);

        var counts = await BranchApiWorld.JsonAsync(await w.SendAsync(HttpMethod.Get, $"{Route}/unread-count"));
        Assert.True(counts.GetProperty("unread").GetInt32() <= 100);
        var pending = await BranchApiWorld.JsonAsync(await w.SendAsync(HttpMethod.Get, $"{Route}/pending-actions"));
        Assert.True(pending.GetProperty("total").GetInt32() >= 0);
        Assert.Equal(JsonKindArray, pending.GetProperty("groups").ValueKind);
    }
}
