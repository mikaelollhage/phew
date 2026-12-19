using Phew.Core.Interfaces;
using Phew.Core.Models;

namespace Phew.Core.Services;

/// <summary>
/// Central registry of supported calendar source providers and their architectural capabilities.
/// External providers are registered as metadata descriptors only; concrete OAuth/sync adapters
/// will be added in future CAL-2 phases.
/// </summary>
public static class CalendarProviderCatalog
{
    public static readonly IReadOnlyList<CalendarProviderDescriptor> All =
    [
        new(
            Provider: CalendarSourceProvider.NativePhew,
            DisplayName: "PHEW! Kalender",
            IsExternal: false,
            SupportsIncrementalSync: false,
            SupportsWriteBack: true,
            RequiresServerSideCredentials: false),
        new(
            Provider: CalendarSourceProvider.SharedFamily,
            DisplayName: "Gemensam familjekalender",
            IsExternal: false,
            SupportsIncrementalSync: false,
            SupportsWriteBack: true,
            RequiresServerSideCredentials: false),
        new(
            Provider: CalendarSourceProvider.GoogleCalendar,
            DisplayName: "Google Kalender",
            IsExternal: true,
            SupportsIncrementalSync: true,
            SupportsWriteBack: false,
            RequiresServerSideCredentials: true),
        new(
            Provider: CalendarSourceProvider.MicrosoftOutlook,
            DisplayName: "Microsoft Outlook",
            IsExternal: true,
            SupportsIncrementalSync: true,
            SupportsWriteBack: false,
            RequiresServerSideCredentials: true),
        new(
            Provider: CalendarSourceProvider.AppleICloud,
            DisplayName: "Apple Kalender (iCloud)",
            IsExternal: true,
            SupportsIncrementalSync: true,
            SupportsWriteBack: false,
            RequiresServerSideCredentials: true),
        new(
            Provider: CalendarSourceProvider.IcsSubscription,
            DisplayName: "ICS / iCalendar-prenumeration",
            IsExternal: true,
            SupportsIncrementalSync: true,
            SupportsWriteBack: false,
            RequiresServerSideCredentials: true)
    ];

    private static readonly Dictionary<CalendarSourceProvider, CalendarProviderDescriptor> ByProvider =
        All.ToDictionary(d => d.Provider);

    public static CalendarProviderDescriptor GetDescriptor(CalendarSourceProvider provider) =>
        ByProvider.TryGetValue(provider, out var descriptor)
            ? descriptor
            : throw new ArgumentOutOfRangeException(nameof(provider), provider, "Okänd kalenderleverantör.");

    public static bool IsExternal(CalendarSourceProvider provider) =>
        GetDescriptor(provider).IsExternal;
}
