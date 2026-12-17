using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public class RecipeRatingService
{
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    internal static Task AcquireWriteLockAsync(CancellationToken cancellationToken = default) =>
        WriteLock.WaitAsync(cancellationToken);

    internal static void ReleaseWriteLock() =>
        WriteLock.Release();

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly RecipeRatingNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RecipeRatingService> _logger;

    public RecipeRatingService(
        IDbContextFactory<AppDbContext> dbFactory,
        RecipeRatingNotifier? notifier = null,
        TimeProvider? timeProvider = null,
        ILogger<RecipeRatingService>? logger = null)
    {
        _dbFactory = dbFactory;
        _notifier = notifier ?? new RecipeRatingNotifier();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<RecipeRatingService>.Instance;
    }

    public RecipeRatingNotifier Notifier => _notifier;
    public long CurrentVersion => _notifier.Version;

    public event Action<long>? OnChanged
    {
        add => _notifier.OnChanged += value;
        remove => _notifier.OnChanged -= value;
    }

    public async Task<RecipeRatingSummary> GetSummaryAsync(
        int recipeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var stars = await db.RecipeRatings
            .AsNoTracking()
            .Where(r => r.RecipeId == recipeId)
            .Select(r => r.Stars)
            .ToListAsync(cancellationToken);

        return SummarizeStars(stars);
    }

    public async Task<Dictionary<int, RecipeRatingSummary>> GetSummariesAsync(
        IEnumerable<int> recipeIds,
        CancellationToken cancellationToken = default)
    {
        var idList = recipeIds.Distinct().ToList();
        if (idList.Count == 0)
        {
            return new Dictionary<int, RecipeRatingSummary>();
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var ratings = await db.RecipeRatings
            .AsNoTracking()
            .Where(r => idList.Contains(r.RecipeId))
            .Select(r => new { r.RecipeId, r.Stars })
            .ToListAsync(cancellationToken);

        return ratings
            .GroupBy(r => r.RecipeId)
            .ToDictionary(
                g => g.Key,
                g => SummarizeStars(g.Select(x => x.Stars)));
    }

    public async Task<RecipeRatingModalDataDto> GetModalDataAsync(
        int recipeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        return await ReadModalAsync(db, recipeId, cancellationToken);
    }

    private static async Task<RecipeRatingModalDataDto> ReadModalAsync(
        AppDbContext db, int recipeId, CancellationToken cancellationToken)
    {
        var activeMembers = await db.FamilyMembers
            .AsNoTracking()
            .Where(m => m.IsActive)
            .OrderBy(m => m.SortOrder)
            .ThenBy(m => m.Name)
            .ThenBy(m => m.Id)
            .ToListAsync(cancellationToken);

        var ratings = await db.RecipeRatings
            .AsNoTracking()
            .Where(r => r.RecipeId == recipeId)
            .ToListAsync(cancellationToken);

        var starsByMemberId = ratings.ToDictionary(r => r.FamilyMemberId, r => r.Stars);
        var rows = activeMembers
            .Select(m => new FamilyMemberRatingRowDto(
                m.Id,
                m.Name,
                starsByMemberId.TryGetValue(m.Id, out var stars) ? stars : null,
                FamilyMemberColorPalette.ResolveOrDefault(m.ColorKey).Key))
            .ToList();

        var summary = RecipeRatingSummary.FromRatings(ratings);
        return new RecipeRatingModalDataDto(recipeId, summary, rows);
    }

    public async Task<RecipeRatingModalDataDto> SaveRatingsAsync(
        int recipeId, IReadOnlyDictionary<int, int?> changes, CancellationToken ct = default)
    {
        if (changes.Values.Any(s => s is < RecipeRating.MinStars or > RecipeRating.MaxStars))
            throw new ArgumentOutOfRangeException(nameof(changes), "Betyg måste vara mellan 1 och 5.");

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await db.Recipes.AnyAsync(r => r.Id == recipeId, ct))
                throw new KeyNotFoundException("Receptet hittades inte.");

            var ids = changes.Keys.ToArray();
            if (await db.FamilyMembers.CountAsync(m => m.IsActive && ids.Contains(m.Id), ct) != ids.Length)
                throw new KeyNotFoundException("En familjemedlem saknas eller är inte längre aktiv.");

            var ratings = await db.RecipeRatings
                .Where(r => r.RecipeId == recipeId && ids.Contains(r.FamilyMemberId))
                .ToDictionaryAsync(r => r.FamilyMemberId, ct);
            var now = _timeProvider.GetUtcNow();
            foreach (var (memberId, stars) in changes)
            {
                ratings.TryGetValue(memberId, out var existing);
                if (existing?.Stars == stars) continue;

                if (stars == null)
                {
                    db.RecipeRatings.Remove(existing!);
                }
                else if (existing == null)
                {
                    db.RecipeRatings.Add(new RecipeRating
                    {
                        RecipeId = recipeId, FamilyMemberId = memberId, Stars = stars.Value,
                        CreatedAt = now, UpdatedAt = now
                    });
                }
                else
                {
                    existing.Stars = stars.Value;
                    existing.UpdatedAt = now;
                }
            }

            var written = await db.SaveChangesAsync(ct);
            var result = await ReadModalAsync(db, recipeId, ct);
            await transaction.CommitAsync(ct);
            if (written > 0) _notifier.NotifyChanged();
            return result;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<RecipeRatingSummary> SetRatingAsync(
        int recipeId,
        int familyMemberId,
        int stars,
        CancellationToken cancellationToken = default)
    {
        if (stars < RecipeRating.MinStars || stars > RecipeRating.MaxStars)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stars),
                $"Betyget måste vara mellan {RecipeRating.MinStars} och {RecipeRating.MaxStars} stjärnor.");
        }

        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

            var recipeExists = await db.Recipes
                .AsNoTracking()
                .AnyAsync(r => r.Id == recipeId, cancellationToken);
            if (!recipeExists)
            {
                throw new KeyNotFoundException($"Recept med ID {recipeId} hittades inte.");
            }

            var memberExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == familyMemberId, cancellationToken);
            if (!memberExists)
            {
                throw new KeyNotFoundException($"Familjemedlem med ID {familyMemberId} hittades inte.");
            }

            var now = _timeProvider.GetUtcNow();
            var existing = await db.RecipeRatings
                .FirstOrDefaultAsync(
                    r => r.RecipeId == recipeId && r.FamilyMemberId == familyMemberId,
                    cancellationToken);

            if (existing != null)
            {
                existing.Stars = stars;
                existing.UpdatedAt = now;
            }
            else
            {
                db.RecipeRatings.Add(new RecipeRating
                {
                    RecipeId = recipeId,
                    FamilyMemberId = familyMemberId,
                    Stars = stars,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            await db.SaveChangesAsync(cancellationToken);

            var allStars = await db.RecipeRatings
                .AsNoTracking()
                .Where(r => r.RecipeId == recipeId)
                .Select(r => r.Stars)
                .ToListAsync(cancellationToken);

            var summary = SummarizeStars(allStars);
            _logger.LogInformation(
                "Sparade betyg {Stars} för recept {RecipeId} och familjemedlem {FamilyMemberId}",
                stars,
                recipeId,
                familyMemberId);

            _notifier.NotifyChanged();
            return summary;
        }
        finally
        {
            WriteLock.Release();
        }
    }

    public async Task<RecipeRatingModalDataDto> ClearRatingAsync(
        int recipeId, int familyMemberId, CancellationToken cancellationToken = default)
    {
        await WriteLock.WaitAsync(cancellationToken);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            var deleted = await db.RecipeRatings
                .Where(r => r.RecipeId == recipeId && r.FamilyMemberId == familyMemberId)
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted > 0)
            {
                _notifier.NotifyChanged();
            }

            return await GetModalDataAsync(recipeId, cancellationToken);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static RecipeRatingSummary SummarizeStars(IEnumerable<int> stars)
    {
        int count = 0;
        long sum = 0;
        foreach (var s in stars)
        {
            if (s >= RecipeRating.MinStars && s <= RecipeRating.MaxStars)
            {
                sum += s;
                count++;
            }
        }

        return count == 0
            ? RecipeRatingSummary.Empty
            : new RecipeRatingSummary((double)sum / count, count);
    }
}
