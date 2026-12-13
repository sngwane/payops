using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PayOps.Database.Entities;

namespace PayOps.Database.Configurations;

public class BankConfiguration : IEntityTypeConfiguration<Bank>
{
    public void Configure(EntityTypeBuilder<Bank> builder)
    {
        builder.ToTable(nameof(Bank));
        builder.Property(e => e.Code).HasMaxLength(20);
        builder.Property(e => e.Name).HasMaxLength(100);
        builder.Property(e => e.IsActive).HasDefaultValue(true);
        builder.HasIndex(e => e.Code).IsUnique();
    }
}

public class BankClientProfileConfiguration : IEntityTypeConfiguration<BankClientProfile>
{
    public void Configure(EntityTypeBuilder<BankClientProfile> builder)
    {
        builder.ToTable(nameof(BankClientProfile));
        builder.Property(e => e.ClientProfileNumber).HasMaxLength(20);
        builder.Property(e => e.ClientIdentifier).HasMaxLength(10);
        builder.Property(e => e.NominatedAccountNumber).HasMaxLength(20);
        builder.Property(e => e.ChargesAccountNumber).HasMaxLength(20);
        builder.Property(e => e.EnvironmentPrefix).HasMaxLength(5).HasDefaultValue("T");
        builder.Property(e => e.IsActive).HasDefaultValue(true);
        builder.Property(e => e.RowVersion).IsRowVersion();
        builder.HasIndex(e => new { e.BankId, e.ClientProfileNumber }).IsUnique();
        builder.HasOne(e => e.Bank).WithMany().HasForeignKey(e => e.BankId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class BankFileConfiguration : IEntityTypeConfiguration<BankFile>
{
    public void Configure(EntityTypeBuilder<BankFile> builder)
    {
        builder.ToTable(nameof(BankFile));
        builder.Property(e => e.Direction).HasMaxLength(20);
        builder.Property(e => e.FileType).HasMaxLength(20);
        builder.Property(e => e.FileName).HasMaxLength(255);
        builder.Property(e => e.Sha256Hash).HasMaxLength(64);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.ErrorMessage).HasMaxLength(1000);
        builder.Property(e => e.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
        builder.HasIndex(e => e.Sha256Hash).IsUnique();
        builder.HasIndex(e => new { e.Direction, e.FileType, e.CreatedDate });
        builder.HasOne(e => e.PaymentBatch).WithMany(b => b.BankFiles).HasForeignKey(e => e.PaymentBatchId).OnDelete(DeleteBehavior.Restrict);
    }
}
