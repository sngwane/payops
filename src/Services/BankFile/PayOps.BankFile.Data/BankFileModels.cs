using PayOps.Database.Lookups;

namespace PayOps.BankFile.Data;

public sealed record StaffIdentity(Guid ExternalId, string Username, string? Email, string? FirstName, string? LastName)
{
    public static readonly StaffIdentity BankWorker = new(
        new Guid("b4a7f210-8e39-4a62-9c10-202600000001"),
        "bank.worker",
        null,
        "PayOps",
        "Worker");
}

public enum BankFileFailureKind
{
    NotFound,
    Validation,
    Conflict,
    Forbidden
}

public sealed record BankFileResult<T>(T? Value, BankFileFailureKind? Failure, string? Error)
{
    public bool IsSuccess => Failure is null;
    public static BankFileResult<T> Ok(T value) => new(value, null, null);
    public static BankFileResult<T> Fail(BankFileFailureKind failure, string error) => new(default, failure, error);
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

public sealed record BankRunListItem(
    int Id,
    int BankId,
    string BankName,
    string Reference,
    string Name,
    DateTime RunDate,
    int TotalRecords,
    decimal TotalValue,
    BatchStatusCode BatchStatus,
    ApprovalStatusCode ApprovalStatus,
    string? FileName,
    string CreatedBy,
    string? ApprovedBy,
    DateTime? ApprovedDate,
    string? RejectedBy,
    DateTime? RejectedDate,
    string? RejectedReason,
    DateTime CreatedDate,
    DateTime? ProcessedDate,
    string RowVersion);

public sealed record BankRunBatchItem(
    int PaymentSummaryId,
    string Reference,
    string SecondaryClientName,
    DateOnly PaymentDate,
    ServiceTypeCode ServiceType,
    ReconStatusCode ReconStatus,
    int RecordCount,
    decimal TotalAmount);

public sealed record BankRunRejectionItem(
    long PaymentRejectionId,
    long PaymentRecordId,
    string AccountName,
    string BranchCode,
    string AccountNumber,
    decimal Amount,
    ServiceTypeCode? ServiceType,
    TransactionStatusCode Status);

public sealed record BankFileSummaryDto(
    long Id,
    int? PaymentBatchId,
    string Direction,
    string FileType,
    string FileName,
    string Sha256Hash,
    string Status,
    string? ErrorMessage,
    DateTime? ProcessedDate,
    DateTime CreatedDate);

public sealed record BankRunDetail(
    BankRunListItem Run,
    IReadOnlyList<BankRunBatchItem> Batches,
    IReadOnlyList<BankRunRejectionItem> Rejections,
    IReadOnlyList<BankFileSummaryDto> Files);

public sealed record CreateDraftRunRequest(int? BankId, string? Comment);

public sealed record ApproveRunRequest(string? RowVersion, string? Comment);

public sealed record RejectRunRequest(string Reason, string? RowVersion);

public sealed record BankFileDownload(long Id, string FileName, string Content, string Sha256Hash);

public sealed record IncomingBankFileRequest(string FileName, string Content);

public sealed record IncomingBankFileResponse(
    long? BankFileId,
    string FileName,
    string FileType,
    string Outcome,
    int? PaymentBatchId,
    int RecordsUpdated,
    int RejectionsCreated,
    string? Message);

public sealed record BankProfileDto(
    int Id,
    int BankId,
    string BankName,
    string ClientProfileNumber,
    string ClientIdentifier,
    long RunningSequence,
    int DailySequence,
    string? NominatedAccountNumber,
    string? ChargesAccountNumber,
    string EnvironmentPrefix,
    DateTime? LastUpdatedDate,
    bool IsActive,
    string RowVersion);

public sealed record CreateBankProfileRequest(
    int BankId,
    string ClientProfileNumber,
    string ClientIdentifier,
    string? NominatedAccountNumber,
    string? ChargesAccountNumber,
    string? EnvironmentPrefix,
    long RunningSequence = 0,
    int DailySequence = 0,
    bool IsActive = true);

public sealed record UpdateBankProfileRequest(
    string ClientProfileNumber,
    string ClientIdentifier,
    string? NominatedAccountNumber,
    string? ChargesAccountNumber,
    string? EnvironmentPrefix,
    bool IsActive,
    string? RowVersion);
