using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Manages persistent <see cref="CalendarSource"/> definitions for personal family member calendars
/// and household-owned shared calendars.
/// </summary>
public class CalendarSourceService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly CalendarNotifier _notifier;
    private readonly ILogger<CalendarSourceService> _logger;
    private readonly TimeProvider _timeProvider;

    public CalendarSourceService(
        IDbContextFactory<AppDbContext> dbFactory,
        CalendarNotifier notifier,
        ILogger<CalendarSourceService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _notifier = notifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<CalendarSource>> GetAllAsync(
        bool includeDisabled = true,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<CalendarSource> query = db.CalendarSources
            .AsNoTracking()
            .Include(s => s.OwnerFamilyMember);

        if (!includeDisabled)
        {
            query = query.Where(s => s.IsEnabled);
        }

        var sources = await query.ToListAsync(cancellationToken);

        return sources
            .OrderBy(s => s.OwnershipScope)
            .ThenBy(s => s.OwnerFamilyMember?.SortOrder ?? int.MaxValue)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .ToList();
    }

    public async Task<List<CalendarSource>> GetByOwnerAsync(
        int ownerFamilyMemberId,
        bool includeDisabled = true,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<CalendarSource> query = db.CalendarSources
            .AsNoTracking()
            .Include(s => s.OwnerFamilyMember)
            .Where(s => s.OwnershipScope == CalendarOwnershipScope.Personal &&
                        s.OwnerFamilyMemberId == ownerFamilyMemberId);

        if (!includeDisabled)
        {
            query = query.Where(s => s.IsEnabled);
        }

        var sources = await query.ToListAsync(cancellationToken);
        return sources
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .ToList();
    }

    public async Task<List<CalendarSource>> GetHouseholdSourcesAsync(
        bool includeDisabled = true,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<CalendarSource> query = db.CalendarSources
            .AsNoTracking()
            .Where(s => s.OwnershipScope == CalendarOwnershipScope.Household &&
                        s.OwnerFamilyMemberId == null);

        if (!includeDisabled)
        {
            query = query.Where(s => s.IsEnabled);
        }

        var sources = await query.ToListAsync(cancellationToken);
        return sources
            .OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .ToList();
    }

    public async Task<CalendarSource?> GetByIdAsync(
        int sourceId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.CalendarSources
            .AsNoTracking()
            .Include(s => s.OwnerFamilyMember)
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken);
    }

    public async Task<CalendarSource> CreateSourceAsync(
        CalendarSourceInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = ValidateAndNormalizeInput(input);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        if (normalized.OwnershipScope == CalendarOwnershipScope.Personal)
        {
            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == normalized.OwnerFamilyMemberId!.Value, cancellationToken);

            if (!ownerExists)
                throw new ArgumentException($"Familjemedlem med ID {normalized.OwnerFamilyMemberId!.Value} hittades inte.", nameof(input));
        }

        var now = _timeProvider.GetUtcNow();
        var isExternal = CalendarProviderCatalog.IsExternal(normalized.Provider);
        var initialSyncStatus = !isExternal
            ? CalendarSyncStatus.NotApplicable
            : (normalized.IsEnabled ? CalendarSyncStatus.Pending : CalendarSyncStatus.Disabled);

        var entity = new CalendarSource
        {
            Provider = normalized.Provider,
            OwnershipScope = normalized.OwnershipScope,
            OwnerFamilyMemberId = normalized.OwnerFamilyMemberId,
            ExternalCalendarId = normalized.ExternalCalendarId,
            DisplayName = normalized.DisplayName,
            ColorKey = normalized.ColorKey,
            IsEnabled = normalized.IsEnabled,
            DefaultVisibility = normalized.DefaultVisibility,
            SyncStatus = initialSyncStatus,
            SyncMetadataJson = normalized.SyncMetadataJson,
            ProviderAccountHint = normalized.ProviderAccountHint,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.CalendarSources.Add(entity);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new InvalidOperationException(
                "En kalenderkälla med samma leverantör, ägare och externa kalender-ID finns redan.",
                ex);
        }

        _notifier.NotifyChanged();
        _logger.LogInformation(
            "Skapade kalenderkälla {SourceId} ('{DisplayName}', {Provider}, {Scope})",
            entity.Id, entity.DisplayName, entity.Provider, entity.OwnershipScope);

        return entity;
    }

    public async Task<CalendarSource> UpdateSourceAsync(
        int sourceId,
        CalendarSourceInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var normalized = ValidateAndNormalizeInput(input);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var entity = await db.CalendarSources
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderkälla med ID {sourceId} hittades inte.");

        if (normalized.OwnershipScope == CalendarOwnershipScope.Personal)
        {
            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == normalized.OwnerFamilyMemberId!.Value, cancellationToken);

            if (!ownerExists)
                throw new ArgumentException($"Familjemedlem med ID {normalized.OwnerFamilyMemberId!.Value} hittades inte.", nameof(input));
        }

        entity.Provider = normalized.Provider;
        entity.OwnershipScope = normalized.OwnershipScope;
        entity.OwnerFamilyMemberId = normalized.OwnerFamilyMemberId;
        entity.ExternalCalendarId = normalized.ExternalCalendarId;
        entity.DisplayName = normalized.DisplayName;
        entity.ColorKey = normalized.ColorKey;
        entity.IsEnabled = normalized.IsEnabled;
        entity.DefaultVisibility = normalized.DefaultVisibility;
        entity.SyncMetadataJson = normalized.SyncMetadataJson;
        entity.ProviderAccountHint = normalized.ProviderAccountHint;

        if (!CalendarProviderCatalog.IsExternal(entity.Provider))
        {
            entity.SyncStatus = CalendarSyncStatus.NotApplicable;
        }
        else if (!entity.IsEnabled)
        {
            entity.SyncStatus = CalendarSyncStatus.Disabled;
        }
        else if (entity.SyncStatus is CalendarSyncStatus.Disabled or CalendarSyncStatus.NotApplicable)
        {
            entity.SyncStatus = entity.LastSyncedAtUtc.HasValue
                ? CalendarSyncStatus.Synced
                : CalendarSyncStatus.Pending;
        }

        entity.UpdatedAt = _timeProvider.GetUtcNow();

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw new InvalidOperationException(
                "En kalenderkälla med samma leverantör, ägare och externa kalender-ID finns redan.",
                ex);
        }

        _notifier.NotifyChanged();
        return entity;
    }

    public async Task<CalendarSource> SetEnabledAsync(
        int sourceId,
        bool isEnabled,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var entity = await db.CalendarSources
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderkälla med ID {sourceId} hittades inte.");

        if (entity.IsEnabled == isEnabled)
            return entity;

        entity.IsEnabled = isEnabled;
        if (CalendarProviderCatalog.IsExternal(entity.Provider))
        {
            entity.SyncStatus = isEnabled
                ? (entity.LastSyncedAtUtc.HasValue ? CalendarSyncStatus.Synced : CalendarSyncStatus.Pending)
                : CalendarSyncStatus.Disabled;
        }

        entity.UpdatedAt = _timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);

        _notifier.NotifyChanged();
        return entity;
    }

    /// <summary>
    /// Safely deletes a <see cref="CalendarSource"/> and its imported <see cref="ExternalCalendarEvent"/> records.
    /// Native <see cref="CalendarEvent"/> records referencing this source are unlinked (<c>CalendarSourceId = null</c>)
    /// and NEVER deleted.
    /// </summary>
    public async Task<bool> DeleteSourceAsync(
        int sourceId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var entity = await db.CalendarSources
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken);

        if (entity == null)
            return false;

        // Explicitly unlink native PHEW! calendar events so deleting a source never removes native data.
        await db.CalendarEvents
            .Where(e => e.CalendarSourceId == sourceId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(e => e.CalendarSourceId, (int?)null),
                cancellationToken);

        // Remove imported external events belonging exclusively to this source.
        await db.ExternalCalendarEvents
            .Where(e => e.CalendarSourceId == sourceId)
            .ExecuteDeleteAsync(cancellationToken);

        db.CalendarSources.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Raderade kalenderkälla {SourceId} ('{DisplayName}')", sourceId, entity.DisplayName);
        return true;
    }

    private static NormalizedSourceInput ValidateAndNormalizeInput(CalendarSourceInput input)
    {
        if (!Enum.IsDefined(input.Provider))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig kalenderleverantör.");

        if (!Enum.IsDefined(input.OwnershipScope))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig ägaromfattning.");

        if (!Enum.IsDefined(input.DefaultVisibility))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig synlighetsnivå.");

        var displayName = (input.DisplayName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Ange ett visningsnamn för kalenderkällan.", nameof(input));

        if (displayName.Length > CalendarSource.MaxDisplayNameLength)
            throw new ArgumentException($"Visningsnamnet får vara högst {CalendarSource.MaxDisplayNameLength} tecken.", nameof(input));

        if (input.Provider == CalendarSourceProvider.SharedFamily &&
            input.OwnershipScope != CalendarOwnershipScope.Household)
        {
            throw new ArgumentException("En gemensam familjekalender måste ha hushållsägarskap.", nameof(input));
        }

        if (input.OwnershipScope == CalendarOwnershipScope.Personal && input.OwnerFamilyMemberId is not > 0)
            throw new ArgumentException("En personlig kalenderkälla måste vara kopplad till en familjemedlem.", nameof(input));

        if (input.OwnershipScope == CalendarOwnershipScope.Household && input.OwnerFamilyMemberId.HasValue)
            throw new ArgumentException("En gemensam hushållskalender får inte ha en individuell familjemedlem som ägare.", nameof(input));

        string? normalizedColorKey = null;
        if (!string.IsNullOrWhiteSpace(input.ColorKey))
        {
            if (!FamilyMemberColorPalette.TryNormalizeKey(input.ColorKey, out var parsedColor))
                throw new ArgumentException("Ogiltig färg för kalenderkälla.", nameof(input));

            normalizedColorKey = parsedColor;
        }

        var externalId = TrimOrNull(input.ExternalCalendarId, CalendarSource.MaxExternalCalendarIdLength, "Externt kalender-ID");
        var syncMetadata = TrimOrNull(input.SyncMetadataJson, CalendarSource.MaxSyncMetadataJsonLength, "Synkroniseringsmetadata");
        var accountHint = TrimOrNull(input.ProviderAccountHint, CalendarSource.MaxProviderAccountHintLength, "Kontoetikett");

        return new NormalizedSourceInput(
            input.Provider,
            input.OwnershipScope,
            input.OwnershipScope == CalendarOwnershipScope.Personal ? input.OwnerFamilyMemberId : null,
            externalId,
            displayName,
            normalizedColorKey,
            input.IsEnabled,
            input.DefaultVisibility,
            syncMetadata,
            accountHint);
    }

    private static string? TrimOrNull(string? value, int maxLength, string fieldLabel)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{fieldLabel} får vara högst {maxLength} tecken.");

        return trimmed;
    }

    private sealed record NormalizedSourceInput(
        CalendarSourceProvider Provider,
        CalendarOwnershipScope OwnershipScope,
        int? OwnerFamilyMemberId,
        string? ExternalCalendarId,
        string DisplayName,
        string? ColorKey,
        bool IsEnabled,
        CalendarVisibility DefaultVisibility,
        string? SyncMetadataJson,
        string? ProviderAccountHint);
}
