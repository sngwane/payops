using System.Net;
using System.Text;
using System.Text.Json;
using PayOps.Database.Lookups;

namespace PayOps.Notifications.Data.Templates;

/// <summary>
/// Deterministic email + SMS template renderer for all PayOps NotificationType values.
/// Safely tolerates missing or malformed JSON payloads so a bad payload never crashes the dispatcher.
/// </summary>
public sealed class DefaultNotificationTemplateRenderer : INotificationTemplateRenderer
{
    public RenderedNotification Render(NotificationType type, string payloadJson, string? clientName)
    {
        var fields = ParsePayload(payloadJson);
        var clientLabel = string.IsNullOrWhiteSpace(clientName) ? "PayOps" : clientName;

        var (subject, headline, sms) = type switch
        {
            NotificationType.UploadConfirmation => (
                $"[PayOps] Batch upload confirmed — {clientLabel}",
                $"Your payment batch upload for {clientLabel} has been received and validated.",
                $"PayOps: Batch upload confirmed for {clientLabel}."),
            NotificationType.FundingConfirmation => (
                $"[PayOps] Funding reconciled — {clientLabel}",
                $"Funding for your payment batch ({clientLabel}) has been reconciled and cleared for processing.",
                $"PayOps: Funding reconciled for {clientLabel}."),
            NotificationType.FundingRequest => (
                $"[PayOps] Funding required — {clientLabel}",
                $"Please confirm funding for your pending payment batch ({clientLabel}).",
                $"PayOps: Funding required for {clientLabel}."),
            NotificationType.RejectionConfirmation => (
                $"[PayOps] Payment rejection notice — {clientLabel}",
                $"A payment rejection or refund update was recorded for {clientLabel}.",
                $"PayOps: Payment rejection notice for {clientLabel}."),
            NotificationType.PaymentConfirmation => (
                $"[PayOps] Payment confirmation — {clientLabel}",
                $"Your payment batch for {clientLabel} has been processed.",
                $"PayOps: Payment batch processed for {clientLabel}."),
            NotificationType.Unreconciled => (
                $"[PayOps] Unreconciled batch reminder — {clientLabel}",
                $"One or more due batches for {clientLabel} are still unreconciled.",
                $"PayOps: Unreconciled batch reminder for {clientLabel}."),
            NotificationType.OperationsAlert => (
                fields.TryGetValue("Subject", out var customSubj) && !string.IsNullOrWhiteSpace(customSubj)
                    ? $"[PayOps OPS ALERT] {customSubj}"
                    : $"[PayOps OPS ALERT] {fields.GetValueOrDefault("Alert", "Operational attention required")}",
                fields.GetValueOrDefault("Message", "An operational alert was raised by PayOps."),
                $"PayOps OPS ALERT: {fields.GetValueOrDefault("Alert", "Check PayOps notifications")}"),
            _ => (
                $"[PayOps] Notification — {clientLabel}",
                $"Notification ({type}) for {clientLabel}.",
                $"PayOps: {type} notification for {clientLabel}.")
        };

        var plain = new StringBuilder();
        plain.AppendLine(headline);
        if (fields.Count > 0)
        {
            plain.AppendLine();
            plain.AppendLine("Details:");
            foreach (var (k, v) in fields)
                plain.AppendLine($"  - {k}: {v}");
        }

        var html = new StringBuilder();
        html.Append("<html><body style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#222;\">");
        html.Append("<p>").Append(WebUtility.HtmlEncode(headline)).Append("</p>");
        if (fields.Count > 0)
        {
            html.Append("<table style=\"border-collapse:collapse;\">");
            foreach (var (k, v) in fields)
            {
                html.Append("<tr><td style=\"padding:4px 12px 4px 0;font-weight:600;\">")
                    .Append(WebUtility.HtmlEncode(k))
                    .Append("</td><td style=\"padding:4px 0;\">")
                    .Append(WebUtility.HtmlEncode(v))
                    .Append("</td></tr>");
            }
            html.Append("</table>");
        }
        html.Append("</body></html>");

        return new RenderedNotification(subject, plain.ToString().TrimEnd(), html.ToString(), sms);
    }

    private static Dictionary<string, string> ParsePayload(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                result[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                    JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                    _ => prop.Value.GetRawText()
                };
            }
        }
        catch (JsonException)
        {
            result["RawPayload"] = json;
        }

        return result;
    }
}
