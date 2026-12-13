using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;
using PayOps.Notifications.Data.Templates;
using PayOps.Notifications.Data.Transports;

namespace PayOps.Notifications.Data;

/// <summary>
/// Drains due Pending rows from dbo.NotificationMessage, resolves recipients (BatchContact override -> ClientContact fallback -> OpsAlertEmails),
/// sends email/SMS, records NotificationDeliveryAttempt rows, and applies exponential backoff on failures.
/// </summary>
public sealed class NotificationDispatchService(
    NotificationsDbContext db,
    INotificationTemplateRenderer renderer,
    IEmailSender emailSender,
    ISmsSender smsSender,
    IOptions<NotificationsOptions> options,
    ILogger<NotificationDispatchService> logger,
    TimeProvider? timeProvider = null)
{
    private static readonly int[] BackoffMinutes = [1, 5, 15, 60, 240];
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public static TimeSpan GetBackoffDelay(int attemptNumber)
    {
        var idx = Math.Clamp(attemptNumber - 1, 0, BackoffMinutes.Length - 1);
        return TimeSpan.FromMinutes(BackoffMinutes[idx]);
    }

    public async Task<DispatchBatchSummary> DispatchPendingAsync(CancellationToken ct)
    {
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var batchSize = Math.Clamp(options.Value.BatchSize, 1, 500);
        var maxAttempts = Math.Max(1, options.Value.MaxAttempts);

        var due = await db.NotificationMessages
            .Include(m => m.SecondaryClient)
            .Where(m =>
                m.Status == NotificationMessageStatus.Pending &&
                (m.NextAttemptDate == null || m.NextAttemptDate <= nowUtc))
            .OrderBy(m => m.CreatedDate)
            .ThenBy(m => m.Id)
            .Take(batchSize)
            .ToListAsync(ct);

        int sent = 0, retried = 0, failed = 0;

        foreach (var msg in due)
        {
            var recipients = await ResolveRecipientsAsync(msg, ct);
            if (recipients.Count == 0)
            {
                msg.Attempts += 1;
                msg.Status = NotificationMessageStatus.Failed;
                msg.LastError = "No recipients configured.";
                msg.NextAttemptDate = null;
                failed++;
                await db.SaveChangesAsync(ct);
                continue;
            }

            var rendered = renderer.Render(msg.Type, msg.PayloadJson, msg.SecondaryClient?.Name);
            var errors = new List<string>();
            var anyAttemptSucceeded = false;

            foreach (var r in recipients)
            {
                if (!string.IsNullOrWhiteSpace(r.Email))
                {
                    var attempt = new NotificationDeliveryAttempt
                    {
                        NotificationMessageId = msg.Id,
                        Channel = "Email",
                        Recipient = r.Email,
                        Subject = rendered.Subject,
                        AttemptedDate = nowUtc
                    };
                    try
                    {
                        await emailSender.SendAsync(r.Email, r.Name, rendered.Subject, rendered.PlainTextBody, rendered.HtmlBody, ct);
                        attempt.Succeeded = true;
                        anyAttemptSucceeded = true;
                    }
                    catch (Exception ex)
                    {
                        attempt.Succeeded = false;
                        attempt.ErrorMessage = Truncate(ex.Message, 1000);
                        errors.Add($"Email({r.Email}): {ex.Message}");
                        logger.LogWarning(ex, "Email delivery failed for NotificationMessage {Id} to {Email}.", msg.Id, r.Email);
                    }
                    db.NotificationDeliveryAttempts.Add(attempt);
                }

                if (!string.IsNullOrWhiteSpace(r.CellNumber))
                {
                    var attempt = new NotificationDeliveryAttempt
                    {
                        NotificationMessageId = msg.Id,
                        Channel = "Sms",
                        Recipient = r.CellNumber,
                        AttemptedDate = nowUtc
                    };
                    try
                    {
                        await smsSender.SendAsync(r.CellNumber, rendered.SmsBody, ct);
                        attempt.Succeeded = true;
                        anyAttemptSucceeded = true;
                    }
                    catch (Exception ex)
                    {
                        attempt.Succeeded = false;
                        attempt.ErrorMessage = Truncate(ex.Message, 1000);
                        errors.Add($"Sms({r.CellNumber}): {ex.Message}");
                        logger.LogWarning(ex, "SMS delivery failed for NotificationMessage {Id} to {Cell}.", msg.Id, r.CellNumber);
                    }
                    db.NotificationDeliveryAttempts.Add(attempt);
                }
            }

            msg.Attempts += 1;
            if (errors.Count == 0 && anyAttemptSucceeded)
            {
                msg.Status = NotificationMessageStatus.Sent;
                msg.SentDate = nowUtc;
                msg.NextAttemptDate = null;
                msg.LastError = null;
                sent++;
            }
            else
            {
                msg.LastError = Truncate(string.Join("; ", errors), 1000);
                if (msg.Attempts >= maxAttempts)
                {
                    msg.Status = NotificationMessageStatus.Failed;
                    msg.NextAttemptDate = null;
                    failed++;
                }
                else
                {
                    msg.NextAttemptDate = nowUtc.Add(GetBackoffDelay(msg.Attempts));
                    retried++;
                }
            }

            await db.SaveChangesAsync(ct);
        }

        return new DispatchBatchSummary(due.Count, sent, retried, failed);
    }

    private async Task<List<ResolvedRecipient>> ResolveRecipientsAsync(NotificationMessage msg, CancellationToken ct)
    {
        if (msg.Type == NotificationType.OperationsAlert)
        {
            return options.Value.OpsAlertEmails
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => new ResolvedRecipient("PayOps Operations", e.Trim(), null))
                .ToList();
        }

        var purpose = MapPurpose(msg.Type);

        if (msg.PaymentSummaryId.HasValue)
        {
            var batchContacts = await db.BatchContacts
                .AsNoTracking()
                .Where(c => c.PaymentSummaryId == msg.PaymentSummaryId.Value && c.Purpose == purpose)
                .Select(c => new ResolvedRecipient(c.Name, c.Email, c.CellNumber))
                .ToListAsync(ct);

            if (batchContacts.Count > 0)
                return batchContacts;
        }

        var clientId = msg.SecondaryClientId;
        if (clientId is null && msg.PaymentSummaryId.HasValue)
        {
            clientId = await db.PaymentSummaries
                .AsNoTracking()
                .Where(s => s.Id == msg.PaymentSummaryId.Value)
                .Select(s => (int?)s.SecondaryClientId)
                .FirstOrDefaultAsync(ct);
        }

        if (clientId.HasValue)
        {
            return await db.ClientContacts
                .AsNoTracking()
                .Where(c => c.SecondaryClientId == clientId.Value && c.Purpose == purpose && c.IsActive)
                .Select(c => new ResolvedRecipient(c.Name, c.Email, c.CellNumber))
                .ToListAsync(ct);
        }

        return [];
    }

    public static ContactPurpose MapPurpose(NotificationType type) => type switch
    {
        NotificationType.UploadConfirmation or NotificationType.PaymentConfirmation => ContactPurpose.UploadConfirmation,
        NotificationType.RejectionConfirmation => ContactPurpose.RejectionConfirmation,
        NotificationType.FundingConfirmation or NotificationType.FundingRequest or NotificationType.Unreconciled => ContactPurpose.FundingConfirmation,
        _ => ContactPurpose.UploadConfirmation
    };

    private static string Truncate(string text, int maxLen)
        => text.Length <= maxLen ? text : text[..maxLen];

    private sealed record ResolvedRecipient(string Name, string? Email, string? CellNumber);
}
