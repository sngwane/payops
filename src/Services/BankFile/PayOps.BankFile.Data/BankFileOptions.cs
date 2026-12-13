namespace PayOps.BankFile.Data;

public sealed class BankFileOptions
{
    public const string SectionName = "BankFile";

    /// <summary>Business timezone used for payment-date cutoffs, filenames, and daily sequence resets.</summary>
    public string TimeZone { get; set; } = "Africa/Johannesburg";

    /// <summary>Folder where outgoing bank files are written. When blank, files are only persisted in dbo.BankFile.</summary>
    public string? OutgoingDirectory { get; set; }

    /// <summary>Folder polled for incoming ACK/NACK/Unpaid bank reply files.</summary>
    public string? IncomingDirectory { get; set; }

    /// <summary>Folder where processed incoming bank files are archived.</summary>
    public string? ArchiveDirectory { get; set; }

    /// <summary>Minutes an outgoing file may sit uncollected before an ops alert is queued.</summary>
    public int StaleOutgoingMinutes { get; set; } = 30;
}
