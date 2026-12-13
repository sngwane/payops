using Microsoft.AspNetCore.Mvc;
using PayOps.Database.Lookups;
using PayOps.Notifications.Api.Authentication;
using PayOps.Notifications.Data;

namespace PayOps.Notifications.Api.Endpoints;

public static class NotificationsEndpoints
{
    public static IEndpointRouteBuilder MapNotificationsEndpoints(this IEndpointRouteBuilder app)
    {
        var notifications = app.MapGroup("/api/notifications").WithTags("Notifications");

        notifications.MapGet("/", async (
            [FromQuery] NotificationMessageStatus? status,
            [FromQuery] NotificationType? type,
            [FromQuery] int? secondaryClientId,
            [FromQuery] int? paymentSummaryId,
            [FromQuery] int? page,
            [FromQuery] int? pageSize,
            NotificationQueryService service,
            CancellationToken ct) =>
        {
            var effectivePage = (page ?? 1) <= 0 ? 1 : page ?? 1;
            var effectivePageSize = (pageSize ?? 50) <= 0 ? 50 : pageSize ?? 50;
            var result = await service.ListAsync(status, type, secondaryClientId, paymentSummaryId, effectivePage, effectivePageSize, ct);
            return Results.Ok(result);
        }).RequireAuthorization(NotificationsApiAuth.ReadPolicy);

        notifications.MapGet("/{id:long}", async (long id, NotificationQueryService service, CancellationToken ct) =>
        {
            var item = await service.GetAsync(id, ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        }).RequireAuthorization(NotificationsApiAuth.ReadPolicy);

        notifications.MapPost("/{id:long}/retry", async (
            long id,
            RetryNotificationRequest? request,
            NotificationQueryService service,
            CancellationToken ct) =>
        {
            var result = await service.RetryAsync(id, request ?? new RetryNotificationRequest(null), ct);
            return ToHttpResult(result);
        }).RequireAuthorization(NotificationsApiAuth.OperatePolicy);

        notifications.MapPost("/test", async (
            SendTestNotificationRequest? request,
            NotificationQueryService service,
            CancellationToken ct) =>
        {
            var queued = await service.QueueTestAlertAsync(request ?? new SendTestNotificationRequest(null, null), ct);
            return Results.Accepted($"/api/notifications/{queued.Message.Id}", queued);
        }).RequireAuthorization(NotificationsApiAuth.OperatePolicy);

        var contacts = app.MapGroup("/api/clients/{secondaryClientId:int}/contacts").WithTags("ClientContacts");

        contacts.MapGet("/", async (
            int secondaryClientId,
            [FromQuery] bool? includeInactive,
            ClientContactService service,
            CancellationToken ct) =>
        {
            var items = await service.ListAsync(secondaryClientId, includeInactive ?? false, ct);
            return Results.Ok(items);
        }).RequireAuthorization(NotificationsApiAuth.ReadPolicy);

        contacts.MapPost("/", async (
            int secondaryClientId,
            CreateClientContactRequest request,
            ClientContactService service,
            CancellationToken ct) =>
        {
            var result = await service.CreateAsync(secondaryClientId, request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/clients/{secondaryClientId}/contacts/{result.Value!.Id}", result.Value)
                : ToHttpResult(result);
        }).RequireAuthorization(NotificationsApiAuth.AdminPolicy);

        contacts.MapPut("/{id:int}", async (
            int secondaryClientId,
            int id,
            UpdateClientContactRequest request,
            ClientContactService service,
            CancellationToken ct) =>
        {
            var result = await service.UpdateAsync(secondaryClientId, id, request, ct);
            return ToHttpResult(result);
        }).RequireAuthorization(NotificationsApiAuth.AdminPolicy);

        contacts.MapDelete("/{id:int}", async (
            int secondaryClientId,
            int id,
            ClientContactService service,
            CancellationToken ct) =>
        {
            var result = await service.DeactivateAsync(secondaryClientId, id, ct);
            return result.IsSuccess ? Results.NoContent() : ToHttpResult(result);
        }).RequireAuthorization(NotificationsApiAuth.AdminPolicy);

        return app;
    }

    private static IResult ToHttpResult<T>(NotificationResult<T> result) => result.Failure switch
    {
        null => Results.Ok(result.Value),
        NotificationFailureKind.NotFound => Results.Problem(title: "Not Found", detail: result.Error, statusCode: StatusCodes.Status404NotFound),
        NotificationFailureKind.Validation => Results.Problem(title: "Validation Failed", detail: result.Error, statusCode: StatusCodes.Status400BadRequest),
        NotificationFailureKind.Conflict => Results.Problem(title: "Conflict", detail: result.Error, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Problem(detail: result.Error, statusCode: StatusCodes.Status500InternalServerError)
    };
}
