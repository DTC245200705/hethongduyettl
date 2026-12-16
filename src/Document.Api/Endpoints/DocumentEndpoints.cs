using Document.Api.Data;
using Document.Api.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;
using Shared.Contracts.Dtos;

namespace Document.Api.Endpoints;

public static class DocumentEndpoints
{
    public static RouteGroupBuilder MapDocumentCrudEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/documents").WithTags("Documents");

        group.MapPost("/", async (
            CreateDocumentRequest request,
            DocumentDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var logger = loggerFactory.CreateLogger("DocumentEndpoints");

            var validationErrors = RequestValidation.ValidateCreateDocument(request);
            if (validationErrors.Count > 0)
            {
                return Results.BadRequest(new
                {
                    error = "Request validation failed.",
                    errors = validationErrors
                });
            }

            if (string.Equals(
                request.CreatedBy.Trim(),
                request.AssignedApprover.Trim(),
                StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    error = "The document creator and assigned approver must be different users."
                });
            }

            var now = DateTime.UtcNow;
            var doc = new DocumentRecord
            {
                Id = Guid.NewGuid(),
                Title = request.Title.Trim(),
                Content = request.Content.Trim(),
                CreatedBy = request.CreatedBy.Trim(),
                AssignedApprover = request.AssignedApprover.Trim(),
                Status = DocumentStatus.Draft,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            var history = new DocumentHistory
            {
                Id = Guid.NewGuid(),
                DocumentId = doc.Id,
                FromStatus = "None",
                ToStatus = DocumentStatus.Draft.ToString(),
                Action = "Created",
                Actor = doc.CreatedBy,
                Comment = "Khởi tạo hồ sơ tài liệu mới.",
                CreatedAtUtc = now
            };

            doc.Histories.Add(history);
            db.Documents.Add(doc);
            await db.SaveChangesAsync(ct);

            logger.LogInformation(
                "Created document {DocumentId} by {CreatedBy}, assigned to {AssignedApprover}",
                doc.Id, doc.CreatedBy, doc.AssignedApprover);

            return Results.Created($"/documents/{doc.Id}", doc.ToResponse(includeHistories: true));
        })
        .WithName("CreateDocument")
        .WithSummary("Tạo tài liệu hoặc hồ sơ mới ở trạng thái Draft");

        group.MapGet("/", async (
            string? status,
            string? approver,
            string? createdBy,
            string? search,
            int? page,
            int? pageSize,
            string? sortBy,
            string? sortDirection,
            HttpContext httpContext,
            DocumentDbContext db,
            CancellationToken ct) =>
        {
            var currentPage = page ?? 1;
            var currentPageSize = pageSize ?? 50;
            if (currentPage is < 1 or > 1_000_000)
            {
                return Results.BadRequest(new { error = "Page must be between 1 and 1000000." });
            }
            if (currentPageSize is < 1 or > 100)
            {
                return Results.BadRequest(new { error = "PageSize must be between 1 and 100." });
            }

            var normalizedSortBy = string.IsNullOrWhiteSpace(sortBy)
                ? "updatedAt"
                : sortBy.Trim().ToLowerInvariant();
            if (normalizedSortBy is not ("title" or "status" or "createdat" or "updatedat"))
            {
                return Results.BadRequest(new
                {
                    error = "SortBy must be one of: title, status, createdAt, updatedAt."
                });
            }

            var normalizedSortDirection = string.IsNullOrWhiteSpace(sortDirection)
                ? "desc"
                : sortDirection.Trim().ToLowerInvariant();
            if (normalizedSortDirection is not ("asc" or "desc"))
            {
                return Results.BadRequest(new { error = "SortDirection must be 'asc' or 'desc'." });
            }

            var query = db.Documents.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<DocumentStatus>(status, ignoreCase: true, out var parsedStatus))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Invalid status '{status}'. Supported values: Draft, Submitted, Approved, Rejected."
                    });
                }
                query = query.Where(d => d.Status == parsedStatus);
            }

            if (!string.IsNullOrWhiteSpace(approver))
            {
                var normalized = approver.Trim().ToLower();
                query = query.Where(d => d.AssignedApprover.ToLower() == normalized);
            }

            if (!string.IsNullOrWhiteSpace(createdBy))
            {
                var normalized = createdBy.Trim().ToLower();
                query = query.Where(d => d.CreatedBy.ToLower() == normalized);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim()}%";
                query = query.Where(d =>
                    EF.Functions.ILike(d.Title, pattern) ||
                    EF.Functions.ILike(d.Content, pattern));
            }

            var totalCount = await query.CountAsync(ct);
            var ascending = normalizedSortDirection == "asc";
            var orderedQuery = normalizedSortBy switch
            {
                "title" => ascending
                    ? query.OrderBy(d => d.Title).ThenBy(d => d.Id)
                    : query.OrderByDescending(d => d.Title).ThenByDescending(d => d.Id),
                "status" => ascending
                    ? query.OrderBy(d => d.Status).ThenBy(d => d.Id)
                    : query.OrderByDescending(d => d.Status).ThenByDescending(d => d.Id),
                "createdat" => ascending
                    ? query.OrderBy(d => d.CreatedAtUtc).ThenBy(d => d.Id)
                    : query.OrderByDescending(d => d.CreatedAtUtc).ThenByDescending(d => d.Id),
                _ => ascending
                    ? query.OrderBy(d => d.UpdatedAtUtc).ThenBy(d => d.Id)
                    : query.OrderByDescending(d => d.UpdatedAtUtc).ThenByDescending(d => d.Id)
            };

            var documents = await orderedQuery
                .Skip((currentPage - 1) * currentPageSize)
                .Take(currentPageSize)
                .ToListAsync(ct);

            httpContext.Response.Headers["X-Total-Count"] = totalCount.ToString();
            httpContext.Response.Headers["X-Page"] = currentPage.ToString();
            httpContext.Response.Headers["X-Page-Size"] = currentPageSize.ToString();
            httpContext.Response.Headers["X-Total-Pages"] =
                ((totalCount + (long)currentPageSize - 1) / currentPageSize).ToString();

            return Results.Ok(documents.Select(d => d.ToResponse()).ToList());
        })
        .WithName("GetDocuments")
        .WithSummary("Tra cứu danh sách tài liệu theo trạng thái, người duyệt hoặc người tạo");

        group.MapGet("/{id:guid}", async (
            Guid id,
            DocumentDbContext db,
            CancellationToken ct) =>
        {
            var doc = await db.Documents
                .AsNoTracking()
                .Include(d => d.Histories)
                .FirstOrDefaultAsync(d => d.Id == id, ct);

            return doc is null
                ? Results.NotFound(new { error = $"Document {id} not found." })
                : Results.Ok(doc.ToResponse(includeHistories: true));
        })
        .WithName("GetDocumentById")
        .WithSummary("Lấy chi tiết tài liệu kèm lịch sử các bước xử lý");

        return group;
    }
}
