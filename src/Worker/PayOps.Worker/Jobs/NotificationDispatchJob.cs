using Microsoft.Extensions.Options;
using PayOps.Notifications.Data;

namespace PayOps.Worker.Jobs;

/// <summary>Drains due Pending rows from dbo.NotificationMessage under the NotificationDispatch JobLease.</summary>
public sealed class NotificationDispatchJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<NotificationDispatchJob> logger)
    : LeasedPeriodicJob(scopeFactory, workerOptions, logger)
{
    protected override string JobName => "NotificationDispatch";
    protected override TimeSpan GetInterval(WorkerOptions options) => TimeSpan.FromSeconds(Math.Max(5, options.NotificationDispatchIntervalSeconds));

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var dispatcher = services.GetRequiredService<NotificationDispatchService>();
        var summary = await dispatcher.DispatchPendingAsync(ct);
        if (summary.Processed > 0)
        {
            logger.LogInformation(
                "Notification dispatch processed {Processed} message(s): {Sent} sent, {Retried} scheduled for retry, {Failed} failed.",
                summary.Processed, summary.Sent, summary.Retried, summary.Failed);
        }
    }
}
