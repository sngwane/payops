namespace PayOps.Database.Entities;

/// <summary>Audit copy of an outgoing payment file or an incoming bank reply (ACK/NACK/Unpaid).</summary>
public class BankFile
{
    public long Id { get; set; }
    public int? PaymentBatchId { get; set; }

    /// <summary>Outgoing or Incoming.</summary>
    public string Direction { get; set; } = string.Empty;

    /// <summary>Payment, Ack, Nack, or Unpaid.</summary>
    public string FileType { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;

    /// <summary>Hex-encoded SHA-256 of Content; unique so an incoming reply is never processed twice.</summary>
    public string Sha256Hash { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;

    /// <summary>Created, Written, Processed, or Failed.</summary>
    public string Status { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public DateTime? ProcessedDate { get; set; }
    public DateTime CreatedDate { get; set; }

    public PaymentBatch? PaymentBatch { get; set; }
}
