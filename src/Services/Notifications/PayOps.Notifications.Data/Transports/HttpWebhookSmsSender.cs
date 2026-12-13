using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PayOps.Notifications.Data.Transports;

/// <summary>
/// Generic HTTP webhook SMS sender. When Notifications:SmsEnabled is false, logs the SMS safely without posting.
/// </summary>
public sealed class HttpWebhookSmsSender(
    IHttpClientFactory httpClientFactory,
    IOptions<NotificationsOptions> options,
    ILogger<HttpWebhookSmsSender> logger) : ISmsSender
{
    public const string HttpClientName = "PayOpsSmsWebhook";

    public async Task SendAsync(string cellNumber, string message, CancellationToken ct)
    {
        var cfg = options.Value;
        if (!cfg.SmsEnabled)
        {
            logger.LogInformation("SMS delivery disabled (logging only): To={Cell} Message={Message}", cellNumber, message);
            return;
        }

        if (string.IsNullOrWhiteSpace(cfg.SmsWebhook.EndpointUrl))
            throw new InvalidOperationException("Notifications:SmsWebhook:EndpointUrl is not configured.");

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, cfg.SmsWebhook.EndpointUrl)
        {
            Content = JsonContent.Create(new { to = cellNumber, from = cfg.SmsWebhook.SenderId, text = message })
        };

        if (!string.IsNullOrWhiteSpace(cfg.SmsWebhook.ApiKey) && !string.IsNullOrWhiteSpace(cfg.SmsWebhook.ApiKeyHeader))
            request.Headers.TryAddWithoutValidation(cfg.SmsWebhook.ApiKeyHeader, cfg.SmsWebhook.ApiKey);

        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"SMS webhook returned {(int)response.StatusCode}: {body}");
        }
    }
}
