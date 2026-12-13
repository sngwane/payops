using PayOps.Database.Lookups;
using PayOps.Notifications.Data;
using PayOps.Notifications.Data.Templates;

namespace PayOps.Tests;

public class NotificationTemplateTests
{
    private readonly DefaultNotificationTemplateRenderer _renderer = new();

    [Theory]
    [InlineData(NotificationType.UploadConfirmation, "Batch upload confirmed")]
    [InlineData(NotificationType.FundingConfirmation, "Funding reconciled")]
    [InlineData(NotificationType.FundingRequest, "Funding required")]
    [InlineData(NotificationType.RejectionConfirmation, "Payment rejection notice")]
    [InlineData(NotificationType.PaymentConfirmation, "Payment confirmation")]
    [InlineData(NotificationType.Unreconciled, "Unreconciled batch reminder")]
    [InlineData(NotificationType.OperationsAlert, "OPS ALERT")]
    public void Renders_all_notification_types(NotificationType type, string expectedSubjectFragment)
    {
        var payload = """{"Alert":"StaleFile","BatchReference":"BAT-001","Amount":1250.50}""";
        var rendered = _renderer.Render(type, payload, "Acme Payroll");

        Assert.Contains(expectedSubjectFragment, rendered.Subject);
        Assert.Contains("BAT-001", rendered.PlainTextBody);
        Assert.Contains("BAT-001", rendered.HtmlBody);
        Assert.False(string.IsNullOrWhiteSpace(rendered.SmsBody));
    }

    [Fact]
    public void Malformed_json_payload_falls_back_cleanly()
    {
        var rendered = _renderer.Render(NotificationType.UploadConfirmation, "{not-valid-json", "Acme");

        Assert.Contains("Batch upload confirmed", rendered.Subject);
        Assert.Contains("{not-valid-json", rendered.PlainTextBody);
        Assert.Contains("{not-valid-json", rendered.HtmlBody);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 5)]
    [InlineData(3, 15)]
    [InlineData(4, 60)]
    [InlineData(5, 240)]
    [InlineData(9, 240)]
    public void Backoff_delay_matches_schedule(int attempt, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), NotificationDispatchService.GetBackoffDelay(attempt));
    }

    [Theory]
    [InlineData(NotificationType.UploadConfirmation, ContactPurpose.UploadConfirmation)]
    [InlineData(NotificationType.PaymentConfirmation, ContactPurpose.UploadConfirmation)]
    [InlineData(NotificationType.RejectionConfirmation, ContactPurpose.RejectionConfirmation)]
    [InlineData(NotificationType.FundingConfirmation, ContactPurpose.FundingConfirmation)]
    [InlineData(NotificationType.FundingRequest, ContactPurpose.FundingConfirmation)]
    [InlineData(NotificationType.Unreconciled, ContactPurpose.FundingConfirmation)]
    public void Notification_type_maps_to_expected_contact_purpose(NotificationType type, ContactPurpose expected)
    {
        Assert.Equal(expected, NotificationDispatchService.MapPurpose(type));
    }
}
