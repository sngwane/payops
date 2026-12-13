using Microsoft.EntityFrameworkCore;
using PayOps.Database.Entities;

namespace PayOps.BankFile.Data;

/// <summary>
/// Distributed mutex backed by dbo.JobLease (with RowVersion optimistic concurrency)
/// so only one PayOps.Worker instance runs a given scheduled job at a time.
/// </summary>
public sealed class JobLeaseService(BankFileDbContext db, BusinessCalendar calendar)
{
    public async Task<bool> TryAcquireAsync(string jobName, string owner, TimeSpan duration, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = calendar.UtcNow;
        var lease = await db.JobLeases.FirstOrDefaultAsync(l => l.JobName == jobName, ct);
        if (lease is null)
        {
            db.JobLeases.Add(new JobLease
            {
                JobName = jobName,
                Owner = owner,
                LeaseUntil = now.Add(duration)
            });
        }
        else if (lease.LeaseUntil is not null && lease.LeaseUntil > now && !string.Equals(lease.Owner, owner, StringComparison.Ordinal))
        {
            return false;
        }
        else
        {
            lease.Owner = owner;
            lease.LeaseUntil = now.Add(duration);
        }

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another worker inserted or updated the same JobLease row concurrently.
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task ReleaseAsync(string jobName, string owner, CancellationToken ct)
    {
        var now = calendar.UtcNow;
        var lease = await db.JobLeases.FirstOrDefaultAsync(l => l.JobName == jobName && l.Owner == owner, ct);
        if (lease is null)
            return;

        lease.LeaseUntil = now;
        lease.LastRunDate = now;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
        }
    }
}
