using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayOps.BankFile.Data.Formats;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;

namespace PayOps.BankFile.Data;

public sealed class IncomingBankFileService(
    BankFileDbContext db,
    IBankFileFormat bankFileFormat,
    BusinessCalendar calendar,
    IOptions<BankFileOptions> options)
{
    public async Task<IncomingBankFileResponse> ProcessIncomingFileAsync(
        string fileName,
        string content,
        CancellationToken ct)
    {
        if (fileName.Contains("HSOT", StringComparison.OrdinalIgnoreCase))
            return new IncomingBankFileResponse(null, fileName, "Ignored", "Ignored", null, 0, 0, "HSOT file skipped.");

        var profiles = await db.BankClientProfiles
            .AsNoTracking()
            .Where(p => p.IsActive)
            .ToListAsync(ct);

        var fileType = IncomingBankFileType.Unknown;
        foreach (var profile in profiles)
        {
            var detected = bankFileFormat.DetectIncomingFileType(fileName, profile.ClientIdentifier);
            if (detected is IncomingBankFileType.Ack or IncomingBankFileType.Nack or IncomingBankFileType.Unpaid)
            {
                fileType = detected;
                break;
            }
        }

        if (fileType == IncomingBankFileType.Unknown)
            return new IncomingBankFileResponse(null, fileName, "Unknown", "Ignored", null, 0, 0, "Filename did not match any active bank profile.");

        var sha256 = NedbankBankFileFormat.ComputeSha256(content);
        var existing = await db.BankFiles
            .AsNoTracking()
            .Where(f => f.Sha256Hash == sha256)
            .Select(f => new { f.Id, f.PaymentBatchId })
            .FirstOrDefaultAsync(ct);

        if (existing is not null)
            return new IncomingBankFileResponse(existing.Id, fileName, fileType.ToString(), "Duplicate", existing.PaymentBatchId, 0, 0, "File with identical SHA-256 was already processed.");

        return fileType switch
        {
            IncomingBankFileType.Ack => await ProcessAckAsync(fileName, content, sha256, ct),
            IncomingBankFileType.Nack => await ProcessNackAsync(fileName, content, sha256, ct),
            IncomingBankFileType.Unpaid => await ProcessUnpaidAsync(fileName, content, sha256, ct),
            _ => new IncomingBankFileResponse(null, fileName, "Unknown", "Ignored", null, 0, 0, "Unsupported file type.")
        };
    }

    public async Task<IReadOnlyList<IncomingBankFileResponse>> PollIncomingDirectoryAsync(CancellationToken ct)
    {
        var incomingDir = options.Value.IncomingDirectory;
        if (string.IsNullOrWhiteSpace(incomingDir) || !Directory.Exists(incomingDir))
            return [];

        var archiveDir = options.Value.ArchiveDirectory;
        var results = new List<IncomingBankFileResponse>();

        foreach (var filePath in Directory.EnumerateFiles(incomingDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(filePath);
            if (fileName.Contains("HSOT", StringComparison.OrdinalIgnoreCase))
                continue;

            var content = await File.ReadAllTextAsync(filePath, ct);
            var response = await ProcessIncomingFileAsync(fileName, content, ct);
            results.Add(response);

            if (response.Outcome is "Processed" or "Duplicate" && !string.IsNullOrWhiteSpace(archiveDir))
            {
                Directory.CreateDirectory(archiveDir);
                var archiveName = $"{fileName}{calendar.BusinessToday:yyyyMMdd}";
                var destPath = Path.Combine(archiveDir, archiveName);
                File.Move(filePath, destPath, overwrite: true);
            }
        }

        return results;
    }

    public async Task<int> CheckStaleOutgoingFilesAsync(CancellationToken ct)
    {
        var outgoingDir = options.Value.OutgoingDirectory;
        if (string.IsNullOrWhiteSpace(outgoingDir) || !Directory.Exists(outgoingDir))
            return 0;

        var threshold = calendar.UtcNow.AddMinutes(-Math.Max(1, options.Value.StaleOutgoingMinutes));
        var alertsQueued = 0;

        foreach (var filePath in Directory.EnumerateFiles(outgoingDir))
        {
            var info = new FileInfo(filePath);
            if (info.LastWriteTimeUtc > threshold)
                continue;

            var dedupKey = $"stale-outgoing:{info.Name}:{calendar.BusinessToday:yyyyMMdd}";
            if (await QueueNotificationIfNewAsync(
                NotificationType.OperationsAlert,
                dedupKey,
                null,
                null,
                new { Alert = "StaleOutgoingBankFile", FileName = info.Name, LastWriteUtc = info.LastWriteTimeUtc },
                ct))
            {
                alertsQueued++;
            }
        }

        if (alertsQueued > 0)
            await db.SaveChangesAsync(ct);

        return alertsQueued;
    }

    private async Task<IncomingBankFileResponse> ProcessAckAsync(string fileName, string content, string sha256, CancellationToken ct)
    {
        var parsed = bankFileFormat.ParseAck(content);
        var nowUtc = calendar.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var refs = parsed.Transactions.Select(t => t.BankFileReference).Where(r => r.Length > 0).Distinct().ToList();
        var records = (await db.PaymentRecords
            .Include(r => r.PaymentSummary)
            .Where(r => r.BankFileReference != null && refs.Contains(r.BankFileReference))
            .OrderByDescending(r => r.Id)
            .ToListAsync(ct))
            .GroupBy(r => r.BankFileReference!)
            .ToDictionary(g => g.Key, g => g.First());

        var rejections = (await db.PaymentRejections
            .Where(r => r.BankFileReference != null && refs.Contains(r.BankFileReference))
            .OrderByDescending(r => r.Id)
            .ToListAsync(ct))
            .GroupBy(r => r.BankFileReference!)
            .ToDictionary(g => g.Key, g => g.First());

        var batchId = records.Values.Select(r => r.PaymentSummary.PaymentBatchId).FirstOrDefault(id => id.HasValue)
            ?? rejections.Values.Select(r => r.PaymentBatchId).FirstOrDefault(id => id.HasValue);

        if (batchId.HasValue)
        {
            var batch = await db.PaymentBatches.FirstOrDefaultAsync(b => b.Id == batchId.Value, ct);
            if (batch is not null)
                batch.BatchStatusId = (byte)BatchStatusCode.Ack;
        }

        var updated = 0;
        foreach (var item in parsed.Transactions)
        {
            if (item.Status is null)
                continue;

            if (records.TryGetValue(item.BankFileReference, out var rec))
            {
                rec.TransactionStatusId = (byte)item.Status.Value;
                rec.RejectionReason = item.Status == TransactionStatusCode.Rejected ? item.Reason : null;
                rec.ModifiedDate = nowUtc;
                db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
                {
                    PaymentRecordId = rec.Id,
                    TransactionStatusId = (byte)item.Status.Value,
                    PaymentBatchId = batchId,
                    Reason = string.IsNullOrWhiteSpace(item.Reason) ? null : item.Reason,
                    ChangedDate = nowUtc
                });
                updated++;

                if (item.Status == TransactionStatusCode.Rejected)
                {
                    await QueueNotificationIfNewAsync(
                        NotificationType.RejectionConfirmation,
                        $"ack-reject:{rec.Id}",
                        rec.PaymentSummary.SecondaryClientId,
                        rec.PaymentSummaryId,
                        new { PaymentRecordId = rec.Id, rec.BankFileReference, rec.Amount, Reason = item.Reason },
                        ct);
                }
            }
            else if (rejections.TryGetValue(item.BankFileReference, out var rej))
            {
                rej.TransactionStatusId = (byte)item.Status.Value;
                rej.RejectionReason = item.Status == TransactionStatusCode.Rejected ? item.Reason : null;
                rej.ModifiedDate = nowUtc;
                db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
                {
                    PaymentRecordId = rej.PaymentRecordId,
                    PaymentRejectionId = rej.Id,
                    TransactionStatusId = (byte)item.Status.Value,
                    PaymentBatchId = batchId,
                    Reason = string.IsNullOrWhiteSpace(item.Reason) ? null : item.Reason,
                    ChangedDate = nowUtc
                });
                updated++;
            }
        }

        var bankFile = new Database.Entities.BankFile
        {
            PaymentBatchId = batchId,
            Direction = "Incoming",
            FileType = "Ack",
            FileName = fileName,
            Sha256Hash = sha256,
            Content = content,
            Status = "Processed",
            ProcessedDate = nowUtc,
            CreatedDate = nowUtc
        };
        db.BankFiles.Add(bankFile);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new IncomingBankFileResponse(bankFile.Id, fileName, "Ack", "Processed", batchId, updated, 0, null);
    }

    private async Task<IncomingBankFileResponse> ProcessNackAsync(string fileName, string content, string sha256, CancellationToken ct)
    {
        var parsed = bankFileFormat.ParseNack(content);
        var nowUtc = calendar.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        int? batchId = null;
        if (!string.IsNullOrWhiteSpace(parsed.FileSequenceNumber))
        {
            batchId = await db.PaymentRecords
                .Where(r => r.BankFileReference != null && r.BankFileReference.StartsWith(parsed.FileSequenceNumber))
                .Select(r => r.PaymentSummary.PaymentBatchId)
                .FirstOrDefaultAsync(ct);

            batchId ??= await db.PaymentRejections
                .Where(r => r.BankFileReference != null && r.BankFileReference.StartsWith(parsed.FileSequenceNumber))
                .Select(r => r.PaymentBatchId)
                .FirstOrDefaultAsync(ct);
        }

        var updated = 0;
        if (batchId.HasValue)
        {
            var batch = await db.PaymentBatches
                .Include(b => b.PaymentSummaries)
                    .ThenInclude(s => s.PaymentRecords)
                .Include(b => b.PaymentRejections)
                .FirstOrDefaultAsync(b => b.Id == batchId.Value, ct);

            if (batch is not null)
            {
                batch.BatchStatusId = (byte)BatchStatusCode.Nack;
                batch.Comment = string.IsNullOrWhiteSpace(parsed.Reason) ? "NACK received from bank." : parsed.Reason;

                // Release attached summaries & rejections and revert Transmitted items to Pending for ops review.
                foreach (var summary in batch.PaymentSummaries)
                {
                    summary.PaymentBatchId = null;
                    foreach (var rec in summary.PaymentRecords.Where(r => r.TransactionStatusId == (byte)TransactionStatusCode.Transmitted))
                    {
                        rec.TransactionStatusId = (byte)TransactionStatusCode.Pending;
                        rec.ModifiedDate = nowUtc;
                        db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
                        {
                            PaymentRecordId = rec.Id,
                            TransactionStatusId = (byte)TransactionStatusCode.Pending,
                            PaymentBatchId = batch.Id,
                            Reason = $"NACK: {parsed.Reason}",
                            ChangedDate = nowUtc
                        });
                        updated++;
                    }
                }

                foreach (var rej in batch.PaymentRejections)
                {
                    rej.PaymentBatchId = null;
                    if (rej.TransactionStatusId == (byte)TransactionStatusCode.Transmitted)
                    {
                        rej.TransactionStatusId = (byte)TransactionStatusCode.Pending;
                        rej.ModifiedDate = nowUtc;
                        updated++;
                    }
                }

                await QueueNotificationIfNewAsync(
                    NotificationType.OperationsAlert,
                    $"nack:{batch.Id}:{sha256[..12]}",
                    null,
                    null,
                    new { Alert = "BankFileNack", PaymentBatchId = batch.Id, batch.FileName, parsed.Reason },
                    ct);
            }
        }

        var bankFile = new Database.Entities.BankFile
        {
            PaymentBatchId = batchId,
            Direction = "Incoming",
            FileType = "Nack",
            FileName = fileName,
            Sha256Hash = sha256,
            Content = content,
            Status = "Processed",
            ErrorMessage = string.IsNullOrWhiteSpace(parsed.Reason) ? null : parsed.Reason,
            ProcessedDate = nowUtc,
            CreatedDate = nowUtc
        };
        db.BankFiles.Add(bankFile);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new IncomingBankFileResponse(bankFile.Id, fileName, "Nack", "Processed", batchId, updated, 0, parsed.Reason);
    }

    private async Task<IncomingBankFileResponse> ProcessUnpaidAsync(string fileName, string content, string sha256, CancellationToken ct)
    {
        var parsed = bankFileFormat.ParseUnpaid(content);
        var nowUtc = calendar.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var actionable = parsed.Transactions.Where(t => !t.IsRedirect).ToList();
        var refs = actionable.Select(t => t.BankFileReference).Distinct().ToList();

        var records = (await db.PaymentRecords
            .Include(r => r.PaymentSummary)
                .ThenInclude(s => s.SecondaryClient)
            .Include(r => r.PaymentRejection)
            .Where(r => r.BankFileReference != null && refs.Contains(r.BankFileReference))
            .OrderByDescending(r => r.Id)
            .ToListAsync(ct))
            .GroupBy(r => r.BankFileReference!)
            .ToDictionary(g => g.Key, g => g.First());

        var primaryClientIds = records.Values
            .Select(r => r.PaymentSummary.SecondaryClient.PrimaryClientId)
            .Distinct()
            .ToList();

        var nominatedAccounts = await db.ClientBankAccounts
            .AsNoTracking()
            .Where(a => a.IsActive && a.AccountTypeId == (byte)AccountTypeCode.Nominated && primaryClientIds.Contains(a.PrimaryClientId))
            .GroupBy(a => a.PrimaryClientId)
            .ToDictionaryAsync(g => g.Key, g => g.First(), ct);

        var updated = 0;
        var rejectionsCreated = 0;
        int? batchId = null;

        foreach (var item in actionable)
        {
            if (!records.TryGetValue(item.BankFileReference, out var rec))
                continue;

            batchId ??= rec.PaymentSummary.PaymentBatchId;
            var reasonText = string.IsNullOrWhiteSpace(item.ReasonCode)
                ? item.Reason
                : $"{item.ReasonCode}: {item.Reason}".Trim();

            rec.TransactionStatusId = (byte)TransactionStatusCode.Rejected;
            rec.RejectionReason = reasonText;
            rec.ModifiedDate = nowUtc;
            updated++;

            db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
            {
                PaymentRecordId = rec.Id,
                TransactionStatusId = (byte)TransactionStatusCode.Rejected,
                PaymentBatchId = rec.PaymentSummary.PaymentBatchId,
                Reason = reasonText,
                ChangedDate = nowUtc
            });

            if (rec.PaymentRejection is null)
            {
                var pcId = rec.PaymentSummary.SecondaryClient.PrimaryClientId;
                nominatedAccounts.TryGetValue(pcId, out var refundAccount);

                db.PaymentRejections.Add(new PaymentRejection
                {
                    PaymentRecordId = rec.Id,
                    ServiceTypeId = rec.PaymentSummary.ServiceTypeId,
                    AccountName = !string.IsNullOrWhiteSpace(rec.PaymentSummary.RejectionAccountName)
                        ? rec.PaymentSummary.RejectionAccountName
                        : refundAccount?.AccountName ?? $"{rec.Surname} {rec.FirstName}".Trim(),
                    BranchCode = !string.IsNullOrWhiteSpace(rec.PaymentSummary.RejectionBranchCode)
                        ? rec.PaymentSummary.RejectionBranchCode
                        : refundAccount?.BranchCode ?? rec.BranchCode,
                    AccountNumber = !string.IsNullOrWhiteSpace(rec.PaymentSummary.RejectionAccountNumber)
                        ? rec.PaymentSummary.RejectionAccountNumber
                        : refundAccount?.AccountNumber ?? rec.AccountNumber,
                    Amount = rec.Amount,
                    BankReference = rec.BankReference,
                    TransactionStatusId = (byte)TransactionStatusCode.PendingUnreconciled,
                    RejectionReason = reasonText,
                    CreatedDate = nowUtc
                });
                rejectionsCreated++;
            }

            await QueueNotificationIfNewAsync(
                NotificationType.RejectionConfirmation,
                $"unpaid:{rec.Id}",
                rec.PaymentSummary.SecondaryClientId,
                rec.PaymentSummaryId,
                new { PaymentRecordId = rec.Id, rec.BankFileReference, rec.Amount, Reason = reasonText },
                ct);
        }

        var bankFile = new Database.Entities.BankFile
        {
            PaymentBatchId = batchId,
            Direction = "Incoming",
            FileType = "Unpaid",
            FileName = fileName,
            Sha256Hash = sha256,
            Content = content,
            Status = "Processed",
            ProcessedDate = nowUtc,
            CreatedDate = nowUtc
        };
        db.BankFiles.Add(bankFile);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new IncomingBankFileResponse(bankFile.Id, fileName, "Unpaid", "Processed", batchId, updated, rejectionsCreated, null);
    }

    private async Task<bool> QueueNotificationIfNewAsync(
        NotificationType type,
        string deduplicationKey,
        int? secondaryClientId,
        int? paymentSummaryId,
        object payload,
        CancellationToken ct)
    {
        var exists = await db.NotificationMessages.AnyAsync(n => n.DeduplicationKey == deduplicationKey, ct)
            || db.NotificationMessages.Local.Any(n => n.DeduplicationKey == deduplicationKey);
        if (exists)
            return false;

        db.NotificationMessages.Add(new NotificationMessage
        {
            Type = type,
            Status = NotificationMessageStatus.Pending,
            DeduplicationKey = deduplicationKey,
            SecondaryClientId = secondaryClientId,
            PaymentSummaryId = paymentSummaryId,
            PayloadJson = JsonSerializer.Serialize(payload),
            CreatedDate = calendar.UtcNow
        });
        return true;
    }
}
