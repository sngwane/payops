using PayOps.Database.Lookups;

namespace PayOps.Notifications.Data.Templates;

public sealed record RenderedNotification(string Subject, string PlainTextBody, string HtmlBody, string SmsBody);

public interface INotificationTemplateRenderer
{
    RenderedNotification Render(NotificationType type, string payloadJson, string? clientName);
}
