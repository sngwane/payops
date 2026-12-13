namespace PayOps.Notifications.Data.Transports;

public interface ISmsSender
{
    Task SendAsync(string cellNumber, string message, CancellationToken ct);
}
