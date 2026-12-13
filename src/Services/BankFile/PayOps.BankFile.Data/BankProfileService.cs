using Microsoft.EntityFrameworkCore;
using PayOps.Database.Entities;

namespace PayOps.BankFile.Data;

public sealed class BankProfileService(BankFileDbContext db, BusinessCalendar calendar)
{
    public async Task<IReadOnlyList<BankProfileDto>> ListAsync(CancellationToken ct)
    {
        var profiles = await db.BankClientProfiles
            .AsNoTracking()
            .Include(p => p.Bank)
            .OrderBy(p => p.Bank.Name)
            .ThenBy(p => p.ClientProfileNumber)
            .ToListAsync(ct);

        return profiles.Select(ToDto).ToList();
    }

    public async Task<BankFileResult<BankProfileDto>> CreateAsync(CreateBankProfileRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ClientProfileNumber) || string.IsNullOrWhiteSpace(request.ClientIdentifier))
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.Validation, "ClientProfileNumber and ClientIdentifier are required.");

        var bank = await db.Banks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == request.BankId, ct);
        if (bank is null)
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.NotFound, $"Bank {request.BankId} not found.");

        var profileNumber = request.ClientProfileNumber.Trim();
        var exists = await db.BankClientProfiles.AnyAsync(p => p.BankId == request.BankId && p.ClientProfileNumber == profileNumber, ct);
        if (exists)
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.Conflict, $"Bank profile '{profileNumber}' already exists for bank {bank.Name}.");

        var entity = new BankClientProfile
        {
            BankId = request.BankId,
            ClientProfileNumber = profileNumber,
            ClientIdentifier = request.ClientIdentifier.Trim(),
            NominatedAccountNumber = string.IsNullOrWhiteSpace(request.NominatedAccountNumber) ? null : request.NominatedAccountNumber.Trim(),
            ChargesAccountNumber = string.IsNullOrWhiteSpace(request.ChargesAccountNumber) ? null : request.ChargesAccountNumber.Trim(),
            EnvironmentPrefix = string.IsNullOrWhiteSpace(request.EnvironmentPrefix) ? "T" : request.EnvironmentPrefix.Trim(),
            RunningSequence = request.RunningSequence,
            DailySequence = request.DailySequence,
            IsActive = request.IsActive,
            LastUpdatedDate = calendar.UtcNow
        };

        db.BankClientProfiles.Add(entity);
        await db.SaveChangesAsync(ct);
        entity.Bank = bank;
        return BankFileResult<BankProfileDto>.Ok(ToDto(entity));
    }

    public async Task<BankFileResult<BankProfileDto>> UpdateAsync(int id, UpdateBankProfileRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ClientProfileNumber) || string.IsNullOrWhiteSpace(request.ClientIdentifier))
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.Validation, "ClientProfileNumber and ClientIdentifier are required.");

        var entity = await db.BankClientProfiles.Include(p => p.Bank).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (entity is null)
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.NotFound, $"Bank profile {id} not found.");

        if (!string.IsNullOrWhiteSpace(request.RowVersion))
        {
            try
            {
                db.Entry(entity).Property(e => e.RowVersion).OriginalValue = Convert.FromBase64String(request.RowVersion);
            }
            catch (FormatException)
            {
                return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.Validation, "RowVersion must be valid Base64.");
            }
        }

        entity.ClientProfileNumber = request.ClientProfileNumber.Trim();
        entity.ClientIdentifier = request.ClientIdentifier.Trim();
        entity.NominatedAccountNumber = string.IsNullOrWhiteSpace(request.NominatedAccountNumber) ? null : request.NominatedAccountNumber.Trim();
        entity.ChargesAccountNumber = string.IsNullOrWhiteSpace(request.ChargesAccountNumber) ? null : request.ChargesAccountNumber.Trim();
        entity.EnvironmentPrefix = string.IsNullOrWhiteSpace(request.EnvironmentPrefix) ? "T" : request.EnvironmentPrefix.Trim();
        entity.IsActive = request.IsActive;
        entity.LastUpdatedDate = calendar.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return BankFileResult<BankProfileDto>.Fail(BankFileFailureKind.Conflict, "Bank profile was modified by another user.");
        }

        return BankFileResult<BankProfileDto>.Ok(ToDto(entity));
    }

    private static BankProfileDto ToDto(BankClientProfile p) => new(
        p.Id,
        p.BankId,
        p.Bank.Name,
        p.ClientProfileNumber,
        p.ClientIdentifier,
        p.RunningSequence,
        p.DailySequence,
        p.NominatedAccountNumber,
        p.ChargesAccountNumber,
        p.EnvironmentPrefix,
        p.LastUpdatedDate,
        p.IsActive,
        Convert.ToBase64String(p.RowVersion));
}
