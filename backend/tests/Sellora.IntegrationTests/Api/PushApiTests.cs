using System.Net;
using Microsoft.EntityFrameworkCore;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// Notifications N5 push endpoints over the real pipeline on PostgreSQL (spec "API contract"): signed-in only, vapid key 404 without Push:* settings,
/// PUT upsert (204, one row per endpoint) with 400 field mapping (endpoint / p256dh / auth), DELETE own row only (204, unknown endpoint changes nothing).
/// No real push service is ever called: the test host has no VAPID keys, so the sender is disabled.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PushApiTests(PostgresFixture postgres)
{
    private const string Route = "/api/v1/push";

    private Task<BranchApiWorld> WorldAsync() => BranchApiWorld.GetAsync(postgres);

    private static object Body(string endpoint, string? p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM", string? auth = "tBHItJI5svbpez7KI4CCXg")
        => new { endpoint, p256dh, auth, userAgent = "xunit" };

    private async Task<int> CountAsync(BranchApiWorld w, string endpoint)
    {
        await using var db = w.Host.Database.CreateDbContext(TestData.TestCompany.DefaultId);
        return await db.PushSubscriptions.CountAsync(p => p.Endpoint == endpoint);
    }

    [Theory]
    [InlineData("GET", "/vapid-public-key")]
    [InlineData("PUT", "/subscriptions")]
    [InlineData("DELETE", "/subscriptions?endpoint=https://fcm.googleapis.com/x")]
    public async Task WithoutAToken_Is401(string method, string suffix)
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(new HttpMethod(method), Route + suffix, client: w.Host.NewClient());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task VapidPublicKey_WithoutPushSettings_Is404()
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(HttpMethod.Get, Route + "/vapid-public-key");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Put_ThenPutAgain_IsNoContent_AndKeepsOneRow_ThenDeleteRemovesIt()
    {
        var w = await WorldAsync();
        var endpoint = $"https://fcm.googleapis.com/{Guid.NewGuid():N}";

        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(endpoint))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(endpoint))).StatusCode);
        Assert.Equal(1, await CountAsync(w, endpoint));

        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Delete, $"{Route}/subscriptions?endpoint={Uri.EscapeDataString(endpoint)}")).StatusCode);
        Assert.Equal(0, await CountAsync(w, endpoint));
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/x", "endpoint")]
    [InlineData("not a url", "endpoint")]
    [InlineData("", "endpoint")]
    public async Task Put_BadEndpoint_Is400OnTheEndpointField(string endpoint, string field)
    {
        var w = await WorldAsync();
        var response = await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(endpoint));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await BranchApiWorld.ErrorFieldsAsync(response));
    }

    [Fact]
    public async Task Put_MissingOrOversizedKeys_Is400OnThatField()
    {
        var w = await WorldAsync();
        var endpoint = $"https://fcm.googleapis.com/{Guid.NewGuid():N}";

        var noKey = await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(endpoint, p256dh: null));
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Contains("p256dh", await BranchApiWorld.ErrorFieldsAsync(noKey));

        var longAuth = await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(endpoint, auth: new string('a', 101)));
        Assert.Equal(HttpStatusCode.BadRequest, longAuth.StatusCode);
        Assert.Contains("auth", await BranchApiWorld.ErrorFieldsAsync(longAuth));

        Assert.Equal(0, await CountAsync(w, endpoint));
    }

    [Fact]
    public async Task Delete_UnknownEndpoint_IsNoContent_AndChangesNothing_AndMissingEndpointIs400()
    {
        var w = await WorldAsync();
        var kept = $"https://fcm.googleapis.com/{Guid.NewGuid():N}";
        await w.SendAsync(HttpMethod.Put, Route + "/subscriptions", Body(kept));

        var unknown = await w.SendAsync(HttpMethod.Delete, $"{Route}/subscriptions?endpoint={Uri.EscapeDataString("https://fcm.googleapis.com/unknown")}");
        Assert.Equal(HttpStatusCode.NoContent, unknown.StatusCode);
        Assert.Equal(1, await CountAsync(w, kept));

        var missing = await w.SendAsync(HttpMethod.Delete, Route + "/subscriptions");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("endpoint", await BranchApiWorld.ErrorFieldsAsync(missing));
    }
}
