using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;

namespace PayOps.Notifications.Data;

public sealed class NotificationQueryService(NotificationsDbContext db, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<NotificationListItem>> ListAsync(
        NotificationMessageStatus? status,
        NotificationType? type,
        int? secondaryClientId,
        int? paymentSummaryId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.NotificationMessages
            .AsNoTracking()
            .Include(m => m.SecondaryClient)
            .AsQueryable();

        if (status.HasValue)
            query = query.Where(m => m.Status == status.Value);
        if (type.HasValue)
            query = query.Where(m => m.Type == type.Value);
        if (secondaryClientId.HasValue)
            query = query.Where(m => m.SecondaryClientId == secondaryClientId.Value);
        if (paymentSummaryId.HasValue)
            query = query.Where(m => m.PaymentSummaryId == paymentSummaryId.Value);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(m => m.CreatedDate)
            .ThenByDescending(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<NotificationListItem>(items.Select(ToListItem).ToList(), total, page, pageSize);
    }

    public async Task<NotificationDetail?> GetAsync(long id, CancellationToken ct)
    {
        var msg = await db.NotificationMessages
            .AsNoTracking()
            .Include(m => m.SecondaryClient)
            .Include(m => m.DeliveryAttempts)
            .FirstOrDefaultAsync(m => m.Id == id, ct);

        if (msg is null)
            return null;

        var attempts = msg.DeliveryAttempts
            .OrderByDescending(a => a.AttemptedDate)
            .ThenByDescending(a => a.Id)
            .Select(a => new DeliveryAttemptDto(a.Id, a.Channel, a.Recipient, a.Subject, a.Succeeded, a.ErrorMessage, a.AttemptedDate))
            .ToList();

        return new NotificationDetail(ToListItem(msg), msg.PayloadJson, attempts);
    }

    public async Task<NotificationResult<NotificationDetail>> RetryAsync(long id, RetryNotificationRequest request, CancellationToken ct)
    {
        var msg = await db.NotificationMessages.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (msg is null)
            return NotificationResult<NotificationDetail>.Fail(NotificationFailureKind.NotFound, $"Notification {id} not found.");

        if (msg.Status != NotificationMessageStatus.Failed)
            return NotificationResult<NotificationDetail>.Fail(NotificationFailureKind.Conflict, "Only Failed notifications can be retried.");

        if (!string.IsNullOrWhiteSpace(request.RowVersion))
        {
            try
            {
                db.Entry(msg).Property(m => m.RowVersion).OriginalValue = Convert.FromBase64String(request.RowVersion);
            }
            catch (FormatException)
            {
                return NotificationResult<NotificationDetail>.Fail(NotificationFailureKind.Validation, "RowVersion must be valid Base64.");
            }
        }

        msg.Status = NotificationMessageStatus.Pending;
        msg.Attempts = 0;
        msg.NextAttemptDate = null;
        msg.LastError = null;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NotificationResult<NotificationDetail>.Fail(NotificationFailureKind.Conflict, "Notification was modified concurrently.");
        }

        return NotificationResult<NotificationDetail>.Ok((await GetAsync(id, ct))!);
    }

    public async Task<NotificationDetail> QueueTestAlertAsync(SendTestNotificationRequest request, CancellationToken ct)
    {
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var entity = new NotificationMessage
        {
            Type = NotificationType.OperationsAlert,
            Status = NotificationMessageStatus.Pending,
            DeduplicationKey = $"test-alert:{Guid.NewGuid():N}",
            PayloadJson = JsonSerializer.Serialize(new
            {
                Alert = "TestNotification",
                Subject = string.IsNullOrWhiteSpace(request.Subject) ? "PayOps Test Alert" : request.Subject.Trim(),
                Message = string.IsNullOrWhiteSpace(request.Message) ? "Test operations alert from PayOps.Notifications.Api." : request.Message.Trim(),
                QueuedAtUtc = nowUtc
            }),
            CreatedDate = nowUtc
        };

        db.NotificationMessages.Add(entity);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(entity.Id, ct))!;
    }

    private static NotificationListItem ToListItem(NotificationMessage m) => new(
        m.Id,
        m.Type,
        m.Status,
        m.DeduplicationKey,
        m.SecondaryClientId,
        m.SecondaryClient?.Name,
        m.PaymentSummaryId,
        m.Attempts,
        m.NextAttemptDate,
        m.LastError,
        m.CreatedDate,
        m.SentDate,
        Convert.ToBase64String(m.RowVersion));
}
