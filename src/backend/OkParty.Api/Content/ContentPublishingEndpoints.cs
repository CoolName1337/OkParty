using OkParty.Api.Identity;
using OkParty.Contracts.Content;
using Microsoft.AspNetCore.Routing;

namespace OkParty.Api.Content;

public static class ContentPublishingEndpoints
{
    public static RouteGroupBuilder MapPublishingEndpoints(this RouteGroupBuilder content)
    {
        content.MapGet("/discover", async (string? contentTypeId, string? q, int? limit, int? offset, ContentPublishingService service, CancellationToken ct) =>
            Results.Ok(await service.DiscoverAsync(contentTypeId, q, limit ?? 24, offset ?? 0, ct)));

        content.MapGet("/public/{id:guid}", async (Guid id, ContentPublishingService service, CancellationToken ct) =>
        {
            var item = await service.GetPublicAsync(id, ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });

        content.MapPost("/{id:guid}/publish", async (Guid id, PublishContentRequest request, HttpContext http, ContentPublishingService service, CancellationToken ct) =>
        {
            var userId = AccountService.GetUserId(http.User);
            if (userId is null) return Results.Unauthorized();
            try
            {
                var item = await service.PublishAsync(userId.Value, id, request.Visibility, ct);
                return item is null ? Results.NotFound() : Results.Ok(item);
            }
            catch (ContentValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
        });

        content.MapPost("/{id:guid}/unpublish", async (Guid id, HttpContext http, ContentPublishingService service, CancellationToken ct) =>
        {
            var userId = AccountService.GetUserId(http.User);
            if (userId is null) return Results.Unauthorized();
            var item = await service.UnpublishAsync(userId.Value, id, ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });

        content.MapPost("/{id:guid}/report", async (Guid id, ReportContentRequest request, HttpContext http, ContentPublishingService service, CancellationToken ct) =>
        {
            var userId = AccountService.GetUserId(http.User);
            if (userId is null) return Results.Unauthorized();
            try
            {
                var created = await service.ReportAsync(userId.Value, id, request.Reason, request.Details, ct);
                return created ? Results.Accepted() : Results.Conflict(new { error = "content.report_already_submitted_or_unavailable" });
            }
            catch (ContentValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
        });

        return content;
    }
}
