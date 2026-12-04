using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Npgsql;
using Sellora.Api.Contracts;
using Sellora.Domain.Printing;
using Sellora.IntegrationTests.Infrastructure;
using static Sellora.IntegrationTests.Api.BranchApiWorld;

namespace Sellora.IntegrationTests.Api;

/// <summary>
/// print-documents P1 on real PostgreSQL (docs/features/print-documents.md): the <c>AddPrintDocuments</c> migration and its validation SQL, concurrent prints of one invoice
/// (copy numbers 1..N without gaps, PD-D22), and the print settings API permission (AC17) over HTTP.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PrintDocumentsApiTests(PostgresFixture postgres)
{
    private const string MigrationId = "20261204030606_AddPrintDocuments";

    private static string ValidationSql()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "backend", "src", "Sellora.Infrastructure", "Data", "Migrations", "Sql", MigrationId + ".validation.sql");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(MigrationId + ".validation.sql not found above " + AppContext.BaseDirectory);
    }

    private static async Task<Guid> SaleIdAsync(BranchApiWorld w)
    {
        var response = await w.SaleAsync(null);
        Check(response, "sale");
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task AddPrintDocuments_IsApplied_AndItsValidationSqlReturnsNoRowsOnSeededData()
    {
        var w = await CreateDedicatedAsync(postgres);
        await SaleIdAsync(w); // a snapshot-bearing invoice created by the new code
        await using var connection = new NpgsqlConnection(w.Host.Database.ConnectionString);
        await connection.OpenAsync();

        await using (var applied = new NpgsqlCommand("""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = @id""", connection))
        {
            applied.Parameters.AddWithValue("id", MigrationId);
            Assert.Equal(1L, (long)(await applied.ExecuteScalarAsync())!);
        }

        var statements = ValidationSql().Split('\n').Where(l => !l.TrimStart().StartsWith("--") && l.Trim().Length > 0).ToList();
        Assert.True(statements.Count >= 5, $"only {statements.Count} validation statements parsed");
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = 0;
            while (await reader.ReadAsync()) rows++;
            Assert.True(rows == 0, $"validation returned {rows} row(s): {sql}");
        }
    }

    [Fact]
    public async Task ConcurrentPrintsOfOneInvoice_GetCopyNumbersOneToN_WithoutGapsOrDuplicates()
    {
        const int prints = 5;
        var w = await CreateDedicatedAsync(postgres);
        var saleId = await SaleIdAsync(w);
        var body = new PrintRequest(PrintFormat.A4, null, false);

        var responses = await Task.WhenAll(Enumerable.Range(0, prints).Select(_ => w.SendAsync(HttpMethod.Post, $"/api/v1/print/sales-invoice/{saleId}", body)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var returned = new List<int>();
        foreach (var r in responses) returned.Add((await JsonAsync(r)).GetProperty("copyNo").GetInt32());
        Assert.Equal(Enumerable.Range(1, prints), returned.Order());

        var logs = await JsonAsync(await w.SendAsync(HttpMethod.Get, $"/api/v1/print/logs?docType=sales-invoice&documentId={saleId}"));
        Assert.Equal(Enumerable.Range(1, prints), logs.EnumerateArray().Select(l => l.GetProperty("copyNo").GetInt32()).Order());
    }

    [Fact]
    public async Task PrintSettingsApi_IsForbiddenWithoutThePermission_AndWorksWithIt()
    {
        var w = await CreateDedicatedAsync(postgres);
        var salesOnly = await w.Host.LimitedClientAsync(w.Admin, "Sales.View");
        var manager = await w.Host.LimitedClientAsync(w.Admin, "PrintSettings.Manage");

        Assert.Equal(HttpStatusCode.Forbidden, (await salesOnly.GetAsync("/api/v1/print-settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesOnly.GetAsync("/api/v1/print-settings/effective")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesOnly.PutAsJsonAsync("/api/v1/print-settings/company", Empty("x"), ApiHost.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesOnly.DeleteAsync($"/api/v1/print-settings/branches/{w.MainId}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync("/api/v1/print-settings/company", Empty("Footer from manager"), ApiHost.Json)).StatusCode);
        var effective = await JsonAsync(await manager.GetAsync($"/api/v1/print-settings/effective?branchId={w.MainId}"));
        Assert.Equal("Footer from manager", effective.GetProperty("footerText").GetString());
    }

    [Fact]
    public async Task PrintSettingsApi_InvalidFormatAndCopies_Are400WithTheFieldMapped_AndLogoRulesHold()
    {
        var w = await CreateDedicatedAsync(postgres);

        var format = await w.Admin.PutAsJsonAsync("/api/v1/print-settings/company", Empty(null, new PrintDocumentTypeSettingDto(PrintDocumentType.Purchase, PrintFormat.T80, null, null)), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, format.StatusCode);
        Assert.Contains("DefaultFormat", await ErrorFieldsAsync(format), StringComparer.OrdinalIgnoreCase);

        var copies = await w.Admin.PutAsJsonAsync("/api/v1/print-settings/company", Empty(null, new PrintDocumentTypeSettingDto(PrintDocumentType.SalesInvoice, null, 4, null)), ApiHost.Json);
        Assert.Equal(HttpStatusCode.BadRequest, copies.StatusCode);
        Assert.Contains("Copies", await ErrorFieldsAsync(copies), StringComparer.OrdinalIgnoreCase);

        var unknownBranch = await w.Admin.PutAsJsonAsync($"/api/v1/print-settings/branches/{Guid.NewGuid()}", Empty("x"), ApiHost.Json);
        Assert.Equal(HttpStatusCode.NotFound, unknownBranch.StatusCode);

        var notAnImage = await UploadAsync(w, System.Text.Encoding.ASCII.GetBytes("definitely not a png"));
        Assert.Equal(HttpStatusCode.BadRequest, notAnImage.StatusCode);
        Assert.Contains("Logo", await ErrorFieldsAsync(notAnImage), StringComparer.OrdinalIgnoreCase);

        var tooBig = await UploadAsync(w, Png(512 * 1024 + 1));
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        Assert.Contains("Logo", await ErrorFieldsAsync(tooBig), StringComparer.OrdinalIgnoreCase);

        Check(await UploadAsync(w, Png(1000)), "logo 1");
        Check(await UploadAsync(w, Png(2000)), "logo 2");
        await using var db = w.Host.Database.CreateDbContext(w.CompanyId);
        Assert.Equal(1, db.PrintLogos.Count()); // the replaced logo row is gone
    }

    private static PrintSettingsRequest Empty(string? footer, params PrintDocumentTypeSettingDto[] types) =>
        new(null, footer, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, types);

    private static byte[] Png(int length)
    {
        var bytes = new byte[length];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        return bytes;
    }

    private static async Task<HttpResponseMessage> UploadAsync(BranchApiWorld w, byte[] bytes)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "logo.png");
        return await w.Admin.PostAsync("/api/v1/print-settings/logo", form);
    }
}
