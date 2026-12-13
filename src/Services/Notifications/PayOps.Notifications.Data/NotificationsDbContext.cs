using Microsoft.EntityFrameworkCore;
using PayOps.Database;
using PayOps.Database.Configurations;
using PayOps.Database.Entities;

namespace PayOps.Notifications.Data;

/// <summary>
/// Notifications API and outbox dispatcher view of the shared PayOps database.
/// Never owns migrations (schema changes go through <see cref="PayOpsDbContext"/>).
/// </summary>
public class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    private static readonly HashSet<Type> IncludedConfigurations =
    [
        typeof(BatchStatusConfiguration), typeof(ReconStatusConfiguration), typeof(TransactionStatusConfiguration),
        typeof(ServiceTypeConfiguration), typeof(ApprovalStatusConfiguration), typeof(AppUserConfiguration),
        typeof(PrimaryClientConfiguration), typeof(SecondaryClientConfiguration), typeof(BankConfiguration),
        typeof(PaymentBatchConfiguration), typeof(PaymentSummaryConfiguration),
        typeof(BatchContactConfiguration), typeof(ClientContactConfiguration),
        typeof(NotificationMessageConfiguration), typeof(NotificationDeliveryAttemptConfiguration),
        typeof(JobLeaseConfiguration)
    ];

    public DbSet<NotificationMessage> NotificationMessages => Set<NotificationMessage>();
    public DbSet<NotificationDeliveryAttempt> NotificationDeliveryAttempts => Set<NotificationDeliveryAttempt>();
    public DbSet<BatchContact> BatchContacts => Set<BatchContact>();
    public DbSet<ClientContact> ClientContacts => Set<ClientContact>();
    public DbSet<PaymentSummary> PaymentSummaries => Set<PaymentSummary>();
    public DbSet<SecondaryClient> SecondaryClients => Set<SecondaryClient>();
    public DbSet<PrimaryClient> PrimaryClients => Set<PrimaryClient>();
    public DbSet<JobLease> JobLeases => Set<JobLease>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => PayOpsConventions.Apply(configurationBuilder);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.ApplyConfigurationsFromAssembly(typeof(PayOpsDbContext).Assembly, IncludedConfigurations.Contains);
}
