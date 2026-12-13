using Microsoft.Extensions.Options;
using PayOps.BankFile.Data;

namespace PayOps.Worker.Jobs;

public sealed class OutgoingQueueWatcherJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<OutgoingQueueWatcherJob> logger)
    : LeasedPeriodicJob(scopeFactory, workerOptions, logger)
{
    protected override string JobName => "OutgoingQueueWatcher";
    protected override TimeSpan GetInterval(WorkerOptions options) => TimeSpan.FromSeconds(options.OutgoingWatcherIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var incoming = services.GetRequiredService<IncomingBankFileService>();
        var alerts = await incoming.CheckStaleOutgoingFilesAsync(ct);
        if (alerts > 0)
            logger.LogWarning("Queued {Count} stale outgoing bank file alert(s).", alerts);
    }
}
