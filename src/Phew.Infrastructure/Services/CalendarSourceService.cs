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
    public const string DefaultSharedCalendarName = "Familjekalender";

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
        var remindersEnabled = normalized.RemindersEnabled ?? !isExternal;

        var entity = new CalendarSource
        {
            Provider = normalized.Provider,
            SubscriptionType = normalized.SubscriptionType,
            OwnershipScope = normalized.OwnershipScope,
            OwnerFamilyMemberId = normalized.OwnerFamilyMemberId,
            ExternalCalendarAccountId = normalized.ExternalCalendarAccountId,
            ExternalCalendarId = normalized.ExternalCalendarId,
            DisplayName = normalized.DisplayName,
            ColorKey = normalized.ColorKey,
            IsEnabled = normalized.IsEnabled,
            DefaultVisibility = normalized.DefaultVisibility,
            RemindersEnabled = remindersEnabled,
            AllowDuplicateReminders = normalized.AllowDuplicateReminders,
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
        entity.SubscriptionType = normalized.SubscriptionType;
        entity.OwnershipScope = normalized.OwnershipScope;
        entity.OwnerFamilyMemberId = normalized.OwnerFamilyMemberId;
        entity.ExternalCalendarAccountId = normalized.ExternalCalendarAccountId;
        entity.ExternalCalendarId = normalized.ExternalCalendarId;
        entity.DisplayName = normalized.DisplayName;
        entity.ColorKey = normalized.ColorKey;
        entity.IsEnabled = normalized.IsEnabled;
        entity.DefaultVisibility = normalized.DefaultVisibility;
        if (normalized.RemindersEnabled.HasValue)
        {
            entity.RemindersEnabled = normalized.RemindersEnabled.Value;
        }
        entity.AllowDuplicateReminders = normalized.AllowDuplicateReminders;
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

    public async Task<Dictionary<int, int>> GetNativeEventCountsBySourceAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.CalendarSourceId != null)
            .GroupBy(e => e.CalendarSourceId!.Value)
            .Select(g => new { SourceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SourceId, x => x.Count, cancellationToken);
    }

    public async Task<CalendarSourceDeletePreviewDto?> GetDeletePreviewAsync(
        int sourceId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var source = await db.CalendarSources
            .AsNoTracking()
            .Include(s => s.OwnerFamilyMember)
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken);

        if (source == null)
            return null;

        var eventCount = await db.CalendarEvents
            .AsNoTracking()
            .CountAsync(e => e.CalendarSourceId == sourceId, cancellationToken);

        var blockReason = GetPersonalSourceDeleteBlockReason(source);
        var targets = new List<CalendarSourceTargetOptionDto>();

        if (blockReason == null)
        {
            var eligibleTargets = await db.CalendarSources
                .AsNoTracking()
                .Include(s => s.OwnerFamilyMember)
                .Where(s => s.Id != sourceId &&
                            (s.Provider == CalendarSourceProvider.SharedFamily ||
                             s.Provider == CalendarSourceProvider.NativePhew))
                .ToListAsync(cancellationToken);

            targets = eligibleTargets
                .OrderBy(s => s.OwnershipScope)
                .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(s => new CalendarSourceTargetOptionDto
                {
                    Id = s.Id,
                    DisplayName = s.DisplayName,
                    OwnershipScope = s.OwnershipScope,
                    OwnerName = s.OwnerFamilyMember?.Name
                })
                .ToList();

            if (eventCount > 0 && targets.Count == 0)
            {
                blockReason = "Det finns ingen annan kalender att flytta händelserna till. Borttagning är blockerad för att skydda dina händelser.";
            }
        }

        return new CalendarSourceDeletePreviewDto
        {
            SourceId = source.Id,
            DisplayName = source.DisplayName,
            EventCount = eventCount,
            CanDelete = blockReason == null,
            BlockReason = blockReason,
            AvailableMoveTargets = targets
        };
    }

    /// <summary>
    /// Safely deletes a personal native PHEW! calendar source.
    /// Blocks deletion of the shared household calendar and external calendar sources.
    /// When the personal source contains events, requires a valid native/shared <paramref name="moveEventsToSourceId"/>
    /// target and atomically moves all events to it without losing history or deleting any events.
    /// </summary>
    public async Task<CalendarSourceDeleteResultDto> DeletePersonalNativeSourceSafelyAsync(
        int sourceId,
        int? moveEventsToSourceId = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var source = await db.CalendarSources
            .FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken)
            ?? throw new KeyNotFoundException($"Kalenderkälla med ID {sourceId} hittades inte.");

        var blockReason = GetPersonalSourceDeleteBlockReason(source);
        if (blockReason != null)
            throw new InvalidOperationException(blockReason);

        var eventCount = await db.CalendarEvents
            .CountAsync(e => e.CalendarSourceId == sourceId, cancellationToken);

        int movedCount = 0;
        int? targetIdUsed = null;

        if (eventCount > 0)
        {
            if (moveEventsToSourceId is not > 0)
            {
                throw new InvalidOperationException(
                    $"Kalendern \"{source.DisplayName}\" innehåller {eventCount} händelser. Välj en kalender att flytta händelserna till innan borttagning.");
            }

            if (moveEventsToSourceId.Value == sourceId)
            {
                throw new InvalidOperationException("Händelser kan inte flyttas till kalendern som ska tas bort.");
            }

            var target = await db.CalendarSources
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == moveEventsToSourceId.Value, cancellationToken)
                ?? throw new InvalidOperationException("Vald målkalender hittades inte.");

            if (target.IsExternalProvider)
            {
                throw new InvalidOperationException("Händelser kan endast flyttas till en inbyggd eller gemensam PHEW!-kalender.");
            }

            var now = _timeProvider.GetUtcNow();
            movedCount = await db.CalendarEvents
                .Where(e => e.CalendarSourceId == sourceId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(e => e.CalendarSourceId, target.Id)
                        .SetProperty(e => e.UpdatedAt, now),
                    cancellationToken);

            targetIdUsed = target.Id;
        }

        db.CalendarSources.Remove(source);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation(
            "Tog bort personlig kalenderkälla {SourceId} ('{DisplayName}'). Flyttade {MovedCount} händelser till källa {TargetSourceId}.",
            sourceId, source.DisplayName, movedCount, targetIdUsed);

        return new CalendarSourceDeleteResultDto
        {
            Deleted = true,
            DeletedSourceId = sourceId,
            MovedEventCount = movedCount,
            MovedToSourceId = targetIdUsed
        };
    }

    public static bool CanDeletePersonalSource(CalendarSource source) =>
        GetPersonalSourceDeleteBlockReason(source) == null;

    private static string? GetPersonalSourceDeleteBlockReason(CalendarSource source)
    {
        if (source.Provider == CalendarSourceProvider.SharedFamily ||
            source.OwnershipScope == CalendarOwnershipScope.Household)
        {
            return "Den gemensamma familjekalendern får inte tas bort.";
        }

        if (source.IsExternalProvider)
        {
            return "Externa kalendrar hanteras via framtida frånkoppling och kan inte tas bort här.";
        }

        return null;
    }

    /// <summary>
    /// Ensures the household has a single shared native PHEW! calendar source and safely associates
    /// existing unowned native events (<c>CalendarSourceId == null &amp;&amp; OwnerFamilyMemberId == null</c>)
    /// with it without modifying historical ownership or participant data.
    /// Safe and idempotent across repeated application startups.
    /// </summary>
    public static async Task<CalendarSource> EnsureSharedHouseholdSourceAsync(
        AppDbContext db,
        ILogger? logger = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var existing = await db.CalendarSources
            .Where(s => s.Provider == CalendarSourceProvider.SharedFamily &&
                        s.OwnershipScope == CalendarOwnershipScope.Household &&
                        s.OwnerFamilyMemberId == null)
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var createdNew = false;
        if (existing == null)
        {
            var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
            existing = new CalendarSource
            {
                Provider = CalendarSourceProvider.SharedFamily,
                OwnershipScope = CalendarOwnershipScope.Household,
                OwnerFamilyMemberId = null,
                DisplayName = DefaultSharedCalendarName,
                ColorKey = FamilyMemberColorPalette.DefaultKey,
                IsEnabled = true,
                DefaultVisibility = CalendarVisibility.Family,
                RemindersEnabled = true,
                AllowDuplicateReminders = false,
                SyncStatus = CalendarSyncStatus.NotApplicable,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.CalendarSources.Add(existing);
            await db.SaveChangesAsync(cancellationToken);
            createdNew = true;
            logger?.LogInformation("Initierade gemensam familjekalenderkälla {SourceId} ('{DisplayName}').", existing.Id, existing.DisplayName);
        }

        // Safely associate existing unowned native events that have no CalendarSourceId yet.
        // Historical ownership (OwnerFamilyMemberId) and participants are never modified.
        var linkedCount = await db.CalendarEvents
            .Where(e => e.CalendarSourceId == null && e.OwnerFamilyMemberId == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(e => e.CalendarSourceId, existing.Id),
                cancellationToken);

        if (createdNew || linkedCount > 0)
        {
            logger?.LogInformation("Kopplade {Count} befintliga kalenderhändelser till gemensam familjekalender {SourceId}.", linkedCount, existing.Id);
        }

        return existing;
    }

    public async Task<CalendarSource> EnsureSharedHouseholdSourceAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        return await EnsureSharedHouseholdSourceAsync(db, _logger, _timeProvider, cancellationToken);
    }

    /// <summary>
    /// Lazily ensures a personal native PHEW! calendar source exists for <paramref name="ownerFamilyMemberId"/>.
    /// Does not create duplicates if one already exists.
    /// </summary>
    public async Task<CalendarSource> EnsurePersonalNativeSourceAsync(
        int ownerFamilyMemberId,
        CancellationToken cancellationToken = default)
    {
        if (ownerFamilyMemberId <= 0)
            throw new ArgumentException("Ogiltigt familjemedlems-ID.", nameof(ownerFamilyMemberId));

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        var member = await db.FamilyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == ownerFamilyMemberId, cancellationToken)
            ?? throw new KeyNotFoundException($"Familjemedlem med ID {ownerFamilyMemberId} hittades inte.");

        var existing = await db.CalendarSources
            .Include(s => s.OwnerFamilyMember)
            .Where(s => s.Provider == CalendarSourceProvider.NativePhew &&
                        s.OwnershipScope == CalendarOwnershipScope.Personal &&
                        s.OwnerFamilyMemberId == ownerFamilyMemberId)
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing != null)
            return existing;

        var now = _timeProvider.GetUtcNow();
        var displayName = member.Name.EndsWith("s", StringComparison.OrdinalIgnoreCase)
            ? $"{member.Name} kalender"
            : $"{member.Name}s kalender";
        if (displayName.Length > CalendarSource.MaxDisplayNameLength)
        {
            displayName = displayName[..CalendarSource.MaxDisplayNameLength];
        }

        var created = new CalendarSource
        {
            Provider = CalendarSourceProvider.NativePhew,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = member.Id,
            DisplayName = displayName,
            ColorKey = null, // Inherits FamilyMember.ColorKey unless customized
            IsEnabled = true,
            DefaultVisibility = member.DefaultCalendarVisibility,
            RemindersEnabled = true,
            AllowDuplicateReminders = false,
            SyncStatus = CalendarSyncStatus.NotApplicable,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.CalendarSources.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        created.OwnerFamilyMember = member;

        _notifier.NotifyChanged();
        _logger.LogInformation(
            "Skapade personlig PHEW!-kalenderkälla {SourceId} för familjemedlem {MemberId} ('{MemberName}').",
            created.Id, member.Id, member.Name);

        return created;
    }

    private static NormalizedSourceInput ValidateAndNormalizeInput(CalendarSourceInput input)
    {
        if (!Enum.IsDefined(input.Provider))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig kalenderleverantör.");

        if (!Enum.IsDefined(input.SubscriptionType))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig prenumerationstyp.");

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
            input.SubscriptionType,
            input.OwnershipScope,
            input.OwnershipScope == CalendarOwnershipScope.Personal ? input.OwnerFamilyMemberId : null,
            input.ExternalCalendarAccountId,
            externalId,
            displayName,
            normalizedColorKey,
            input.IsEnabled,
            input.DefaultVisibility,
            input.RemindersEnabled,
            input.AllowDuplicateReminders,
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
        CalendarSubscriptionType SubscriptionType,
        CalendarOwnershipScope OwnershipScope,
        int? OwnerFamilyMemberId,
        int? ExternalCalendarAccountId,
        string? ExternalCalendarId,
        string DisplayName,
        string? ColorKey,
        bool IsEnabled,
        CalendarVisibility DefaultVisibility,
        bool? RemindersEnabled,
        bool AllowDuplicateReminders,
        string? SyncMetadataJson,
        string? ProviderAccountHint);
}
