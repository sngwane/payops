using Microsoft.Extensions.Options;
using PayOps.BankFile.Data;

namespace PayOps.Worker.Jobs;

/// <summary>
/// Periodic background job guarded by dbo.JobLease so multiple worker instances never run the same job simultaneously.
/// </summary>
public abstract class LeasedPeriodicJob(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> workerOptions,
    ILogger logger) : BackgroundService
{
    private readonly string _owner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}"[..Math.Min(64, $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}".Length)];

    protected abstract string JobName { get; }
    protected abstract TimeSpan GetInterval(WorkerOptions options);
    protected abstract Task RunOnceAsync(IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!workerOptions.Value.Enabled)
        {
            logger.LogInformation("Worker disabled; skipping {JobName}.", JobName);
            return;
        }

        var interval = GetInterval(workerOptions.Value);
        if (interval <= TimeSpan.Zero)
            interval = TimeSpan.FromSeconds(60);

        using var timer = new PeriodicTimer(interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            await ExecuteTickAsync(stoppingToken);
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task ExecuteTickAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var leases = scope.ServiceProvider.GetRequiredService<JobLeaseService>();
        var duration = TimeSpan.FromSeconds(Math.Max(10, workerOptions.Value.LeaseDurationSeconds));

        if (!await leases.TryAcquireAsync(JobName, _owner, duration, ct))
        {
            logger.LogDebug("Skipping {JobName}: lease held by another worker.", JobName);
            return;
        }

        try
        {
            await RunOnceAsync(scope.ServiceProvider, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error in {JobName}.", JobName);
        }
        finally
        {
            await leases.ReleaseAsync(JobName, _owner, CancellationToken.None);
        }
    }
}
