using PayOps.Database.Lookups;

namespace PayOps.BankFile.Data.Formats;

public enum IncomingBankFileType
{
    Unknown,
    Ignored,
    Ack,
    Nack,
    Unpaid
}

public sealed record OutgoingBankProfileInfo(
    string ClientProfileNumber,
    string ClientIdentifier,
    string EnvironmentPrefix,
    long RunningSequence,
    int DailySequence,
    string NominatedAccountNumber,
    string ChargesAccountNumber);

public sealed record OutgoingPaymentItem(
    long RecordId,
    bool IsRejection,
    string BranchCode,
    string AccountNumber,
    decimal Amount,
    DateOnly ActionDate,
    string BankReference,
    string AccountHolderName,
    ServiceTypeCode ServiceType,
    string? ClientNominatedAccount,
    string? ClientChargesAccount);

public sealed record OutgoingTransactionMapping(long RecordId, bool IsRejection, string BankFileReference);

public sealed record GeneratedBankFile(
    string FileName,
    string FileSequenceNumber,
    string Content,
    string Sha256Hash,
    IReadOnlyList<OutgoingTransactionMapping> Mappings);

public sealed record ParsedAckTransaction(
    string BankFileReference,
    TransactionStatusCode? Status,
    string RawStatus,
    string Reason);

public sealed record ParsedAckFile(
    string FileSequenceNumber,
    string FileStatus,
    string TrailerReason,
    IReadOnlyList<ParsedAckTransaction> Transactions);

public sealed record ParsedNackFile(
    string FileSequenceNumber,
    string FileStatus,
    string Reason);

public sealed record ParsedUnpaidTransaction(
    string BankFileReference,
    string Status,
    bool IsRedirect,
    string Reason,
    string ReasonCode,
    string OriginalAccountNumber,
    decimal Amount);

public sealed record ParsedUnpaidFile(IReadOnlyList<ParsedUnpaidTransaction> Transactions);

public interface IBankFileFormat
{
    string BankCode { get; }
    GeneratedBankFile BuildOutgoingFile(OutgoingBankProfileInfo profile, DateOnly businessDate, IReadOnlyList<OutgoingPaymentItem> items);
    IncomingBankFileType DetectIncomingFileType(string fileName, string clientIdentifier);
    ParsedAckFile ParseAck(string content);
    ParsedNackFile ParseNack(string content);
    ParsedUnpaidFile ParseUnpaid(string content);
}
