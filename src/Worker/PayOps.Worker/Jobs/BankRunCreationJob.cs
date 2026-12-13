using Microsoft.Extensions.Options;
using PayOps.BankFile.Data;

namespace PayOps.Worker.Jobs;

public sealed class BankRunCreationJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger<BankRunCreationJob> logger)
    : LeasedPeriodicJob(scopeFactory, workerOptions, logger)
{
    protected override string JobName => "BankRunCreation";
    protected override TimeSpan GetInterval(WorkerOptions options) => TimeSpan.FromSeconds(options.BankRunCreationIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken ct)
    {
        var bankRuns = services.GetRequiredService<BankRunService>();
        var result = await bankRuns.CreateDraftRunAsync(new CreateDraftRunRequest(null, "Auto-created by PayOps.Worker"), StaffIdentity.BankWorker, ct);
        if (!result.IsSuccess)
            logger.LogWarning("Draft bank run creation skipped: {Error}", result.Error);
        else if (result.Value is not null)
            logger.LogInformation("Created draft bank run {RunId} ({Reference}) with {Records} records.", result.Value.Run.Id, result.Value.Run.Reference, result.Value.Run.TotalRecords);
    }
}
