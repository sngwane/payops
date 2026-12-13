using Microsoft.Extensions.Options;
using PayOps.BankFile.Data;

namespace PayOps.Worker.Jobs;

public sealed class IncomingFilePollingJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<IncomingFilePollingJob> logger)
    : LeasedPeriodicJob(scopeFactory, workerOptions, logger)
{
    protected override string JobName => "IncomingFilePolling";
    protected override TimeSpan GetInterval(WorkerOptions options) => TimeSpan.FromSeconds(options.IncomingPollIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var incoming = services.GetRequiredService<IncomingBankFileService>();
        var results = await incoming.PollIncomingDirectoryAsync(ct);
        if (results.Count > 0)
            logger.LogInformation("Polled incoming bank directory: {Count} file(s) handled.", results.Count);
    }
}
