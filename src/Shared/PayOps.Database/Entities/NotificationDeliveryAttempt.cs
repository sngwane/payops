namespace PayOps.Database.Entities;

/// <summary>Audit log of an individual email or SMS delivery attempt for a NotificationMessage.</summary>
public class NotificationDeliveryAttempt
{
    public long Id { get; set; }
    public long NotificationMessageId { get; set; }

    /// <summary>Email or Sms.</summary>
    public string Channel { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    public string? Subject { get; set; }
    public bool Succeeded { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime AttemptedDate { get; set; }

    public NotificationMessage NotificationMessage { get; set; } = null!;
}
