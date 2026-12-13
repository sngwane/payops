using Microsoft.Extensions.Options;
using PayOps.BankFile.Data;

namespace PayOps.Worker.Jobs;

public sealed class OutgoingFileDispatchJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<OutgoingFileDispatchJob> logger)
    : LeasedPeriodicJob(scopeFactory, workerOptions, logger)
{
    protected override string JobName => "OutgoingFileDispatch";
    protected override TimeSpan GetInterval(WorkerOptions options) => TimeSpan.FromSeconds(options.OutgoingDispatchIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var bankRuns = services.GetRequiredService<BankRunService>();
        var count = await bankRuns.DispatchAllApprovedRunsAsync(ct);
        if (count > 0)
            logger.LogInformation("Dispatched {Count} approved bank run(s).", count);
    }
}
