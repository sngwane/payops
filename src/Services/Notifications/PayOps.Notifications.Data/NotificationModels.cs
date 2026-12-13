using PayOps.Database.Lookups;

namespace PayOps.Notifications.Data;

public enum NotificationFailureKind
{
    NotFound,
    Validation,
    Conflict
}

public sealed record NotificationResult<T>(T? Value, NotificationFailureKind? Failure, string? Error)
{
    public bool IsSuccess => Failure is null;
    public static NotificationResult<T> Ok(T value) => new(value, null, null);
    public static NotificationResult<T> Fail(NotificationFailureKind failure, string error) => new(default, failure, error);
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize);

public sealed record NotificationListItem(
    long Id,
    NotificationType Type,
    NotificationMessageStatus Status,
    string DeduplicationKey,
    int? SecondaryClientId,
    string? SecondaryClientName,
    int? PaymentSummaryId,
    int Attempts,
    DateTime? NextAttemptDate,
    string? LastError,
    DateTime CreatedDate,
    DateTime? SentDate,
    string RowVersion);

public sealed record DeliveryAttemptDto(
    long Id,
    string Channel,
    string Recipient,
    string? Subject,
    bool Succeeded,
    string? ErrorMessage,
    DateTime AttemptedDate);

public sealed record NotificationDetail(
    NotificationListItem Message,
    string PayloadJson,
    IReadOnlyList<DeliveryAttemptDto> Attempts);

public sealed record RetryNotificationRequest(string? RowVersion);

public sealed record SendTestNotificationRequest(string? Subject, string? Message);

public sealed record ClientContactDto(
    int Id,
    int SecondaryClientId,
    ContactPurpose Purpose,
    string Name,
    string? Email,
    string? CellNumber,
    bool IsActive,
    DateTime CreatedDate,
    string RowVersion);

public sealed record CreateClientContactRequest(
    ContactPurpose Purpose,
    string Name,
    string? Email,
    string? CellNumber);

public sealed record UpdateClientContactRequest(
    ContactPurpose Purpose,
    string Name,
    string? Email,
    string? CellNumber,
    bool IsActive,
    string? RowVersion);

public sealed record DispatchBatchSummary(int Processed, int Sent, int Retried, int Failed);
