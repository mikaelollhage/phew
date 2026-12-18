using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Infrastructure.Data;

/// <summary>
/// Non-destructive, deterministic backfill for existing ECON-1 expenses into the ECON-1.1 Merchant registry.
/// Groups non-empty merchant names by <see cref="MerchantNameNormalizer.Normalize"/> without fuzzy deduplication,
/// selects the most frequently used category (tie-broken by most recent date, then lowest CategoryId),
/// and links existing expenses while preserving all original amounts, dates, categories, and notes.
/// </summary>
public static class ExpenseMerchantMigrationHelper
{
    public static async Task BackfillExistingMerchantsAsync(
        AppDbContext context,
        ILogger logger,
        CancellationToken ct = default)
    {
        var unlinkedExpenses = await context.Expenses
            .Where(e => e.MerchantId == null && e.Merchant != null && e.Merchant != "")
            .ToListAsync(ct);

        if (unlinkedExpenses.Count == 0)
        {
            return;
        }

        var withNormalized = unlinkedExpenses
            .Select(e => new
            {
                Expense = e,
                Normalized = MerchantNameNormalizer.Normalize(e.Merchant),
                Display = MerchantNameNormalizer.NormalizeDisplayName(e.Merchant)
            })
            .Where(x => !string.IsNullOrEmpty(x.Normalized))
            .ToList();

        if (withNormalized.Count == 0)
        {
            return;
        }

        await using var tx = await context.Database.BeginTransactionAsync(ct);

        var existingMerchants = await context.Merchants
            .Include(m => m.Aliases)
            .ToListAsync(ct);

        var byNormalizedName = existingMerchants.ToDictionary(m => m.NormalizedName, StringComparer.Ordinal);
        var byNormalizedAlias = existingMerchants
            .SelectMany(m => m.Aliases.Select(a => (a.NormalizedAlias, Merchant: m)))
            .ToDictionary(x => x.NormalizedAlias, x => x.Merchant, StringComparer.Ordinal);

        var now = DateTimeOffset.UtcNow;
        var createdCount = 0;

        foreach (var group in withNormalized.GroupBy(x => x.Normalized, StringComparer.Ordinal))
        {
            if (!byNormalizedName.TryGetValue(group.Key, out var merchant) &&
                !byNormalizedAlias.TryGetValue(group.Key, out merchant))
            {
                var displayName = group
                    .OrderByDescending(x => x.Expense.Date)
                    .ThenByDescending(x => x.Expense.Id)
                    .First().Display;

                var defaultCategoryId = group
                    .GroupBy(x => x.Expense.CategoryId)
                    .OrderByDescending(cg => cg.Count())
                    .ThenByDescending(cg => cg.Max(x => x.Expense.Date))
                    .ThenBy(cg => cg.Key)
                    .First().Key;

                merchant = new Merchant
                {
                    Name = displayName,
                    NormalizedName = group.Key,
                    DefaultCategoryId = defaultCategoryId,
                    IsArchived = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                context.Merchants.Add(merchant);
                await context.SaveChangesAsync(ct);
                byNormalizedName[group.Key] = merchant;
                createdCount++;
            }

            foreach (var item in group)
            {
                item.Expense.MerchantId = merchant.Id;
                // Preserve historical Merchant text as-is for compatibility
            }
        }

        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (createdCount > 0)
        {
            logger.LogInformation("Migrerade {Count} butiker från befintliga utgifter till butiksregistret.", createdCount);
        }
    }
}
