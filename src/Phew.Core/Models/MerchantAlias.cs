namespace Phew.Core.Models;

/// <summary>
/// Explicitly approved alternative name for a <see cref="Merchant"/>.
/// </summary>
public class MerchantAlias
{
    public const int MaxAliasLength = 150;

    public int Id { get; set; }
    public int MerchantId { get; set; }
    public Merchant Merchant { get; set; } = null!;
    public string Alias { get; set; } = string.Empty;
    public string NormalizedAlias { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
