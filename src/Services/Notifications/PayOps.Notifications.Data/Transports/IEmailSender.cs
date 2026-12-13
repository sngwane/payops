namespace PayOps.Notifications.Data.Transports;

public interface IEmailSender
{
    Task SendAsync(string toAddress, string? toName, string subject, string plainTextBody, string htmlBody, CancellationToken ct);
}
