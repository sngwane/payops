using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;
using PayOps.Notifications.Api;
using PayOps.Notifications.Data;
using PayOps.Notifications.Data.Transports;
using PayOps.ServiceDefaults;

namespace PayOps.Tests;

[Collection(SqlServerCollection.Name)]
public class NotificationsApiTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly SqlServerFixture _fixture;
    private readonly FakeEmailSender _emailSender = new();
    private readonly FakeSmsSender _smsSender = new();
    private readonly NotificationsApiFactory _factory;

    public NotificationsApiTests(SqlServerFixture fixture)
    {
        _fixture = fixture;
        _factory = new NotificationsApiFactory(fixture.ConnectionString, _emailSender, _smsSender);
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Staff(string username, params string[] roles)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', roles));
        client.DefaultRequestHeaders.Add("X-Test-User", username);
        return client;
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task ClearPendingNotificationsAsync()
    {
        await using var db = _fixture.CreatePayOpsContext();
        await db.NotificationMessages
            .Where(m => m.Status == NotificationMessageStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, NotificationMessageStatus.Sent));
    }

    [Fact]
    public async Task Client_contacts_crud_enforces_roles_validation_and_rowversion()
    {
        await using var db = _fixture.CreatePayOpsContext();
        var client = await TestData.AddClientAsync(db);

        var reader = Staff("reader.notif", PayOpsRoles.Reader);
        var oper = Staff("oper.notif", PayOpsRoles.Operator);
        var admin = Staff("admin.notif", PayOpsRoles.ClientAdmin);

        // Operator cannot create client contacts (requires ClientAdmin).
        var forbidden = await oper.PostAsJsonAsync($"/api/clients/{client.Id}/contacts",
            new CreateClientContactRequest(ContactPurpose.UploadConfirmation, "Jane", "jane@acme.test", null), Json);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Missing both email and cell -> 400.
        var bad = await admin.PostAsJsonAsync($"/api/clients/{client.Id}/contacts",
            new CreateClientContactRequest(ContactPurpose.UploadConfirmation, "Jane", null, null), Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // Create succeeds.
        var created = await Read<ClientContactDto>(await admin.PostAsJsonAsync($"/api/clients/{client.Id}/contacts",
            new CreateClientContactRequest(ContactPurpose.UploadConfirmation, "Jane", "jane@acme.test", "0821234567"), Json));
        Assert.Equal("Jane", created.Name);
        Assert.Equal("jane@acme.test", created.Email);
        Assert.True(created.IsActive);

        // Reader can list contacts.
        var listed = await Read<List<ClientContactDto>>(await reader.GetAsync($"/api/clients/{client.Id}/contacts"));
        Assert.Contains(listed, c => c.Id == created.Id);

        // Update succeeds and advances RowVersion.
        var staleRv = created.RowVersion;
        var updated = await Read<ClientContactDto>(await admin.PutAsJsonAsync($"/api/clients/{client.Id}/contacts/{created.Id}",
            new UpdateClientContactRequest(ContactPurpose.UploadConfirmation, "Jane Updated", "jane2@acme.test", null, true, staleRv), Json));
        Assert.Equal("Jane Updated", updated.Name);
        Assert.NotEqual(staleRv, updated.RowVersion);

        // Stale RowVersion returns 409 Conflict.
        var conflict = await admin.PutAsJsonAsync($"/api/clients/{client.Id}/contacts/{created.Id}",
            new UpdateClientContactRequest(ContactPurpose.UploadConfirmation, "Stale", "stale@acme.test", null, true, staleRv), Json);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        // Delete soft-deactivates.
        var del = await admin.DeleteAsync($"/api/clients/{client.Id}/contacts/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);

        var activeOnly = await Read<List<ClientContactDto>>(await reader.GetAsync($"/api/clients/{client.Id}/contacts"));
        Assert.DoesNotContain(activeOnly, c => c.Id == created.Id);

        var withInactive = await Read<List<ClientContactDto>>(await reader.GetAsync($"/api/clients/{client.Id}/contacts?includeInactive=true"));
        Assert.Contains(withInactive, c => c.Id == created.Id && !c.IsActive);
    }

    [Fact]
    public async Task Dispatch_prefers_batch_contact_over_client_contact_and_logs_attempts()
    {
        await ClearPendingNotificationsAsync();
        await using var db = _fixture.CreatePayOpsContext();
        var client = await TestData.AddClientAsync(db);
        var summary = TestData.NewSummary(client.Id);
        db.PaymentSummaries.Add(summary);
        await db.SaveChangesAsync();

        // Client fallback contact
        db.ClientContacts.Add(new ClientContact
        {
            SecondaryClientId = client.Id,
            Purpose = ContactPurpose.UploadConfirmation,
            Name = "Fallback",
            Email = "fallback@acme.test",
            IsActive = true
        });
        // Batch-specific contact should take precedence
        db.BatchContacts.Add(new BatchContact
        {
            PaymentSummaryId = summary.Id,
            Purpose = ContactPurpose.UploadConfirmation,
            Name = "Batch Owner",
            Email = "batch@acme.test",
            CellNumber = "0829998888"
        });
        var msg = new NotificationMessage
        {
            Type = NotificationType.UploadConfirmation,
            Status = NotificationMessageStatus.Pending,
            DeduplicationKey = TestData.Unique("notif-prec"),
            SecondaryClientId = client.Id,
            PaymentSummaryId = summary.Id,
            PayloadJson = """{"BatchReference":"PREC-01"}"""
        };
        db.NotificationMessages.Add(msg);
        await db.SaveChangesAsync();

        using var scope = _factory.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatchService>();
        var result = await dispatcher.DispatchPendingAsync(CancellationToken.None);

        Assert.Equal(1, result.Sent);
        Assert.Contains(_emailSender.Sent, e => e.To == "batch@acme.test");
        Assert.DoesNotContain(_emailSender.Sent, e => e.To == "fallback@acme.test");
        Assert.Contains(_smsSender.Sent, s => s.Cell == "0829998888");

        var reader = Staff("reader.prec", PayOpsRoles.Reader);
        var detail = await Read<NotificationDetail>(await reader.GetAsync($"/api/notifications/{msg.Id}"));
        Assert.Equal(NotificationMessageStatus.Sent, detail.Message.Status);
        Assert.Equal(2, detail.Attempts.Count);
        Assert.All(detail.Attempts, a => Assert.True(a.Succeeded));
    }

    [Fact]
    public async Task Dispatch_falls_back_to_client_contact_and_handles_missing_recipients()
    {
        await ClearPendingNotificationsAsync();
        await using var db = _fixture.CreatePayOpsContext();
        var clientWithContact = await TestData.AddClientAsync(db);
        var clientWithoutContact = await TestData.AddClientAsync(db);

        db.ClientContacts.Add(new ClientContact
        {
            SecondaryClientId = clientWithContact.Id,
            Purpose = ContactPurpose.FundingConfirmation,
            Name = "Finance",
            Email = "finance@acme.test",
            IsActive = true
        });

        var fallbackMsg = new NotificationMessage
        {
            Type = NotificationType.FundingConfirmation,
            Status = NotificationMessageStatus.Pending,
            DeduplicationKey = TestData.Unique("notif-fb"),
            SecondaryClientId = clientWithContact.Id,
            PayloadJson = """{"Reference":"FB-1"}"""
        };
        var noRecipientMsg = new NotificationMessage
        {
            Type = NotificationType.FundingConfirmation,
            Status = NotificationMessageStatus.Pending,
            DeduplicationKey = TestData.Unique("notif-none"),
            SecondaryClientId = clientWithoutContact.Id,
            PayloadJson = "{}"
        };
        db.NotificationMessages.AddRange(fallbackMsg, noRecipientMsg);
        await db.SaveChangesAsync();

        using var scope = _factory.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatchService>();
        var result = await dispatcher.DispatchPendingAsync(CancellationToken.None);

        Assert.Equal(1, result.Sent);
        Assert.Equal(1, result.Failed);
        Assert.Contains(_emailSender.Sent, e => e.To == "finance@acme.test");

        await using var verifyDb = _fixture.CreatePayOpsContext();
        var failedRow = await verifyDb.NotificationMessages.SingleAsync(m => m.Id == noRecipientMsg.Id);
        Assert.Equal(NotificationMessageStatus.Failed, failedRow.Status);
        Assert.Equal("No recipients configured.", failedRow.LastError);
    }

    [Fact]
    public async Task Transient_failure_schedules_backoff_reaches_terminal_failed_and_manual_retry_recovers()
    {
        await ClearPendingNotificationsAsync();
        var oper = Staff("oper.retry", PayOpsRoles.Operator);
        var reader = Staff("reader.retry", PayOpsRoles.Reader);

        // Reader cannot queue test notification or retry (requires Operator).
        var readerForbidden = await reader.PostAsJsonAsync("/api/notifications/test", new SendTestNotificationRequest("T", "M"), Json);
        Assert.Equal(HttpStatusCode.Forbidden, readerForbidden.StatusCode);

        // Operator queues a test OperationsAlert.
        var queued = await Read<NotificationDetail>(await oper.PostAsJsonAsync("/api/notifications/test",
            new SendTestNotificationRequest("Disk Low", "Check outgoing folder"), Json));
        Assert.Equal(NotificationType.OperationsAlert, queued.Message.Type);
        Assert.Equal(NotificationMessageStatus.Pending, queued.Message.Status);

        // Force SMTP failure -> attempt 1 schedules retry in 1 minute.
        _emailSender.ShouldFail = true;
        using (var scope = _factory.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatchService>();
            var r1 = await dispatcher.DispatchPendingAsync(CancellationToken.None);
            Assert.Equal(1, r1.Retried);
        }

        var afterFirstFail = await Read<NotificationDetail>(await reader.GetAsync($"/api/notifications/{queued.Message.Id}"));
        Assert.Equal(NotificationMessageStatus.Pending, afterFirstFail.Message.Status);
        Assert.Equal(1, afterFirstFail.Message.Attempts);
        Assert.NotNull(afterFirstFail.Message.NextAttemptDate);

        // Fast-forward to MaxAttempts - 1 and fail again -> terminal Failed.
        await using (var db = _fixture.CreatePayOpsContext())
        {
            await db.NotificationMessages
                .Where(m => m.Id == queued.Message.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Attempts, 4)
                    .SetProperty(x => x.NextAttemptDate, DateTime.UtcNow.AddMinutes(-1)));
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatchService>();
            var r2 = await dispatcher.DispatchPendingAsync(CancellationToken.None);
            Assert.Equal(1, r2.Failed);
        }

        var failedDetail = await Read<NotificationDetail>(await reader.GetAsync($"/api/notifications/{queued.Message.Id}"));
        Assert.Equal(NotificationMessageStatus.Failed, failedDetail.Message.Status);
        Assert.Equal(5, failedDetail.Message.Attempts);

        // Stale RowVersion on manual retry -> 409 Conflict.
        var staleRetry = await oper.PostAsJsonAsync($"/api/notifications/{queued.Message.Id}/retry",
            new RetryNotificationRequest(afterFirstFail.Message.RowVersion), Json);
        Assert.Equal(HttpStatusCode.Conflict, staleRetry.StatusCode);

        // Valid manual retry resets to Pending, Attempts = 0, NextAttemptDate = null.
        var retried = await Read<NotificationDetail>(await oper.PostAsJsonAsync($"/api/notifications/{queued.Message.Id}/retry",
            new RetryNotificationRequest(failedDetail.Message.RowVersion), Json));
        Assert.Equal(NotificationMessageStatus.Pending, retried.Message.Status);
        Assert.Equal(0, retried.Message.Attempts);
        Assert.Null(retried.Message.NextAttemptDate);

        // Now allow SMTP to succeed -> dispatches to ops@payops.local and transitions to Sent.
        _emailSender.ShouldFail = false;
        using (var scope = _factory.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<NotificationDispatchService>();
            var r3 = await dispatcher.DispatchPendingAsync(CancellationToken.None);
            Assert.Equal(1, r3.Sent);
        }

        Assert.Contains(_emailSender.Sent, e => e.To == "ops@payops.local" && e.Subject.Contains("Disk Low"));
        var sentDetail = await Read<NotificationDetail>(await reader.GetAsync($"/api/notifications/{queued.Message.Id}"));
        Assert.Equal(NotificationMessageStatus.Sent, sentDetail.Message.Status);
        Assert.NotNull(sentDetail.Message.SentDate);

        // List endpoint supports status filter.
        var list = await Read<PagedResult<NotificationListItem>>(await reader.GetAsync("/api/notifications?status=Sent&page=1&pageSize=20"));
        Assert.Contains(list.Items, i => i.Id == queued.Message.Id);
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        public bool ShouldFail { get; set; }
        public ConcurrentBag<(string To, string Subject)> Sent { get; } = [];

        public Task SendAsync(string toAddress, string? toName, string subject, string plainTextBody, string htmlBody, CancellationToken ct)
        {
            if (ShouldFail)
                throw new InvalidOperationException("Simulated SMTP outage.");
            Sent.Add((toAddress, subject));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSmsSender : ISmsSender
    {
        public ConcurrentBag<(string Cell, string Body)> Sent { get; } = [];

        public Task SendAsync(string cellNumber, string message, CancellationToken ct)
        {
            Sent.Add((cellNumber, message));
            return Task.CompletedTask;
        }
    }

    private sealed class NotificationsApiFactory(string connectionString, FakeEmailSender emailSender, FakeSmsSender smsSender)
        : WebApplicationFactory<NotificationsApiMarker>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:PayOps", connectionString);
            builder.UseSetting("Authentication:Enabled", "true");
            builder.UseSetting("Authentication:TenantId", "00000000-0000-0000-0000-000000000000");
            builder.UseSetting("Authentication:Audience", "api://payops-notifications-api");
            builder.ConfigureTestServices(services =>
            {
                services.Configure<NotificationsOptions>(o =>
                {
                    o.EmailEnabled = true;
                    o.SmsEnabled = true;
                    o.MaxAttempts = 5;
                    o.OpsAlertEmails = ["ops@payops.local"];
                });
                services.RemoveAll<IEmailSender>();
                services.RemoveAll<ISmsSender>();
                services.AddSingleton<IEmailSender>(emailSender);
                services.AddSingleton<ISmsSender>(smsSender);
                services.AddAuthentication(o =>
                {
                    o.DefaultScheme = TestAuthHandler.SchemeName;
                    o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
            });
        }
    }
}
