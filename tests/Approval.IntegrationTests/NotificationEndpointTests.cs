using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notification.Service.Data;
using Notification.Service.Endpoints;
using Notification.Service.Entities;
using Xunit;

namespace Approval.IntegrationTests;

public sealed class NotificationEndpointTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var databaseName = Guid.NewGuid().ToString("N");
        builder.Services.AddDbContext<NotificationDbContext>(options =>
            options.UseInMemoryDatabase(databaseName));

        _app = builder.Build();
        _app.MapNotificationEndpoints();

        using (var scope = _app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Database.EnsureCreatedAsync();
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
    public async Task Notifications_are_paged_and_single_read_updates_are_idempotent_and_recipient_scoped()
    {
        var aliceIds = await SeedNotificationsAsync();

        using var firstResponse = await _client.GetAsync("/notifications?recipient=alice&unreadOnly=true&page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal("3", firstResponse.Headers.GetValues("X-Total-Count").Single());
        var firstPage = await firstResponse.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(firstPage);
        Assert.Equal(2, firstPage.Length);

        using var secondResponse = await _client.GetAsync("/notifications?recipient=alice&unreadOnly=true&page=2&pageSize=2");
        var secondPage = await secondResponse.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(secondPage);
        Assert.Single(secondPage);

        using var firstRead = await _client.PostAsync($"/notifications/{aliceIds[0]}/read", content: null);
        Assert.Equal(HttpStatusCode.OK, firstRead.StatusCode);
        using var repeatedRead = await _client.PostAsync($"/notifications/{aliceIds[0]}/read", content: null);
        Assert.Equal(HttpStatusCode.OK, repeatedRead.StatusCode);

        using var unread = await _client.GetAsync("/notifications?recipient=alice&unreadOnly=true");
        var remaining = await unread.Content.ReadFromJsonAsync<JsonElement[]>();
        Assert.NotNull(remaining);
        Assert.Equal(2, remaining.Length);
    }

    [Fact]
    public async Task Notification_paging_rejects_invalid_page_sizes()
    {
        using var response = await _client.GetAsync("/notifications?page=1&pageSize=201");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<Guid[]> SeedNotificationsAsync()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var now = DateTime.UtcNow;
        var alice = Enumerable.Range(1, 3).Select(index => new NotificationRecord
        {
            Id = Guid.NewGuid(),
            Recipient = "alice",
            DocumentId = Guid.NewGuid(),
            DocumentTitle = $"Document {index}",
            EventType = "document.submitted",
            Message = $"Document {index} was submitted.",
            Actor = "creator",
            IsRead = false,
            CorrelationId = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now.AddMinutes(index)
        }).ToArray();
        var otherRecipient = new NotificationRecord
        {
            Id = Guid.NewGuid(),
            Recipient = "bob",
            DocumentId = Guid.NewGuid(),
            DocumentTitle = "Bob's document",
            EventType = "document.submitted",
            Message = "Bob's document was submitted.",
            Actor = "creator",
            IsRead = false,
            CorrelationId = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now
        };

        db.Notifications.AddRange(alice);
        db.Notifications.Add(otherRecipient);
        await db.SaveChangesAsync();
        return alice.Select(item => item.Id).ToArray();
    }
}
