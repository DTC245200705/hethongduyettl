using Microsoft.EntityFrameworkCore;
using Notification.Service.Data;
using Shared.Contracts.Dtos;

namespace Notification.Service.Endpoints;

public static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/notifications").WithTags("Notifications");

        group.MapGet("/", async (
            string? recipient,
            bool? unreadOnly,
            int? limit,
            int? page,
            int? pageSize,
            HttpContext httpContext,
            NotificationDbContext db,
            CancellationToken ct) =>
        {
            var currentPage = page ?? 1;
            if (currentPage is < 1 or > 1_000_000)
            {
                return Results.BadRequest(new { error = "Page must be between 1 and 1000000." });
            }

            if (pageSize is < 1 or > 200)
            {
                return Results.BadRequest(new { error = "PageSize must be between 1 and 200." });
            }

            var take = pageSize ?? Math.Clamp(limit ?? 50, 1, 200);
            var query = db.Notifications.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(recipient))
            {
                var normalized = recipient.Trim().ToLower();
                query = query.Where(n => n.Recipient.ToLower() == normalized);
            }

            if (unreadOnly == true)
            {
                query = query.Where(n => !n.IsRead);
            }

            var totalCount = await query.CountAsync(ct);
            var items = await query
                .OrderByDescending(n => n.CreatedAtUtc)
                .ThenByDescending(n => n.Id)
                .Skip((currentPage - 1) * take)
                .Take(take)
                .Select(n => new NotificationDto(
                    n.Id,
                    n.Recipient,
                    n.DocumentId,
                    n.DocumentTitle,
                    n.EventType,
                    n.Message,
                    n.Actor,
                    n.Comment,
                    n.IsRead,
                    n.CorrelationId,
                    n.CreatedAtUtc))
                .ToListAsync(ct);

            httpContext.Response.Headers["X-Total-Count"] = totalCount.ToString();
            httpContext.Response.Headers["X-Page"] = currentPage.ToString();
            httpContext.Response.Headers["X-Page-Size"] = take.ToString();
            httpContext.Response.Headers["X-Total-Pages"] =
                    ((totalCount + (long)take - 1) / take).ToString();

            return Results.Ok(items);
        })
        .WithName("GetNotifications")
        .WithSummary("Tra cứu danh sách thông báo theo người nhận");

        group.MapPost("/{id:guid}/read", async (
            Guid id,
            NotificationDbContext db,
            CancellationToken ct) =>
        {
            var record = await db.Notifications.FirstOrDefaultAsync(n => n.Id == id, ct);
            if (record is null)
                return Results.NotFound(new { error = $"Notification {id} not found." });

            if (!record.IsRead)
            {
                record.IsRead = true;
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { id = record.Id, isRead = record.IsRead });
        })
        .WithName("MarkNotificationAsRead");

        group.MapPost("/read-all", async (
            string recipient,
            NotificationDbContext db,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(recipient))
                return Results.BadRequest(new { error = "Recipient is required." });

            var normalized = recipient.Trim().ToLower();
            var updated = await db.Notifications
                .Where(n => n.Recipient.ToLower() == normalized && !n.IsRead)
                .ExecuteUpdateAsync(setters => setters.SetProperty(n => n.IsRead, true), ct);

            return Results.Ok(new { updated });
        })
        .WithName("MarkAllNotificationsAsRead");
    }
}
