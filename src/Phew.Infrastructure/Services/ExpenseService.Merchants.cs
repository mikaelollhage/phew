using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed class CategoryArchiveRequiresReplacementException : InvalidOperationException
{
    public int AffectedMerchantCount { get; }

    public CategoryArchiveRequiresReplacementException(int affectedMerchantCount)
        : base($"Kategorin används som standardkategori av {affectedMerchantCount} aktiv{(affectedMerchantCount == 1 ? "" : "a")} butik{(affectedMerchantCount == 1 ? "" : "er")}. Välj en ersättningskategori.")
    {
        AffectedMerchantCount = affectedMerchantCount;
    }
}

public sealed partial class ExpenseService
{
    internal static async Task<(int? MerchantId, string? DisplayName)> ResolveOrCreateMerchantForManualExpenseAsync(
        AppDbContext db,
        string? rawMerchant,
        int defaultCategoryId,
        DateTimeOffset now,
        CancellationToken ct,
        int? existingArchivedMerchantId = null)
    {
        var displayName = MerchantNameNormalizer.NormalizeDisplayName(rawMerchant);
        if (string.IsNullOrEmpty(displayName))
        {
            return (null, null);
        }

        var normalized = MerchantNameNormalizer.Normalize(displayName);

        var byName = await db.Merchants
            .FirstOrDefaultAsync(m => m.NormalizedName == normalized, ct);
        if (byName != null)
        {
            if (byName.IsArchived && byName.Id != existingArchivedMerchantId)
            {
                throw new ArgumentException($"Butiken \"{byName.Name}\" är arkiverad. Återställ den under Butiker & mottagare eller välj ett annat namn.");
            }

            return (byName.Id, byName.Name);
        }

        var aliasMatch = await db.MerchantAliases
            .Include(a => a.Merchant)
            .FirstOrDefaultAsync(a => a.NormalizedAlias == normalized, ct);
        if (aliasMatch != null)
        {
            if (aliasMatch.Merchant.IsArchived && aliasMatch.Merchant.Id != existingArchivedMerchantId)
            {
                throw new ArgumentException($"Butiken \"{aliasMatch.Merchant.Name}\" är arkiverad. Återställ den under Butiker & mottagare eller välj ett annat namn.");
            }

            return (aliasMatch.Merchant.Id, aliasMatch.Merchant.Name);
        }

        var created = new Merchant
        {
            Name = displayName,
            NormalizedName = normalized,
            DefaultCategoryId = defaultCategoryId,
            IsArchived = false,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Merchants.Add(created);
        await db.SaveChangesAsync(ct);
        return (created.Id, created.Name);
    }

    internal static async Task<List<MerchantSuggestionDto>> QueryActiveMerchantSuggestionsInternalAsync(
        AppDbContext db,
        CancellationToken ct)
    {
        var merchants = await db.Merchants
            .AsNoTracking()
            .Where(m => !m.IsArchived && !m.DefaultCategory.IsArchived)
            .Include(m => m.DefaultCategory)
            .Include(m => m.Aliases)
            .ToListAsync(ct);

        var usageCounts = await db.Expenses
            .AsNoTracking()
            .Where(e => e.MerchantId != null)
            .GroupBy(e => e.MerchantId!.Value)
            .Select(g => new { MerchantId = g.Key, Count = g.Count(), LastDate = g.Max(e => e.Date) })
            .ToDictionaryAsync(x => x.MerchantId, ct);

        return merchants
            .Select(m => new
            {
                Dto = new MerchantSuggestionDto
                {
                    Id = m.Id,
                    Name = m.Name,
                    DefaultCategoryId = m.DefaultCategoryId,
                    DefaultCategoryName = m.DefaultCategory.Name,
                    DefaultCategoryIconKey = m.DefaultCategory.IconKey,
                    DefaultCategoryColorHex = m.DefaultCategory.ColorHex,
                    Aliases = m.Aliases.OrderBy(a => a.Alias).Select(a => a.Alias).ToList(),
                    UsageCount = usageCounts.TryGetValue(m.Id, out var u) ? u.Count : 0
                },
                LastDate = usageCounts.TryGetValue(m.Id, out var u2) ? u2.LastDate : DateOnly.MinValue
            })
            .OrderByDescending(x => x.Dto.UsageCount)
            .ThenByDescending(x => x.LastDate)
            .ThenBy(x => x.Dto.Name, StringComparer.Create(CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: true))
            .Select(x => x.Dto)
            .ToList();
    }

    public async Task<List<MerchantDto>> GetMerchantsAsync(
        bool includeArchived = false,
        string? search = null,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        var query = db.Merchants
            .AsNoTracking()
            .Include(m => m.DefaultCategory)
            .Include(m => m.Aliases)
            .AsQueryable();

        if (!includeArchived)
        {
            query = query.Where(m => !m.IsArchived);
        }

        var merchants = await query.ToListAsync(ct);

        var counts = await db.Expenses
            .AsNoTracking()
            .Where(e => e.MerchantId != null)
            .GroupBy(e => e.MerchantId!.Value)
            .Select(g => new { MerchantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.MerchantId, x => x.Count, ct);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var needle = search.Trim();
            merchants = merchants
                .Where(m => m.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                            m.Aliases.Any(a => a.Alias.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var svComparer = StringComparer.Create(CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: true);
        return merchants
            .OrderBy(m => m.IsArchived)
            .ThenBy(m => m.Name, svComparer)
            .Select(m => MapMerchant(m, counts.TryGetValue(m.Id, out var c) ? c : 0))
            .ToList();
    }

    public async Task<MerchantDto> CreateMerchantAsync(SaveMerchantRequest request, CancellationToken ct = default)
    {
        var displayName = MerchantNameNormalizer.NormalizeDisplayName(request.Name);
        if (string.IsNullOrEmpty(displayName) || displayName.Length > Merchant.MaxNameLength)
        {
            throw new ArgumentException($"Ange ett giltigt butiksnamn (1–{Merchant.MaxNameLength} tecken).");
        }

        var normalized = MerchantNameNormalizer.Normalize(displayName);

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.DefaultCategoryId && !c.IsArchived, ct);
            if (category == null)
            {
                throw new ArgumentException("Välj en aktiv standardkategori.");
            }

            await EnsureMerchantNameAvailableAsync(db, normalized, excludeMerchantId: null, ct);

            var now = _timeProvider.GetUtcNow();
            var entity = new Merchant
            {
                Name = displayName,
                NormalizedName = normalized,
                DefaultCategoryId = category.Id,
                IsArchived = false,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.Merchants.Add(entity);
            await db.SaveChangesAsync(ct);

            entity.DefaultCategory = category;
            _notifier?.NotifyChanged();
            return MapMerchant(entity, 0);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> UpdateMerchantAsync(int id, SaveMerchantRequest request, CancellationToken ct = default)
    {
        var displayName = MerchantNameNormalizer.NormalizeDisplayName(request.Name);
        if (string.IsNullOrEmpty(displayName) || displayName.Length > Merchant.MaxNameLength)
        {
            throw new ArgumentException($"Ange ett giltigt butiksnamn (1–{Merchant.MaxNameLength} tecken).");
        }

        var normalized = MerchantNameNormalizer.Normalize(displayName);

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var entity = await db.Merchants
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException("Butiken hittades inte.");
            }

            var category = await db.ExpenseCategories
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == request.DefaultCategoryId && !c.IsArchived, ct);
            if (category == null)
            {
                throw new ArgumentException("Välj en aktiv standardkategori.");
            }

            await EnsureMerchantNameAvailableAsync(db, normalized, excludeMerchantId: id, ct);

            // Remove any redundant alias on this merchant that now matches the new canonical name
            var redundantAliases = entity.Aliases
                .Where(a => string.Equals(a.NormalizedAlias, normalized, StringComparison.Ordinal))
                .ToList();
            if (redundantAliases.Count > 0)
            {
                db.MerchantAliases.RemoveRange(redundantAliases);
            }

            var nameChanged = !string.Equals(entity.Name, displayName, StringComparison.Ordinal);
            entity.Name = displayName;
            entity.NormalizedName = normalized;
            entity.DefaultCategoryId = category.Id;
            entity.UpdatedAt = _timeProvider.GetUtcNow();

            if (nameChanged)
            {
                var linkedExpenses = await db.Expenses
                    .Where(e => e.MerchantId == id)
                    .ToListAsync(ct);
                foreach (var exp in linkedExpenses)
                {
                    exp.Merchant = displayName;
                }
            }

            await db.SaveChangesAsync(ct);

            var count = await db.Expenses.CountAsync(e => e.MerchantId == id, ct);
            entity.DefaultCategory = category;
            _notifier?.NotifyChanged();
            return MapMerchant(entity, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> AddMerchantAliasAsync(int merchantId, string alias, CancellationToken ct = default)
    {
        var displayAlias = MerchantNameNormalizer.NormalizeDisplayName(alias);
        if (string.IsNullOrEmpty(displayAlias) || displayAlias.Length > MerchantAlias.MaxAliasLength)
        {
            throw new ArgumentException($"Ange ett giltigt alias (1–{MerchantAlias.MaxAliasLength} tecken).");
        }

        var normalizedAlias = MerchantNameNormalizer.Normalize(displayAlias);

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var merchant = await db.Merchants
                .Include(m => m.DefaultCategory)
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == merchantId, ct);
            if (merchant == null)
            {
                throw new KeyNotFoundException("Butiken hittades inte.");
            }

            if (string.Equals(merchant.NormalizedName, normalizedAlias, StringComparison.Ordinal))
            {
                throw new ArgumentException("Aliaset motsvarar redan butikens huvudnamn.");
            }

            await EnsureMerchantNameAvailableAsync(db, normalizedAlias, excludeMerchantId: null, ct);

            var now = _timeProvider.GetUtcNow();
            var entity = new MerchantAlias
            {
                MerchantId = merchantId,
                Alias = displayAlias,
                NormalizedAlias = normalizedAlias,
                CreatedAt = now
            };

            merchant.Aliases.Add(entity);
            merchant.UpdatedAt = now;
            await db.SaveChangesAsync(ct);

            var count = await db.Expenses.CountAsync(e => e.MerchantId == merchantId, ct);
            _notifier?.NotifyChanged();
            return MapMerchant(merchant, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> RemoveMerchantAliasAsync(int merchantId, int aliasId, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var merchant = await db.Merchants
                .Include(m => m.DefaultCategory)
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == merchantId, ct);
            if (merchant == null)
            {
                throw new KeyNotFoundException("Butiken hittades inte.");
            }

            var alias = merchant.Aliases.FirstOrDefault(a => a.Id == aliasId);
            if (alias == null)
            {
                throw new KeyNotFoundException("Aliaset hittades inte.");
            }

            db.MerchantAliases.Remove(alias);
            merchant.UpdatedAt = _timeProvider.GetUtcNow();
            await db.SaveChangesAsync(ct);

            var count = await db.Expenses.CountAsync(e => e.MerchantId == merchantId, ct);
            _notifier?.NotifyChanged();
            return MapMerchant(merchant, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> ArchiveMerchantAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var merchant = await db.Merchants
                .Include(m => m.DefaultCategory)
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == id, ct);
            if (merchant == null)
            {
                throw new KeyNotFoundException("Butiken hittades inte.");
            }

            merchant.IsArchived = true;
            merchant.UpdatedAt = _timeProvider.GetUtcNow();
            await db.SaveChangesAsync(ct);

            var count = await db.Expenses.CountAsync(e => e.MerchantId == id, ct);
            _notifier?.NotifyChanged();
            return MapMerchant(merchant, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> RestoreMerchantAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var merchant = await db.Merchants
                .Include(m => m.DefaultCategory)
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == id, ct);
            if (merchant == null)
            {
                throw new KeyNotFoundException("Butiken hittades inte.");
            }

            if (merchant.DefaultCategory.IsArchived)
            {
                throw new ArgumentException("Butikens standardkategori är arkiverad. Ändra standardkategori innan återställning.");
            }

            merchant.IsArchived = false;
            merchant.UpdatedAt = _timeProvider.GetUtcNow();
            await db.SaveChangesAsync(ct);

            var count = await db.Expenses.CountAsync(e => e.MerchantId == id, ct);
            _notifier?.NotifyChanged();
            return MapMerchant(merchant, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<MerchantDto> MergeMerchantsAsync(
        int sourceMerchantId,
        int destinationMerchantId,
        CancellationToken ct = default)
    {
        if (sourceMerchantId == destinationMerchantId)
        {
            throw new ArgumentException("Välj två olika butiker för sammanslagning.");
        }

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var source = await db.Merchants
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == sourceMerchantId, ct);
            var destination = await db.Merchants
                .Include(m => m.DefaultCategory)
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == destinationMerchantId, ct);

            if (source == null || destination == null)
            {
                throw new KeyNotFoundException("En eller båda butikerna hittades inte.");
            }

            // Reassign all historical expenses without modifying amounts, dates, categories, or notes
            var sourceExpenses = await db.Expenses
                .Where(e => e.MerchantId == source.Id)
                .ToListAsync(ct);
            foreach (var expense in sourceExpenses)
            {
                expense.MerchantId = destination.Id;
                expense.Merchant = destination.Name;
            }

            var destinationKnownAliases = destination.Aliases
                .Select(a => a.NormalizedAlias)
                .ToHashSet(StringComparer.Ordinal);
            destinationKnownAliases.Add(destination.NormalizedName);

            var now = _timeProvider.GetUtcNow();
            var aliasesToAdd = new List<MerchantAlias>();

            foreach (var alias in source.Aliases)
            {
                if (!destinationKnownAliases.Contains(alias.NormalizedAlias))
                {
                    aliasesToAdd.Add(new MerchantAlias
                    {
                        MerchantId = destination.Id,
                        Alias = alias.Alias,
                        NormalizedAlias = alias.NormalizedAlias,
                        CreatedAt = now
                    });
                    destinationKnownAliases.Add(alias.NormalizedAlias);
                }
            }

            if (!destinationKnownAliases.Contains(source.NormalizedName))
            {
                aliasesToAdd.Add(new MerchantAlias
                {
                    MerchantId = destination.Id,
                    Alias = source.Name,
                    NormalizedAlias = source.NormalizedName,
                    CreatedAt = now
                });
            }

            // Remove source merchant (cascades source aliases) before inserting transferred aliases
            db.Merchants.Remove(source);
            await db.SaveChangesAsync(ct);

            if (aliasesToAdd.Count > 0)
            {
                db.MerchantAliases.AddRange(aliasesToAdd);
            }

            destination.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            // Reload destination aliases cleanly
            await db.Entry(destination).Collection(m => m.Aliases).LoadAsync(ct);
            var count = await db.Expenses.CountAsync(e => e.MerchantId == destination.Id, ct);
            _notifier?.NotifyChanged();
            return MapMerchant(destination, count);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<ExpenseCategoryDto> CreateCategoryAsync(
        SaveExpenseCategoryRequest request,
        CancellationToken ct = default)
    {
        var displayName = MerchantNameNormalizer.NormalizeDisplayName(request.Name);
        if (string.IsNullOrEmpty(displayName) || displayName.Length > ExpenseCategory.MaxNameLength)
        {
            throw new ArgumentException($"Ange ett giltigt kategorinamn (1–{ExpenseCategory.MaxNameLength} tecken).");
        }

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var exists = await db.ExpenseCategories
                .AnyAsync(c => c.Name == displayName, ct);
            if (exists)
            {
                throw new ArgumentException($"Kategorin \"{displayName}\" finns redan.");
            }

            var maxSortOrder = await db.ExpenseCategories
                .Select(c => (int?)c.SortOrder)
                .MaxAsync(ct) ?? 0;

            var baseKey = GenerateCategoryKey(displayName);
            var key = baseKey;
            var suffix = 2;
            while (await db.ExpenseCategories.AnyAsync(c => c.Key == key, ct))
            {
                key = $"{baseKey[..Math.Min(baseKey.Length, 40)]}-{suffix++}";
            }

            var now = _timeProvider.GetUtcNow();
            var entity = new ExpenseCategory
            {
                Key = key,
                Name = displayName,
                IconKey = NormalizeIconKey(request.IconKey),
                ColorHex = NormalizeColorHex(request.ColorHex),
                SortOrder = maxSortOrder + 1,
                IsSystem = false,
                IsArchived = false,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.ExpenseCategories.Add(entity);
            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return MapCategory(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<ExpenseCategoryDto> UpdateCategoryAsync(
        int id,
        SaveExpenseCategoryRequest request,
        CancellationToken ct = default)
    {
        var displayName = MerchantNameNormalizer.NormalizeDisplayName(request.Name);
        if (string.IsNullOrEmpty(displayName) || displayName.Length > ExpenseCategory.MaxNameLength)
        {
            throw new ArgumentException($"Ange ett giltigt kategorinamn (1–{ExpenseCategory.MaxNameLength} tecken).");
        }

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var entity = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException("Kategorin hittades inte.");
            }

            var conflict = await db.ExpenseCategories
                .AnyAsync(c => c.Id != id && c.Name == displayName, ct);
            if (conflict)
            {
                throw new ArgumentException($"Kategorin \"{displayName}\" finns redan.");
            }

            entity.Name = displayName;
            entity.IconKey = NormalizeIconKey(request.IconKey);
            entity.ColorHex = NormalizeColorHex(request.ColorHex);
            entity.UpdatedAt = _timeProvider.GetUtcNow();

            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return MapCategory(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<ExpenseCategoryDto> ArchiveCategoryAsync(
        int id,
        int? replacementDefaultCategoryId = null,
        CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var entity = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException("Kategorin hittades inte.");
            }

            var affectedMerchants = await db.Merchants
                .Where(m => !m.IsArchived && m.DefaultCategoryId == id)
                .ToListAsync(ct);

            if (affectedMerchants.Count > 0)
            {
                if (!replacementDefaultCategoryId.HasValue)
                {
                    throw new CategoryArchiveRequiresReplacementException(affectedMerchants.Count);
                }

                if (replacementDefaultCategoryId.Value == id)
                {
                    throw new ArgumentException("Ersättningskategorin kan inte vara samma kategori som arkiveras.");
                }

                var replacement = await db.ExpenseCategories
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == replacementDefaultCategoryId.Value && !c.IsArchived, ct);
                if (replacement == null)
                {
                    throw new ArgumentException("Den valda ersättningskategorin hittades inte eller är arkiverad.");
                }

                var now = _timeProvider.GetUtcNow();
                foreach (var merchant in affectedMerchants)
                {
                    merchant.DefaultCategoryId = replacement.Id;
                    merchant.UpdatedAt = now;
                }
            }

            entity.IsArchived = true;
            entity.UpdatedAt = _timeProvider.GetUtcNow();

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            _notifier?.NotifyChanged();
            return MapCategory(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<ExpenseCategoryDto> RestoreCategoryAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var entity = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (entity == null)
            {
                throw new KeyNotFoundException("Kategorin hittades inte.");
            }

            entity.IsArchived = false;
            entity.UpdatedAt = _timeProvider.GetUtcNow();
            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return MapCategory(entity);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<bool> DeleteMerchantAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var merchant = await db.Merchants
                .Include(m => m.Aliases)
                .FirstOrDefaultAsync(m => m.Id == id, ct);
            if (merchant == null)
            {
                return false;
            }

            var hasExpenses = await db.Expenses.AnyAsync(e => e.MerchantId == id, ct);
            if (hasExpenses)
            {
                throw new InvalidOperationException("Butiken har kopplade utgifter och kan inte tas bort permanent. Arkivera den eller slå ihop den med en annan butik i stället.");
            }

            db.Merchants.Remove(merchant);
            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<bool> DeleteCategoryAsync(int id, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);

            var category = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
            if (category == null)
            {
                return false;
            }

            if (category.IsSystem)
            {
                throw new InvalidOperationException("Inbyggda standardkategorier kan inte tas bort permanent. Arkivera kategorin i stället.");
            }

            var hasExpenses = await db.Expenses.AnyAsync(e => e.CategoryId == id, ct);
            if (hasExpenses)
            {
                throw new InvalidOperationException("Kategorin används av historiska utgifter och kan inte tas bort permanent. Arkivera den i stället.");
            }

            var hasMerchants = await db.Merchants.AnyAsync(m => m.DefaultCategoryId == id, ct);
            if (hasMerchants)
            {
                throw new InvalidOperationException("Kategorin används som standardkategori av en eller flera butiker. Byt standardkategori eller arkivera den i stället.");
            }

            db.ExpenseCategories.Remove(category);
            await db.SaveChangesAsync(ct);
            _notifier?.NotifyChanged();
            return true;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static async Task EnsureMerchantNameAvailableAsync(
        AppDbContext db,
        string normalizedName,
        int? excludeMerchantId,
        CancellationToken ct)
    {
        var existingMerchant = await db.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.NormalizedName == normalizedName && (!excludeMerchantId.HasValue || m.Id != excludeMerchantId.Value), ct);
        if (existingMerchant != null)
        {
            throw new ArgumentException($"Namnet krockar med befintlig butik \"{existingMerchant.Name}\".");
        }

        var existingAlias = await db.MerchantAliases
            .AsNoTracking()
            .Include(a => a.Merchant)
            .FirstOrDefaultAsync(a => a.NormalizedAlias == normalizedName && (!excludeMerchantId.HasValue || a.MerchantId != excludeMerchantId.Value), ct);
        if (existingAlias != null)
        {
            throw new ArgumentException($"Namnet krockar med ett registrerat alias för \"{existingAlias.Merchant.Name}\".");
        }
    }

    private static string GenerateCategoryKey(string name)
    {
        var normalized = MerchantNameNormalizer.Normalize(name)
            .Replace("å", "a", StringComparison.Ordinal)
            .Replace("ä", "a", StringComparison.Ordinal)
            .Replace("ö", "o", StringComparison.Ordinal);

        var chars = normalized
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();

        var slug = new string(chars).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        return string.IsNullOrEmpty(slug) ? "custom" : slug[..Math.Min(slug.Length, 45)];
    }

    private static string NormalizeIconKey(string? iconKey)
    {
        var trimmed = iconKey?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > ExpenseCategory.MaxIconKeyLength
            ? "more"
            : trimmed;
    }

    private static string NormalizeColorHex(string? colorHex)
    {
        var trimmed = colorHex?.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            trimmed.Length != 7 ||
            trimmed[0] != '#' ||
            !int.TryParse(trimmed.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
        {
            return "#7f8c8d";
        }

        return trimmed.ToLowerInvariant();
    }

    private static MerchantDto MapMerchant(Merchant m, int expenseCount) => new()
    {
        Id = m.Id,
        Name = m.Name,
        DefaultCategoryId = m.DefaultCategoryId,
        DefaultCategoryName = m.DefaultCategory?.Name ?? string.Empty,
        DefaultCategoryIconKey = m.DefaultCategory?.IconKey,
        DefaultCategoryColorHex = m.DefaultCategory?.ColorHex,
        DefaultCategoryIsArchived = m.DefaultCategory?.IsArchived ?? false,
        IsArchived = m.IsArchived,
        ExpenseCount = expenseCount,
        Aliases = m.Aliases
            .OrderBy(a => a.Alias, StringComparer.Create(CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: true))
            .Select(a => new MerchantAliasDto { Id = a.Id, Alias = a.Alias })
            .ToList(),
        CreatedAt = m.CreatedAt,
        UpdatedAt = m.UpdatedAt
    };

    private static ExpenseCategoryDto MapCategory(ExpenseCategory c) => new()
    {
        Id = c.Id,
        Key = c.Key,
        Name = c.Name,
        IconKey = c.IconKey,
        ColorHex = c.ColorHex,
        SortOrder = c.SortOrder,
        IsSystem = c.IsSystem,
        IsArchived = c.IsArchived
    };
}
