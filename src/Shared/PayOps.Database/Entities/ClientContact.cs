using PayOps.Database.Lookups;

namespace PayOps.Database.Entities;

/// <summary>Client-level fallback notification contact used when a batch upload supplies no BatchContact for that purpose.</summary>
public class ClientContact
{
    public int Id { get; set; }
    public int SecondaryClientId { get; set; }
    public ContactPurpose Purpose { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? CellNumber { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedDate { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public SecondaryClient SecondaryClient { get; set; } = null!;
}
