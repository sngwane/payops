using Microsoft.EntityFrameworkCore;
using PayOps.Database.Entities;

namespace PayOps.Notifications.Data;

public sealed class ClientContactService(NotificationsDbContext db, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<IReadOnlyList<ClientContactDto>> ListAsync(int secondaryClientId, bool includeInactive, CancellationToken ct)
    {
        var query = db.ClientContacts
            .AsNoTracking()
            .Where(c => c.SecondaryClientId == secondaryClientId);

        if (!includeInactive)
            query = query.Where(c => c.IsActive);

        var items = await query
            .OrderBy(c => c.Purpose)
            .ThenBy(c => c.Name)
            .ToListAsync(ct);

        return items.Select(ToDto).ToList();
    }

    public async Task<NotificationResult<ClientContactDto>> CreateAsync(int secondaryClientId, CreateClientContactRequest request, CancellationToken ct)
    {
        var validationError = ValidateContact(request.Name, request.Email, request.CellNumber);
        if (validationError is not null)
            return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.Validation, validationError);

        if (!await db.SecondaryClients.AnyAsync(c => c.Id == secondaryClientId, ct))
            return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.NotFound, $"SecondaryClient {secondaryClientId} not found.");

        var entity = new ClientContact
        {
            SecondaryClientId = secondaryClientId,
            Purpose = request.Purpose,
            Name = request.Name.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            CellNumber = string.IsNullOrWhiteSpace(request.CellNumber) ? null : request.CellNumber.Trim(),
            IsActive = true,
            CreatedDate = _timeProvider.GetUtcNow().UtcDateTime
        };

        db.ClientContacts.Add(entity);
        await db.SaveChangesAsync(ct);
        return NotificationResult<ClientContactDto>.Ok(ToDto(entity));
    }

    public async Task<NotificationResult<ClientContactDto>> UpdateAsync(int secondaryClientId, int id, UpdateClientContactRequest request, CancellationToken ct)
    {
        var validationError = ValidateContact(request.Name, request.Email, request.CellNumber);
        if (validationError is not null)
            return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.Validation, validationError);

        var entity = await db.ClientContacts.FirstOrDefaultAsync(c => c.Id == id && c.SecondaryClientId == secondaryClientId, ct);
        if (entity is null)
            return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.NotFound, $"Contact {id} not found for client {secondaryClientId}.");

        if (!string.IsNullOrWhiteSpace(request.RowVersion))
        {
            try
            {
                db.Entry(entity).Property(e => e.RowVersion).OriginalValue = Convert.FromBase64String(request.RowVersion);
            }
            catch (FormatException)
            {
                return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.Validation, "RowVersion must be valid Base64.");
            }
        }

        entity.Purpose = request.Purpose;
        entity.Name = request.Name.Trim();
        entity.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        entity.CellNumber = string.IsNullOrWhiteSpace(request.CellNumber) ? null : request.CellNumber.Trim();
        entity.IsActive = request.IsActive;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NotificationResult<ClientContactDto>.Fail(NotificationFailureKind.Conflict, "Contact was modified concurrently.");
        }

        return NotificationResult<ClientContactDto>.Ok(ToDto(entity));
    }

    public async Task<NotificationResult<bool>> DeactivateAsync(int secondaryClientId, int id, CancellationToken ct)
    {
        var entity = await db.ClientContacts.FirstOrDefaultAsync(c => c.Id == id && c.SecondaryClientId == secondaryClientId, ct);
        if (entity is null)
            return NotificationResult<bool>.Fail(NotificationFailureKind.NotFound, $"Contact {id} not found for client {secondaryClientId}.");

        entity.IsActive = false;
        await db.SaveChangesAsync(ct);
        return NotificationResult<bool>.Ok(true);
    }

    private static string? ValidateContact(string name, string? email, string? cellNumber)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Contact name is required.";
        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(cellNumber))
            return "At least one of Email or CellNumber is required.";
        return null;
    }

    private static ClientContactDto ToDto(ClientContact c) => new(
        c.Id,
        c.SecondaryClientId,
        c.Purpose,
        c.Name,
        c.Email,
        c.CellNumber,
        c.IsActive,
        c.CreatedDate,
        Convert.ToBase64String(c.RowVersion));
}
