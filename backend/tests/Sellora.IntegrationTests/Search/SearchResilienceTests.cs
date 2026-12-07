using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sellora.Api.Contracts;
using Sellora.Api.Search;
using Sellora.Infrastructure.Data;
using Sellora.IntegrationTests.Api;
using Sellora.IntegrationTests.Infrastructure;

namespace Sellora.IntegrationTests.Search;

/// <summary>
/// GS-D21 on PostgreSQL: a provider whose query is cancelled by the per-provider timeout (a test-only provider running <c>pg_sleep</c>) must not poison the shared
/// request DbContext / connection: the next real provider on the same request still answers, and the response is <c>Partial</c> with the slow group <c>Failed</c>.
/// </summary>
[Collection(PostgresCollection.Name)]
public class SearchResilienceTests(PostgresFixture postgres)
{
    private const string Marker = "Zqresil";

    /// <summary>Stands in for the invoices provider (same type, first in response order) and sleeps far longer than the provider timeout.</summary>
    private sealed class SleepingInvoiceProvider(SelloraDbContext db) : ISearchProvider
    {
        public string Type => SearchTypes.Invoices;
        public IReadOnlyList<string> RequiredPermissions { get; } = ["Sales.View"];
        public SearchPermissionScope PermissionScope => SearchPermissionScope.BranchScoped;

        public async Task<SearchGroup> SearchAsync(SearchQuery query, SearchScope scope, CancellationToken ct)
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_sleep(30)", ct);
            return SearchGroup.Empty;
        }
    }

    [Fact]
    public async Task ACancelledProvider_DoesNotBreakTheNextProviderOnTheSameRequest_ResponseIsPartial()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var host = await SearchHost.StartAsync(database,
            new Dictionary<string, string> { ["Search:ProviderTimeoutMs"] = "300" },
            services =>
            {
                foreach (var d in services.Where(d => d.ServiceType == typeof(ISearchProvider) && d.ImplementationType == typeof(InvoiceSearchProvider)).ToList()) services.Remove(d);
                services.AddScoped<ISearchProvider, SleepingInvoiceProvider>();
            });
        (await host.Client.PostAsJsonAsync("/api/v1/customers", new UpsertCustomerRequest(Marker + " Customer", null, null), ApiHost.Json)).EnsureSuccessStatusCode();

        var (body, elapsed, status) = await host.SearchAsync(Marker, "invoices,customers");

        Assert.Equal(200, status);
        Assert.True(body.GetProperty("partial").GetBoolean());
        var groups = body.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("type").GetString()!);
        Assert.True(groups[SearchTypes.Invoices].GetProperty("failed").GetBoolean());
        Assert.False(groups[SearchTypes.Customers].GetProperty("failed").GetBoolean());
        Assert.Equal(1, groups[SearchTypes.Customers].GetProperty("items").GetArrayLength());
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"The slow provider was not cut off ({elapsed}).");

        // The connection pool is healthy afterwards too.
        var (again, _, againStatus) = await host.SearchAsync(Marker, "customers");
        Assert.Equal(200, againStatus);
        Assert.False(again.GetProperty("partial").GetBoolean());
    }
}
