using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Result of evaluating <see cref="CalendarVisibilityPolicy"/> for a calendar item and viewer context.
/// </summary>
public sealed record CalendarVisibilityEvaluation(
    bool IsVisible,
    bool IsDetailsRedacted,
    CalendarVisibility EffectiveVisibility);

/// <summary>
/// Pure domain policy that resolves effective calendar visibility and redacts event details
/// for non-owner viewers according to <see cref="CalendarVisibility"/> and provider privacy flags.
/// </summary>
/// <remarks>
/// SECURITY LIMITATION: PHEW! currently does not have individual user authentication.
/// This policy enforces presentation and filtering rules ONLY — it is NOT a security boundary.
/// Any user with access to the PHEW! installation can switch the active family member context.
/// When individual authentication is introduced in a future phase, <c>viewerFamilyMemberId</c>
/// should be derived server-side from the authenticated user's linked <see cref="FamilyMember"/>.
/// </remarks>
public static class CalendarVisibilityPolicy
{
    public const string BusyOnlyRedactedTitle = "Upptagen";

    /// <summary>
    /// Computes the effective visibility of an event by combining optional event-level overrides,
    /// calendar-source defaults, owner profile defaults, and external provider privacy flags.
    /// </summary>
    public static CalendarVisibility ResolveEffectiveVisibility(
        CalendarVisibility? eventVisibilityOverride,
        CalendarVisibility? sourceDefaultVisibility,
        CalendarVisibility? ownerDefaultVisibility,
        bool isProviderPrivate = false)
    {
        var baseVisibility = eventVisibilityOverride
            ?? sourceDefaultVisibility
            ?? ownerDefaultVisibility
            ?? CalendarVisibility.Family;

        // Never expose details that an external provider has marked private or withheld.
        if (isProviderPrivate && baseVisibility == CalendarVisibility.Family)
        {
            return CalendarVisibility.BusyOnly;
        }

        return baseVisibility;
    }

    /// <summary>
    /// Evaluates whether <paramref name="item"/> should be visible to <paramref name="viewerFamilyMemberId"/>
    /// and whether its details must be redacted.
    /// </summary>
    public static CalendarVisibilityEvaluation Evaluate(
        CalendarTimelineItem item,
        int? viewerFamilyMemberId)
    {
        ArgumentNullException.ThrowIfNull(item);

        var effectiveVisibility = item.IsProviderPrivate && item.EffectiveVisibility == CalendarVisibility.Family
            ? CalendarVisibility.BusyOnly
            : item.EffectiveVisibility;

        var isOwner = viewerFamilyMemberId.HasValue &&
                      item.OwnerFamilyMemberId.HasValue &&
                      viewerFamilyMemberId.Value == item.OwnerFamilyMemberId.Value;

        if (isOwner)
        {
            return new CalendarVisibilityEvaluation(
                IsVisible: true,
                IsDetailsRedacted: false,
                EffectiveVisibility: effectiveVisibility);
        }

        // Shared household events with no personal owner are visible to the family unless provider-private.
        if (item.OwnershipScope == CalendarOwnershipScope.Household && !item.OwnerFamilyMemberId.HasValue)
        {
            if (item.IsProviderPrivate || effectiveVisibility == CalendarVisibility.BusyOnly)
            {
                return new CalendarVisibilityEvaluation(
                    IsVisible: true,
                    IsDetailsRedacted: true,
                    EffectiveVisibility: CalendarVisibility.BusyOnly);
            }

            if (effectiveVisibility == CalendarVisibility.OwnerOnly)
            {
                return new CalendarVisibilityEvaluation(
                    IsVisible: false,
                    IsDetailsRedacted: true,
                    EffectiveVisibility: effectiveVisibility);
            }

            return new CalendarVisibilityEvaluation(
                IsVisible: true,
                IsDetailsRedacted: false,
                EffectiveVisibility: effectiveVisibility);
        }

        return effectiveVisibility switch
        {
            CalendarVisibility.Family => new CalendarVisibilityEvaluation(
                IsVisible: true,
                IsDetailsRedacted: false,
                EffectiveVisibility: CalendarVisibility.Family),
            CalendarVisibility.BusyOnly => new CalendarVisibilityEvaluation(
                IsVisible: true,
                IsDetailsRedacted: true,
                EffectiveVisibility: CalendarVisibility.BusyOnly),
            CalendarVisibility.OwnerOnly => new CalendarVisibilityEvaluation(
                IsVisible: false,
                IsDetailsRedacted: true,
                EffectiveVisibility: CalendarVisibility.OwnerOnly),
            _ => new CalendarVisibilityEvaluation(
                IsVisible: false,
                IsDetailsRedacted: true,
                EffectiveVisibility: CalendarVisibility.OwnerOnly)
        };
    }

    /// <summary>
    /// Applies visibility rules to <paramref name="item"/>, returning null if hidden from the viewer
    /// or a redacted copy when <see cref="CalendarVisibility.BusyOnly"/> applies.
    /// </summary>
    public static CalendarTimelineItem? Apply(
        CalendarTimelineItem item,
        int? viewerFamilyMemberId)
    {
        ArgumentNullException.ThrowIfNull(item);

        var evaluation = Evaluate(item, viewerFamilyMemberId);
        if (!evaluation.IsVisible)
        {
            return null;
        }

        if (!evaluation.IsDetailsRedacted)
        {
            return item with
            {
                EffectiveVisibility = evaluation.EffectiveVisibility,
                IsDetailsRedacted = false
            };
        }

        return item with
        {
            EffectiveVisibility = evaluation.EffectiveVisibility,
            IsDetailsRedacted = true,
            Title = BusyOnlyRedactedTitle,
            Location = null,
            ReminderMinutesBefore = null,
            Notes = null
        };
    }
}
