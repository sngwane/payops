namespace PayOps.Notifications.Data;

public sealed class NotificationsOptions
{
    public const string SectionName = "Notifications";

    /// <summary>When false (default in Dev/Test), emails are logged instead of sent over SMTP.</summary>
    public bool EmailEnabled { get; set; }

    /// <summary>When false (default in Dev/Test), SMS messages are logged instead of posted to the webhook.</summary>
    public bool SmsEnabled { get; set; }

    /// <summary>Maximum send attempts before transitioning a NotificationMessage to terminal Failed.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Maximum due Pending outbox rows processed per worker tick.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>Email addresses that receive OperationsAlert notifications.</summary>
    public List<string> OpsAlertEmails { get; set; } = [];

    public SmtpOptions Smtp { get; set; } = new();
    public SmsWebhookOptions SmsWebhook { get; set; } = new();
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "noreply@payops.local";
    public string FromName { get; set; } = "PayOps Notifications";
}

public sealed class SmsWebhookOptions
{
    public string EndpointUrl { get; set; } = string.Empty;
    public string? ApiKeyHeader { get; set; } = "X-Api-Key";
    public string? ApiKey { get; set; }
    public string? SenderId { get; set; } = "PayOps";
}
