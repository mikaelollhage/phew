namespace Phew.Client.Models;

public sealed class PocShoppingStateDto
{
    public bool HasSnapshot { get; set; }
    public long ServerRevision { get; set; }
    public int PendingCount { get; set; }
    public bool IsSyncing { get; set; }
    public bool BrowserOnline { get; set; } = true;
    public bool ServerReachable { get; set; } = true;
    public bool CheckedServerOnce { get; set; }
    public string? LastError { get; set; }
    public bool HasIdentityMismatch { get; set; }
    public List<string> PendingMismatchLabels { get; set; } = new();
    public List<PocShoppingConflictDto> Conflicts { get; set; } = new();
    public List<PocShoppingItemDto> UncheckedItems { get; set; } = new();
    public List<PocShoppingItemDto> CheckedItems { get; set; } = new();
}

public sealed class PocShoppingItemDto
{
    public string Key { get; set; } = string.Empty;
    public int? ServerItemId { get; set; }
    public string? LocalItemId { get; set; }
    public string DisplayText { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public decimal? QuantityMax { get; set; }
    public string? Unit { get; set; }
    public bool IsChecked { get; set; }
    public long? CheckedOrder { get; set; }
    public bool IsLocalOnly { get; set; }
}

public sealed class PocShoppingConflictDto
{
    public string ReviewId { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}
