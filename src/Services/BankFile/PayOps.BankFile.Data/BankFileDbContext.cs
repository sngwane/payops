using Microsoft.EntityFrameworkCore;
using PayOps.Database;
using PayOps.Database.Configurations;
using PayOps.Database.Entities;

namespace PayOps.BankFile.Data;

/// <summary>
/// Bank File API and PayOps.Worker view of the shared PayOps database.
/// Maps only the tables needed for bank runs, bank files, profiles, holidays, notifications, and job leases.
/// Schema changes always go through <see cref="PayOpsDbContext"/>.
/// </summary>
public class BankFileDbContext(DbContextOptions<BankFileDbContext> options) : DbContext(options)
{
    private static readonly HashSet<Type> IncludedConfigurations =
    [
        typeof(BatchStatusConfiguration), typeof(ReconStatusConfiguration), typeof(TransactionStatusConfiguration),
        typeof(ServiceTypeConfiguration), typeof(AccountTypeConfiguration), typeof(ApprovalStatusConfiguration),
        typeof(AppUserConfiguration), typeof(PrimaryClientConfiguration), typeof(SecondaryClientConfiguration),
        typeof(ClientBankAccountConfiguration), typeof(BankConfiguration), typeof(BankClientProfileConfiguration),
        typeof(BankFileConfiguration), typeof(PaymentBatchConfiguration), typeof(PaymentSummaryConfiguration),
        typeof(PaymentRecordConfiguration), typeof(PaymentRejectionConfiguration),
        typeof(PaymentRecordStatusHistoryConfiguration), typeof(PublicHolidayConfiguration),
        typeof(NotificationMessageConfiguration), typeof(JobLeaseConfiguration)
    ];

    public DbSet<Bank> Banks => Set<Bank>();
    public DbSet<BankClientProfile> BankClientProfiles => Set<BankClientProfile>();
    public DbSet<Database.Entities.BankFile> BankFiles => Set<Database.Entities.BankFile>();
    public DbSet<PaymentBatch> PaymentBatches => Set<PaymentBatch>();
    public DbSet<PaymentSummary> PaymentSummaries => Set<PaymentSummary>();
    public DbSet<PaymentRecord> PaymentRecords => Set<PaymentRecord>();
    public DbSet<PaymentRejection> PaymentRejections => Set<PaymentRejection>();
    public DbSet<PaymentRecordStatusHistory> PaymentRecordStatusHistories => Set<PaymentRecordStatusHistory>();
    public DbSet<PrimaryClient> PrimaryClients => Set<PrimaryClient>();
    public DbSet<SecondaryClient> SecondaryClients => Set<SecondaryClient>();
    public DbSet<ClientBankAccount> ClientBankAccounts => Set<ClientBankAccount>();
    public DbSet<PublicHoliday> PublicHolidays => Set<PublicHoliday>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<NotificationMessage> NotificationMessages => Set<NotificationMessage>();
    public DbSet<JobLease> JobLeases => Set<JobLease>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        => PayOpsConventions.Apply(configurationBuilder);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.ApplyConfigurationsFromAssembly(typeof(PayOpsDbContext).Assembly, IncludedConfigurations.Contains);
}
