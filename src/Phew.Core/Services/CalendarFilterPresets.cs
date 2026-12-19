namespace Phew.Core.Services;

/// <summary>
/// High-level, user-friendly calendar filter presets surfaced in the simplified calendar filter UI.
/// </summary>
public enum CalendarFilterPreset
{
    All = 0,
    Mine = 1,
    MineAndShared = 2,
    Custom = 3
}

/// <summary>
/// Pure domain helper mapping <see cref="CalendarFilterPreset"/> and active family member context
/// to <see cref="CalendarFilterCriteria"/> without losing ownership/participation/visibility semantics.
/// </summary>
public static class CalendarFilterPresets
{
    /// <summary>
    /// Returns the default filter preset for the given active family member profile:
    /// - Household view (<c>null</c>): <see cref="CalendarFilterPreset.All"/>
    /// - Personal profile (non-null): <see cref="CalendarFilterPreset.MineAndShared"/>
    /// </summary>
    public static CalendarFilterPreset GetDefaultPreset(int? activeFamilyMemberId) =>
        activeFamilyMemberId.HasValue
            ? CalendarFilterPreset.MineAndShared
            : CalendarFilterPreset.All;

    public static CalendarFilterCriteria BuildCriteria(
        CalendarFilterPreset preset,
        int? activeFamilyMemberId,
        CalendarFilterCriteria? existingCustomCriteria = null)
    {
        return preset switch
        {
            CalendarFilterPreset.All => CalendarFilterCriteria.All(activeFamilyMemberId),
            CalendarFilterPreset.Mine => activeFamilyMemberId.HasValue
                ? CalendarFilterCriteria.MyEventsOnly(activeFamilyMemberId.Value, includeParticipating: true)
                : CalendarFilterCriteria.All(null),
            CalendarFilterPreset.MineAndShared => activeFamilyMemberId.HasValue
                ? CalendarFilterCriteria.MyAndSharedEvents(activeFamilyMemberId.Value, includeParticipating: true)
                : CalendarFilterCriteria.All(null),
            CalendarFilterPreset.Custom => (existingCustomCriteria ?? CalendarFilterCriteria.All(activeFamilyMemberId)) with
            {
                ActiveFamilyMemberId = activeFamilyMemberId
            },
            _ => CalendarFilterCriteria.All(activeFamilyMemberId)
        };
    }

    /// <summary>
    /// Resolves the preset and criteria when the user switches the active family member profile.
    /// When the user has NOT manually overridden the filter, applies the new profile's default preset.
    /// When the user HAS manually chosen a preset/custom filter, preserves their choice where valid
    /// (falling back to <see cref="CalendarFilterPreset.All"/> if a personal-only preset is active
    /// when switching to household view).
    /// </summary>
    public static (CalendarFilterPreset Preset, CalendarFilterCriteria Criteria) ResolveOnProfileSwitch(
        CalendarFilterPreset currentPreset,
        bool hasUserOverride,
        int? nextActiveFamilyMemberId,
        CalendarFilterCriteria currentCriteria)
    {
        ArgumentNullException.ThrowIfNull(currentCriteria);

        if (!hasUserOverride)
        {
            var defaultPreset = GetDefaultPreset(nextActiveFamilyMemberId);
            return (defaultPreset, BuildCriteria(defaultPreset, nextActiveFamilyMemberId));
        }

        if (!nextActiveFamilyMemberId.HasValue &&
            currentPreset is CalendarFilterPreset.Mine or CalendarFilterPreset.MineAndShared)
        {
            return (CalendarFilterPreset.All, CalendarFilterCriteria.All(null));
        }

        if (currentPreset == CalendarFilterPreset.Custom)
        {
            return (CalendarFilterPreset.Custom, currentCriteria with { ActiveFamilyMemberId = nextActiveFamilyMemberId });
        }

        return (currentPreset, BuildCriteria(currentPreset, nextActiveFamilyMemberId, currentCriteria));
    }
}
