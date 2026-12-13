namespace PayOps.Database.Entities;

/// <summary>Bank file header settings and file sequence counters per bank profile.</summary>
public class BankClientProfile
{
    public int Id { get; set; }
    public int? LegacyId { get; set; }
    public int BankId { get; set; }
    public string ClientProfileNumber { get; set; } = string.Empty;
    public string ClientIdentifier { get; set; } = string.Empty;
    public long RunningSequence { get; set; }
    public int DailySequence { get; set; }
    public string? NominatedAccountNumber { get; set; }
    public string? ChargesAccountNumber { get; set; }
    public string EnvironmentPrefix { get; set; } = "T";
    public DateTime? LastUpdatedDate { get; set; }
    public bool IsActive { get; set; } = true;
    public byte[] RowVersion { get; set; } = [];

    public Bank Bank { get; set; } = null!;
}
