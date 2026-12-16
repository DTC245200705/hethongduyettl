using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Document.Api.Data;
using Document.Api.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Approval.IntegrationTests;

public sealed class DocumentWorkflowTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var databaseName = Guid.NewGuid().ToString("N");
        builder.Services.AddDbContext<DocumentDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));

        _app = builder.Build();
        var documents = _app.MapDocumentCrudEndpoints();
        documents.MapDocumentWorkflowEndpoints();

        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DocumentDbContext>().Database.EnsureCreatedAsync();
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Create_rejects_fields_that_exceed_storage_limits()
    {
        using var response = await _client.PostAsJsonAsync("/documents", new
        {
            title = new string('x', 251),
            content = "Valid content",
            createdBy = "creator",
            assignedApprover = "approver"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        Assert.True(body.RootElement.GetProperty("errors").TryGetProperty("title", out _));
    }

    [Fact]
    public async Task Workflow_requires_separate_creator_and_approver_and_valid_transitions()
    {
        using var invalidAssignment = await _client.PostAsJsonAsync("/documents", new
        {
            title = "Self assigned",
            content = "Approval must be independent.",
            createdBy = "alice",
            assignedApprover = "ALICE"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidAssignment.StatusCode);

        var id = await CreateDocumentAsync();

        using var wrongSubmitter = await _client.PostAsJsonAsync($"/documents/{id}/submit", new { actor = "bob" });
        Assert.Equal(HttpStatusCode.Forbidden, wrongSubmitter.StatusCode);

        using var submitted = await _client.PostAsJsonAsync($"/documents/{id}/submit", new { actor = "alice" });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);

        using var creatorApproval = await _client.PostAsJsonAsync($"/documents/{id}/approve", new { actor = "alice" });
        Assert.Equal(HttpStatusCode.Forbidden, creatorApproval.StatusCode);

        using var approved = await _client.PostAsJsonAsync($"/documents/{id}/approve", new { actor = "bob" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        using var duplicateApproval = await _client.PostAsJsonAsync($"/documents/{id}/approve", new { actor = "bob" });
        Assert.Equal(HttpStatusCode.Conflict, duplicateApproval.StatusCode);
    }

    [Fact]
    public async Task List_is_paged_sorted_and_reports_total_count()
    {
        await CreateDocumentAsync("Bravo");
        await CreateDocumentAsync("Alpha");
        await CreateDocumentAsync("Charlie");

        using var firstResponse = await _client.GetAsync("/documents?page=1&pageSize=2&sortBy=title&sortDirection=asc");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("3", firstResponse.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("2", firstResponse.Headers.GetValues("X-Total-Pages").Single());

        var firstPage = await firstResponse.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(firstPage);
        Assert.Equal(new[] { "Alpha", "Bravo" }, firstPage.Select(item => item.GetProperty("title").GetString()));

        using var secondResponse = await _client.GetAsync("/documents?page=2&pageSize=2&sortBy=title&sortDirection=asc");
        var secondPage = await secondResponse.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(secondPage);
        Assert.Single(secondPage);
        Assert.Equal("Charlie", secondPage[0].GetProperty("title").GetString());
    }

    private async Task<Guid> CreateDocumentAsync(string title = "Approval request")
    {
        using var response = await _client.PostAsJsonAsync("/documents", new
        {
            title,
            content = "Please review this document.",
            createdBy = "alice",
            assignedApprover = "bob"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return body.RootElement.GetProperty("id").GetGuid();
    }
}
