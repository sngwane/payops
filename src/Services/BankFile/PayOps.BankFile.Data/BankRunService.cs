using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PayOps.BankFile.Data.Formats;
using PayOps.Database.Entities;
using PayOps.Database.Lookups;

namespace PayOps.BankFile.Data;

public sealed class BankRunService(
    BankFileDbContext db,
    IBankFileFormat bankFileFormat,
    BusinessCalendar calendar,
    IOptions<BankFileOptions> options)
{
    public async Task<PagedResult<BankRunListItem>> ListRunsAsync(
        BatchStatusCode? batchStatus,
        ApprovalStatusCode? approvalStatus,
        int? bankId,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.PaymentBatches
            .AsNoTracking()
            .Include(b => b.Bank)
            .Include(b => b.CreatedByUser)
            .Include(b => b.ApprovedByUser)
            .Include(b => b.RejectedByUser)
            .AsQueryable();

        if (batchStatus.HasValue)
            query = query.Where(b => b.BatchStatusId == (byte)batchStatus.Value);
        if (approvalStatus.HasValue)
            query = query.Where(b => b.ApprovalStatusId == (byte)approvalStatus.Value);
        if (bankId.HasValue)
            query = query.Where(b => b.BankId == bankId.Value);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(b => b.CreatedDate)
            .ThenByDescending(b => b.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<BankRunListItem>(items.Select(ToListItem).ToList(), total, page, pageSize);
    }

    public async Task<BankRunDetail?> GetRunAsync(int id, CancellationToken ct)
    {
        var batch = await db.PaymentBatches
            .AsNoTracking()
            .Include(b => b.Bank)
            .Include(b => b.CreatedByUser)
            .Include(b => b.ApprovedByUser)
            .Include(b => b.RejectedByUser)
            .Include(b => b.PaymentSummaries)
                .ThenInclude(s => s.SecondaryClient)
            .Include(b => b.PaymentRejections)
            .Include(b => b.BankFiles)
            .FirstOrDefaultAsync(b => b.Id == id, ct);

        if (batch is null)
            return null;

        var batches = batch.PaymentSummaries
            .OrderBy(s => s.Id)
            .Select(s => new BankRunBatchItem(
                s.Id,
                s.UniqueReference,
                s.SecondaryClient.Name,
                s.PaymentDate,
                (ServiceTypeCode)s.ServiceTypeId,
                (ReconStatusCode)s.ReconStatusId,
                s.TotalRecords,
                s.TotalValue))
            .ToList();

        var rejections = batch.PaymentRejections
            .OrderBy(r => r.Id)
            .Select(r => new BankRunRejectionItem(
                r.Id,
                r.PaymentRecordId,
                r.AccountName,
                r.BranchCode,
                r.AccountNumber,
                r.Amount,
                r.ServiceTypeId.HasValue ? (ServiceTypeCode)r.ServiceTypeId.Value : null,
                (TransactionStatusCode)r.TransactionStatusId))
            .ToList();

        var files = batch.BankFiles
            .OrderByDescending(f => f.CreatedDate)
            .Select(f => new BankFileSummaryDto(
                f.Id, f.PaymentBatchId, f.Direction, f.FileType, f.FileName,
                f.Sha256Hash, f.Status, f.ErrorMessage, f.ProcessedDate, f.CreatedDate))
            .ToList();

        return new BankRunDetail(ToListItem(batch), batches, rejections, files);
    }

    public async Task<BankFileResult<BankRunDetail?>> CreateDraftRunAsync(
        CreateDraftRunRequest request,
        StaffIdentity actor,
        CancellationToken ct)
    {
        var bankId = request.BankId;
        if (bankId is null)
        {
            bankId = await db.BankClientProfiles
                .AsNoTracking()
                .Where(p => p.IsActive)
                .OrderBy(p => p.Id)
                .Select(p => (int?)p.BankId)
                .FirstOrDefaultAsync(ct);

            if (bankId is null)
                return BankFileResult<BankRunDetail?>.Fail(BankFileFailureKind.Validation, "No active BankClientProfile is configured.");
        }
        else if (!await db.Banks.AnyAsync(b => b.Id == bankId.Value, ct))
        {
            return BankFileResult<BankRunDetail?>.Fail(BankFileFailureKind.NotFound, $"Bank {bankId.Value} not found.");
        }

        var todaySast = calendar.BusinessToday;
        var nowUtc = calendar.UtcNow;

        var eligibleSummaries = await db.PaymentSummaries
            .Include(s => s.SecondaryClient)
                .ThenInclude(sc => sc.PrimaryClient)
            .Include(s => s.PaymentRecords)
            .Where(s =>
                s.PaymentBatchId == null &&
                !s.IsOnHold &&
                s.PaymentDate <= todaySast &&
                (s.ReconStatusId == (byte)ReconStatusCode.Reconciled || s.SecondaryClient.PrimaryClient.AutoProcess) &&
                s.PaymentRecords.Any(r => r.TransactionStatusId == (byte)TransactionStatusCode.Pending))
            .OrderBy(s => s.PaymentDate)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);

        var eligibleRejections = await db.PaymentRejections
            .Where(r =>
                r.PaymentBatchId == null &&
                r.TransactionStatusId == (byte)TransactionStatusCode.Pending)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        if (eligibleSummaries.Count == 0 && eligibleRejections.Count == 0)
            return BankFileResult<BankRunDetail?>.Ok(null);

        var user = await EnsureUserAsync(actor, ct);

        var pendingRecordsCount = eligibleSummaries.Sum(s => s.PaymentRecords.Count(r => r.TransactionStatusId == (byte)TransactionStatusCode.Pending));
        var pendingRecordsTotal = eligibleSummaries.Sum(s => s.PaymentRecords.Where(r => r.TransactionStatusId == (byte)TransactionStatusCode.Pending).Sum(r => r.Amount));
        var totalRecords = pendingRecordsCount + eligibleRejections.Count;
        var totalValue = pendingRecordsTotal + eligibleRejections.Sum(r => r.Amount);

        var stamp = calendar.BusinessNow.ToString("yyyyMMdd-HHmmss");
        var reference = $"RUN-{stamp}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

        var batch = new PaymentBatch
        {
            BankId = bankId.Value,
            Reference = reference,
            Name = $"Bank Run {todaySast:yyyy-MM-dd}",
            RunDate = nowUtc,
            TotalRecords = totalRecords,
            TotalValue = totalValue,
            BatchStatusId = (byte)BatchStatusCode.Created,
            ApprovalStatusId = (byte)ApprovalStatusCode.Pending,
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
            CreatedByUserId = user.Id,
            CreatedDate = nowUtc
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.PaymentBatches.Add(batch);
        await db.SaveChangesAsync(ct);

        foreach (var summary in eligibleSummaries)
            summary.PaymentBatchId = batch.Id;
        foreach (var rejection in eligibleRejections)
            rejection.PaymentBatchId = batch.Id;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var detail = await GetRunAsync(batch.Id, ct);
        return BankFileResult<BankRunDetail?>.Ok(detail);
    }

    public async Task<BankFileResult<BankRunDetail>> ApproveRunAsync(
        int id,
        ApproveRunRequest request,
        StaffIdentity approver,
        CancellationToken ct)
    {
        var batch = await db.PaymentBatches.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (batch is null)
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.NotFound, $"Bank run {id} not found.");

        if (batch.ApprovalStatusId != (byte)ApprovalStatusCode.Pending || batch.BatchStatusId != (byte)BatchStatusCode.Created)
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Conflict, "Only pending, unsent bank runs can be approved.");

        var user = await EnsureUserAsync(approver, ct);
        if (user.Id == batch.CreatedByUserId)
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Forbidden, "Maker-checker violation: the creator of a bank run cannot approve it.");

        if (!TryApplyRowVersion(batch, request.RowVersion, out var rvError))
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Validation, rvError!);

        batch.ApprovalStatusId = (byte)ApprovalStatusCode.Approved;
        batch.ApprovedByUserId = user.Id;
        batch.ApprovedDate = calendar.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Comment))
            batch.Comment = request.Comment.Trim();

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Conflict, "Bank run was modified concurrently.");
        }

        var detail = await GetRunAsync(batch.Id, ct);
        return BankFileResult<BankRunDetail>.Ok(detail!);
    }

    public async Task<BankFileResult<BankRunDetail>> RejectRunAsync(
        int id,
        RejectRunRequest request,
        StaffIdentity reviewer,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Validation, "A rejection reason is required.");

        var batch = await db.PaymentBatches
            .Include(b => b.PaymentSummaries)
            .Include(b => b.PaymentRejections)
            .FirstOrDefaultAsync(b => b.Id == id, ct);

        if (batch is null)
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.NotFound, $"Bank run {id} not found.");

        if (batch.ApprovalStatusId != (byte)ApprovalStatusCode.Pending || batch.BatchStatusId != (byte)BatchStatusCode.Created)
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Conflict, "Only pending, unsent bank runs can be rejected.");

        if (!TryApplyRowVersion(batch, request.RowVersion, out var rvError))
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Validation, rvError!);

        var user = await EnsureUserAsync(reviewer, ct);
        var nowUtc = calendar.UtcNow;

        batch.ApprovalStatusId = (byte)ApprovalStatusCode.Rejected;
        batch.RejectedByUserId = user.Id;
        batch.RejectedDate = nowUtc;
        batch.RejectedReason = request.Reason.Trim();

        foreach (var summary in batch.PaymentSummaries)
            summary.PaymentBatchId = null;
        foreach (var rejection in batch.PaymentRejections)
            rejection.PaymentBatchId = null;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return BankFileResult<BankRunDetail>.Fail(BankFileFailureKind.Conflict, "Bank run was modified concurrently.");
        }

        var detail = await GetRunAsync(batch.Id, ct);
        return BankFileResult<BankRunDetail>.Ok(detail!);
    }

    public async Task<BankFileResult<BankFileSummaryDto>> GenerateAndWriteOutgoingFileAsync(
        int batchId,
        StaffIdentity actor,
        CancellationToken ct)
    {
        var batch = await db.PaymentBatches
            .Include(b => b.PaymentSummaries)
                .ThenInclude(s => s.SecondaryClient)
            .Include(b => b.PaymentSummaries)
                .ThenInclude(s => s.PaymentRecords)
            .Include(b => b.PaymentRejections)
                .ThenInclude(r => r.PaymentRecord)
                    .ThenInclude(pr => pr.PaymentSummary)
                        .ThenInclude(s => s.SecondaryClient)
            .FirstOrDefaultAsync(b => b.Id == batchId, ct);

        if (batch is null)
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.NotFound, $"Bank run {batchId} not found.");

        if (batch.ApprovalStatusId != (byte)ApprovalStatusCode.Approved)
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.Conflict, "Bank run must be approved before generating an outgoing file.");

        if (batch.BatchStatusId != (byte)BatchStatusCode.Created)
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.Conflict, "Outgoing file has already been generated for this bank run.");

        var profile = await db.BankClientProfiles
            .FirstOrDefaultAsync(p => p.BankId == batch.BankId && p.IsActive, ct);

        if (profile is null)
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.Validation, $"No active BankClientProfile found for bank {batch.BankId}.");

        if (string.IsNullOrWhiteSpace(profile.NominatedAccountNumber) || string.IsNullOrWhiteSpace(profile.ChargesAccountNumber))
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.Validation, "BankClientProfile must have NominatedAccountNumber and ChargesAccountNumber configured.");

        var user = await EnsureUserAsync(actor, ct);
        var nowUtc = calendar.UtcNow;
        var todaySast = calendar.BusinessToday;

        var primaryClientIds = batch.PaymentSummaries
            .Select(s => s.SecondaryClient.PrimaryClientId)
            .Concat(batch.PaymentRejections.Select(r => r.PaymentRecord.PaymentSummary.SecondaryClient.PrimaryClientId))
            .Distinct()
            .ToList();

        var clientBankAccounts = await db.ClientBankAccounts
            .AsNoTracking()
            .Where(a => a.IsActive && primaryClientIds.Contains(a.PrimaryClientId))
            .ToListAsync(ct);

        var holidays = await calendar.LoadHolidaysAsync(db, todaySast, todaySast.AddDays(14), ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        profile.RunningSequence += 1;
        if (profile.LastUpdatedDate.HasValue && calendar.ToBusinessDate(profile.LastUpdatedDate.Value) == todaySast)
            profile.DailySequence += 1;
        else
            profile.DailySequence = 1;
        profile.LastUpdatedDate = nowUtc;

        var items = new List<OutgoingPaymentItem>();
        foreach (var summary in batch.PaymentSummaries.OrderBy(s => s.Id))
        {
            var pcId = summary.SecondaryClient.PrimaryClientId;
            var nominated = clientBankAccounts.FirstOrDefault(a => a.PrimaryClientId == pcId && a.AccountTypeId == (byte)AccountTypeCode.Nominated)?.AccountNumber;
            var charges = clientBankAccounts.FirstOrDefault(a => a.PrimaryClientId == pcId && a.AccountTypeId == (byte)AccountTypeCode.Charges)?.AccountNumber;

            foreach (var rec in summary.PaymentRecords
                .Where(r => r.TransactionStatusId == (byte)TransactionStatusCode.Pending)
                .OrderBy(r => r.Id))
            {
                var holderName = string.IsNullOrWhiteSpace(rec.FirstName)
                    ? rec.Surname
                    : $"{rec.Surname} {rec.FirstName}";

                items.Add(new OutgoingPaymentItem(
                    rec.Id,
                    IsRejection: false,
                    rec.BranchCode,
                    rec.AccountNumber,
                    rec.Amount,
                    summary.PaymentDate,
                    rec.BankReference ?? string.Empty,
                    holderName,
                    (ServiceTypeCode)summary.ServiceTypeId,
                    nominated,
                    charges));
            }
        }

        foreach (var rej in batch.PaymentRejections
            .Where(r => r.TransactionStatusId == (byte)TransactionStatusCode.Pending)
            .OrderBy(r => r.Id))
        {
            var pcId = rej.PaymentRecord.PaymentSummary.SecondaryClient.PrimaryClientId;
            var nominated = clientBankAccounts.FirstOrDefault(a => a.PrimaryClientId == pcId && a.AccountTypeId == (byte)AccountTypeCode.Nominated)?.AccountNumber;
            var charges = clientBankAccounts.FirstOrDefault(a => a.PrimaryClientId == pcId && a.AccountTypeId == (byte)AccountTypeCode.Charges)?.AccountNumber;

            var svcType = rej.ServiceTypeId.HasValue ? (ServiceTypeCode)rej.ServiceTypeId.Value : ServiceTypeCode.SDV;
            var daysToAdd = svcType switch
            {
                ServiceTypeCode.OneDay => 1,
                ServiceTypeCode.TwoDay => 2,
                _ => 0
            };
            var actionDate = BusinessCalendar.NextBusinessDay(todaySast.AddDays(daysToAdd), holidays);

            items.Add(new OutgoingPaymentItem(
                rej.Id,
                IsRejection: true,
                rej.BranchCode,
                rej.AccountNumber,
                rej.Amount,
                actionDate,
                rej.BankReference ?? string.Empty,
                rej.AccountName,
                svcType,
                nominated,
                charges));
        }

        if (items.Count == 0)
            return BankFileResult<BankFileSummaryDto>.Fail(BankFileFailureKind.Validation, "Bank run has no pending payments or rejections to transmit.");

        var profileInfo = new OutgoingBankProfileInfo(
            profile.ClientProfileNumber,
            profile.ClientIdentifier,
            profile.EnvironmentPrefix,
            profile.RunningSequence,
            profile.DailySequence,
            profile.NominatedAccountNumber,
            profile.ChargesAccountNumber);

        var generated = bankFileFormat.BuildOutgoingFile(profileInfo, todaySast, items);

        var fileStatus = "Created";
        var outgoingDir = options.Value.OutgoingDirectory;
        if (!string.IsNullOrWhiteSpace(outgoingDir))
        {
            Directory.CreateDirectory(outgoingDir);
            var targetPath = Path.Combine(outgoingDir, generated.FileName);
            var tempPath = targetPath + ".tmp";
            await File.WriteAllTextAsync(tempPath, generated.Content, ct);
            File.Move(tempPath, targetPath, overwrite: true);
            fileStatus = "Written";
        }

        var bankFileEntity = new Database.Entities.BankFile
        {
            PaymentBatchId = batch.Id,
            Direction = "Outgoing",
            FileType = "Payment",
            FileName = generated.FileName,
            Sha256Hash = generated.Sha256Hash,
            Content = generated.Content,
            Status = fileStatus,
            ProcessedDate = nowUtc,
            CreatedDate = nowUtc
        };
        db.BankFiles.Add(bankFileEntity);

        var recordsById = batch.PaymentSummaries.SelectMany(s => s.PaymentRecords).ToDictionary(r => r.Id);
        var rejectionsById = batch.PaymentRejections.ToDictionary(r => r.Id);

        foreach (var map in generated.Mappings)
        {
            if (!map.IsRejection && recordsById.TryGetValue(map.RecordId, out var rec))
            {
                rec.TransactionStatusId = (byte)TransactionStatusCode.Transmitted;
                rec.BankFileReference = map.BankFileReference;
                rec.ModifiedDate = nowUtc;
                db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
                {
                    PaymentRecordId = rec.Id,
                    TransactionStatusId = (byte)TransactionStatusCode.Transmitted,
                    PaymentBatchId = batch.Id,
                    ChangedByUserId = user.Id,
                    ChangedDate = nowUtc
                });
            }
            else if (map.IsRejection && rejectionsById.TryGetValue(map.RecordId, out var rej))
            {
                rej.TransactionStatusId = (byte)TransactionStatusCode.Transmitted;
                rej.BankFileReference = map.BankFileReference;
                rej.ModifiedDate = nowUtc;
                db.PaymentRecordStatusHistories.Add(new PaymentRecordStatusHistory
                {
                    PaymentRecordId = rej.PaymentRecordId,
                    PaymentRejectionId = rej.Id,
                    TransactionStatusId = (byte)TransactionStatusCode.Transmitted,
                    PaymentBatchId = batch.Id,
                    ChangedByUserId = user.Id,
                    ChangedDate = nowUtc
                });
            }
        }

        batch.BatchStatusId = (byte)BatchStatusCode.Sent;
        batch.FileName = generated.FileName;
        batch.ProcessedDate = nowUtc;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return BankFileResult<BankFileSummaryDto>.Ok(new BankFileSummaryDto(
            bankFileEntity.Id,
            bankFileEntity.PaymentBatchId,
            bankFileEntity.Direction,
            bankFileEntity.FileType,
            bankFileEntity.FileName,
            bankFileEntity.Sha256Hash,
            bankFileEntity.Status,
            bankFileEntity.ErrorMessage,
            bankFileEntity.ProcessedDate,
            bankFileEntity.CreatedDate));
    }

    public async Task<int> DispatchAllApprovedRunsAsync(CancellationToken ct)
    {
        var approvedIds = await db.PaymentBatches
            .AsNoTracking()
            .Where(b =>
                b.ApprovalStatusId == (byte)ApprovalStatusCode.Approved &&
                b.BatchStatusId == (byte)BatchStatusCode.Created)
            .OrderBy(b => b.ApprovedDate)
            .Select(b => b.Id)
            .ToListAsync(ct);

        var dispatched = 0;
        foreach (var id in approvedIds)
        {
            var result = await GenerateAndWriteOutgoingFileAsync(id, StaffIdentity.BankWorker, ct);
            if (result.IsSuccess)
                dispatched++;
        }

        return dispatched;
    }

    public async Task<BankFileDownload?> DownloadBankFileAsync(long id, CancellationToken ct)
    {
        return await db.BankFiles
            .AsNoTracking()
            .Where(f => f.Id == id)
            .Select(f => new BankFileDownload(f.Id, f.FileName, f.Content, f.Sha256Hash))
            .FirstOrDefaultAsync(ct);
    }

    internal async Task<AppUser> EnsureUserAsync(StaffIdentity identity, CancellationToken ct)
    {
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.ExternalId == identity.ExternalId, ct);
        if (user is not null)
            return user;

        user = new AppUser
        {
            ExternalId = identity.ExternalId,
            Username = identity.Username,
            Email = string.IsNullOrWhiteSpace(identity.Email) ? $"{identity.Username}@payops.local" : identity.Email,
            FirstName = identity.FirstName ?? string.Empty,
            LastName = identity.LastName ?? string.Empty,
            IsActive = true,
            CreatedDate = calendar.UtcNow
        };
        db.AppUsers.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    private bool TryApplyRowVersion(PaymentBatch batch, string? base64, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(base64))
            return true;

        try
        {
            db.Entry(batch).Property(b => b.RowVersion).OriginalValue = Convert.FromBase64String(base64);
            return true;
        }
        catch (FormatException)
        {
            error = "RowVersion must be valid Base64.";
            return false;
        }
    }

    private static BankRunListItem ToListItem(PaymentBatch b) => new(
        b.Id,
        b.BankId,
        b.Bank.Name,
        b.Reference,
        b.Name,
        b.RunDate,
        b.TotalRecords,
        b.TotalValue,
        (BatchStatusCode)b.BatchStatusId,
        (ApprovalStatusCode)b.ApprovalStatusId,
        b.FileName,
        b.CreatedByUser.Username,
        b.ApprovedByUser?.Username,
        b.ApprovedDate,
        b.RejectedByUser?.Username,
        b.RejectedDate,
        b.RejectedReason,
        b.CreatedDate,
        b.ProcessedDate,
        Convert.ToBase64String(b.RowVersion));
}
