using FluentAssertions;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class CalendarArchitecturePolicyTests
{
    private static CalendarTimelineItem MakeItem(
        CalendarEventOrigin origin = CalendarEventOrigin.Native,
        int? calendarSourceId = null,
        CalendarSourceProvider provider = CalendarSourceProvider.NativePhew,
        CalendarOwnershipScope scope = CalendarOwnershipScope.Household,
        int? ownerId = null,
        IReadOnlyList<int>? participantIds = null,
        CalendarVisibility visibility = CalendarVisibility.Family,
        bool isProviderPrivate = false,
        bool isSourceEnabled = true,
        bool isCancelled = false,
        string title = "Händelse",
        string? location = "Hemma",
        string? notes = "Detaljer") =>
        new()
        {
            Origin = origin,
            NativeCalendarEventId = origin == CalendarEventOrigin.Native ? 1 : null,
            ExternalCalendarEventId = origin == CalendarEventOrigin.External ? 10 : null,
            CalendarSourceId = calendarSourceId,
            SourceProvider = provider,
            IsSourceEnabled = isSourceEnabled,
            OwnershipScope = scope,
            OwnerFamilyMemberId = ownerId,
            ParticipantMemberIds = participantIds ?? [],
            EffectiveVisibility = visibility,
            IsProviderPrivate = isProviderPrivate,
            Date = new DateOnly(2026, 12, 20),
            IsAllDay = false,
            StartTime = new TimeOnly(10, 0),
            EndTime = new TimeOnly(11, 0),
            Title = title,
            Location = location,
            Notes = notes,
            IsCancelled = isCancelled
        };

    [Fact]
    public void ProviderCatalog_ShouldExposeAllProvidersWithExpectedCapabilities()
    {
        CalendarProviderCatalog.All.Should().HaveCount(6);

        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.NativePhew).Should().BeFalse();
        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.SharedFamily).Should().BeFalse();
        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.GoogleCalendar).Should().BeTrue();
        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.MicrosoftOutlook).Should().BeTrue();
        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.AppleICloud).Should().BeTrue();
        CalendarProviderCatalog.IsExternal(CalendarSourceProvider.IcsSubscription).Should().BeTrue();

        CalendarProviderCatalog.GetDescriptor(CalendarSourceProvider.GoogleCalendar)
            .RequiresServerSideCredentials.Should().BeTrue();
        CalendarProviderCatalog.GetDescriptor(CalendarSourceProvider.IcsSubscription)
            .RequiresServerSideCredentials.Should().BeTrue();
        CalendarProviderCatalog.GetDescriptor(CalendarSourceProvider.IcsSubscription)
            .SupportsWriteBack.Should().BeFalse();
        CalendarProviderCatalog.GetDescriptor(CalendarSourceProvider.NativePhew)
            .RequiresServerSideCredentials.Should().BeFalse();
    }

    [Fact]
    public void VisibilityPolicy_FamilyVisibility_ShouldShowFullDetailsToOtherViewer()
    {
        var item = MakeItem(scope: CalendarOwnershipScope.Personal, ownerId: 1, visibility: CalendarVisibility.Family, title: "Tandläkare");

        var result = CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 2);

        result.Should().NotBeNull();
        result!.IsDetailsRedacted.Should().BeFalse();
        result.Title.Should().Be("Tandläkare");
        result.Location.Should().Be("Hemma");
        result.Notes.Should().Be("Detaljer");
    }

    [Fact]
    public void VisibilityPolicy_BusyOnly_ShouldRedactDetailsForNonOwnerAndShowFullDetailsForOwner()
    {
        var item = MakeItem(
            scope: CalendarOwnershipScope.Personal,
            ownerId: 1,
            visibility: CalendarVisibility.BusyOnly,
            title: "Läkarmöte",
            location: "Vårdcentralen",
            notes: "Privat anteckning");

        var forOwner = CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 1);
        forOwner.Should().NotBeNull();
        forOwner!.IsDetailsRedacted.Should().BeFalse();
        forOwner.Title.Should().Be("Läkarmöte");
        forOwner.Location.Should().Be("Vårdcentralen");
        forOwner.Notes.Should().Be("Privat anteckning");

        var forOther = CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 2);
        forOther.Should().NotBeNull();
        forOther!.IsDetailsRedacted.Should().BeTrue();
        forOther.Title.Should().Be(CalendarVisibilityPolicy.BusyOnlyRedactedTitle);
        forOther.Location.Should().BeNull();
        forOther.Notes.Should().BeNull();

        var forUnselected = CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: null);
        forUnselected.Should().NotBeNull();
        forUnselected!.IsDetailsRedacted.Should().BeTrue();
        forUnselected.Title.Should().Be(CalendarVisibilityPolicy.BusyOnlyRedactedTitle);
    }

    [Fact]
    public void VisibilityPolicy_OwnerOnly_ShouldHideFromNonOwnersAndUnselectedViewer()
    {
        var item = MakeItem(
            scope: CalendarOwnershipScope.Personal,
            ownerId: 1,
            visibility: CalendarVisibility.OwnerOnly,
            title: "Överraskningsfest");

        CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 1).Should().NotBeNull();
        CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 2).Should().BeNull();
        CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: null).Should().BeNull();
    }

    [Fact]
    public void VisibilityPolicy_ProviderPrivateEvent_ShouldNeverExposeDetailsToNonOwnersEvenIfSourceIsFamily()
    {
        var effective = CalendarVisibilityPolicy.ResolveEffectiveVisibility(
            eventVisibilityOverride: null,
            sourceDefaultVisibility: CalendarVisibility.Family,
            ownerDefaultVisibility: CalendarVisibility.Family,
            isProviderPrivate: true);

        effective.Should().Be(CalendarVisibility.BusyOnly);

        var item = MakeItem(
            origin: CalendarEventOrigin.External,
            scope: CalendarOwnershipScope.Personal,
            ownerId: 1,
            visibility: CalendarVisibility.Family,
            isProviderPrivate: true,
            title: "Konfidentiellt möte");

        var forOther = CalendarVisibilityPolicy.Apply(item, viewerFamilyMemberId: 2);
        forOther.Should().NotBeNull();
        forOther!.IsDetailsRedacted.Should().BeTrue();
        forOther.Title.Should().Be(CalendarVisibilityPolicy.BusyOnlyRedactedTitle);
        forOther.Location.Should().BeNull();
        forOther.Notes.Should().BeNull();
    }

    [Fact]
    public void FilterEngine_MyAndSharedEvents_ShouldHideOtherMembersWhileKeepingOwnParticipatingAndShared()
    {
        const int anna = 1;
        const int erik = 2;

        var annaOwned = MakeItem(
            origin: CalendarEventOrigin.External,
            calendarSourceId: 10,
            provider: CalendarSourceProvider.GoogleCalendar,
            scope: CalendarOwnershipScope.Personal,
            ownerId: anna,
            title: "Annas Google-möte");

        var erikOwned = MakeItem(
            origin: CalendarEventOrigin.External,
            calendarSourceId: 20,
            provider: CalendarSourceProvider.MicrosoftOutlook,
            scope: CalendarOwnershipScope.Personal,
            ownerId: erik,
            title: "Eriks Teams-möte");

        var erikOwnedAnnaParticipates = MakeItem(
            origin: CalendarEventOrigin.External,
            calendarSourceId: 20,
            provider: CalendarSourceProvider.MicrosoftOutlook,
            scope: CalendarOwnershipScope.Personal,
            ownerId: erik,
            participantIds: [anna, erik],
            title: "Gemensamt föräldramöte");

        var sharedFamily = MakeItem(
            origin: CalendarEventOrigin.Native,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            title: "Fredagsmiddag");

        var allItems = new[] { annaOwned, erikOwned, erikOwnedAnnaParticipates, sharedFamily };

        var criteria = CalendarFilterCriteria.MyAndSharedEvents(anna, includeParticipating: true);
        var filtered = CalendarFilterEngine.Filter(allItems, criteria);

        filtered.Select(i => i.Title).Should().BeEquivalentTo(
            "Annas Google-möte",
            "Gemensamt föräldramöte",
            "Fredagsmiddag");

        var strictCriteria = CalendarFilterCriteria.MyAndSharedEvents(anna, includeParticipating: false);
        var strictFiltered = CalendarFilterEngine.Filter(allItems, strictCriteria);

        strictFiltered.Select(i => i.Title).Should().BeEquivalentTo(
            "Annas Google-möte",
            "Fredagsmiddag");
    }

    [Fact]
    public void FilterEngine_ShouldCombineOriginAndCalendarSourceFilters()
    {
        var nativeItem = MakeItem(origin: CalendarEventOrigin.Native, calendarSourceId: 1, title: "Inbyggd");
        var googleItem = MakeItem(origin: CalendarEventOrigin.External, calendarSourceId: 2, provider: CalendarSourceProvider.GoogleCalendar, title: "Google");
        var outlookItem = MakeItem(origin: CalendarEventOrigin.External, calendarSourceId: 3, provider: CalendarSourceProvider.MicrosoftOutlook, title: "Outlook");
        var disabledSourceItem = MakeItem(origin: CalendarEventOrigin.External, calendarSourceId: 4, isSourceEnabled: false, title: "Avstängd");

        var all = new[] { nativeItem, googleItem, outlookItem, disabledSourceItem };

        // External only, excluding Outlook source 3
        var externalWithoutOutlook = CalendarFilterEngine.Filter(all, new CalendarFilterCriteria
        {
            IncludeNativeEvents = false,
            IncludeExternalEvents = true,
            ExcludedCalendarSourceIds = new HashSet<int> { 3 }
        });
        externalWithoutOutlook.Select(i => i.Title).Should().ContainSingle().Which.Should().Be("Google");

        // Native only
        var nativeOnly = CalendarFilterEngine.Filter(all, new CalendarFilterCriteria
        {
            IncludeNativeEvents = true,
            IncludeExternalEvents = false
        });
        nativeOnly.Select(i => i.Title).Should().ContainSingle().Which.Should().Be("Inbyggd");

        // Specific source allow-list
        var onlyOutlook = CalendarFilterEngine.Filter(all, new CalendarFilterCriteria
        {
            IncludedCalendarSourceIds = new HashSet<int> { 3 }
        });
        onlyOutlook.Select(i => i.Title).Should().ContainSingle().Which.Should().Be("Outlook");
    }

    [Fact]
    public void ActiveFamilyMemberContext_ShouldManageSelectionReconcileAndSerializeSafely()
    {
        var context = new ActiveFamilyMemberContext();
        int? lastNotification = -1;
        context.OnChanged += id => lastNotification = id;

        context.HasActiveMember.Should().BeFalse();
        context.ActiveFamilyMemberId.Should().BeNull();

        context.SetActiveMember(3);
        context.HasActiveMember.Should().BeTrue();
        context.ActiveFamilyMemberId.Should().Be(3);
        lastNotification.Should().Be(3);

        // Reconcile keeps valid member
        context.Reconcile([1, 2, 3]).Should().BeFalse();
        context.ActiveFamilyMemberId.Should().Be(3);

        // Reconcile clears removed/inactive member
        context.Reconcile([1, 2]).Should().BeTrue();
        context.ActiveFamilyMemberId.Should().BeNull();
        lastNotification.Should().BeNull();

        // Preference serialization round-trip
        var json = ActiveFamilyMemberContext.SerializePreference(2);
        ActiveFamilyMemberContext.ParsePreference(json, [1, 2]).Should().Be(2);
        ActiveFamilyMemberContext.ParsePreference(json, [1]).Should().BeNull();
        ActiveFamilyMemberContext.ParsePreference("not-valid-json", [1, 2]).Should().BeNull();
    }

    [Fact]
    public void FilterPresets_ShouldApplyProfileDefaultsAndPreserveExplicitUserOverridesOnSwitch()
    {
        CalendarFilterPresets.GetDefaultPreset(null).Should().Be(CalendarFilterPreset.All);
        CalendarFilterPresets.GetDefaultPreset(1).Should().Be(CalendarFilterPreset.MineAndShared);

        // Switching from household -> Pappa (1) without manual override switches to MineAndShared
        var toPappa = CalendarFilterPresets.ResolveOnProfileSwitch(
            CalendarFilterPreset.All,
            hasUserOverride: false,
            nextActiveFamilyMemberId: 1,
            CalendarFilterCriteria.All(null));
        toPappa.Preset.Should().Be(CalendarFilterPreset.MineAndShared);
        toPappa.Criteria.ActiveFamilyMemberId.Should().Be(1);
        toPappa.Criteria.IncludeMyEvents.Should().BeTrue();
        toPappa.Criteria.IncludeParticipatingEvents.Should().BeTrue();
        toPappa.Criteria.IncludeSharedFamilyEvents.Should().BeTrue();
        toPappa.Criteria.IncludeOtherMembersEvents.Should().BeFalse();

        // Switching Pappa (1) -> Mamma (2) when user manually picked "Mine" preserves "Mine" for Mamma
        var userMineCriteria = CalendarFilterPresets.BuildCriteria(CalendarFilterPreset.Mine, 1);
        var toMamma = CalendarFilterPresets.ResolveOnProfileSwitch(
            CalendarFilterPreset.Mine,
            hasUserOverride: true,
            nextActiveFamilyMemberId: 2,
            userMineCriteria);
        toMamma.Preset.Should().Be(CalendarFilterPreset.Mine);
        toMamma.Criteria.ActiveFamilyMemberId.Should().Be(2);
        toMamma.Criteria.IncludeSharedFamilyEvents.Should().BeFalse();

        // Switching from personal-only "Mine" back to household (null) falls back safely to All
        var toHousehold = CalendarFilterPresets.ResolveOnProfileSwitch(
            CalendarFilterPreset.Mine,
            hasUserOverride: true,
            nextActiveFamilyMemberId: null,
            toMamma.Criteria);
        toHousehold.Preset.Should().Be(CalendarFilterPreset.All);
        toHousehold.Criteria.ActiveFamilyMemberId.Should().BeNull();
    }

    [Fact]
    public void CalendarMonthGrid_ShouldHandleYearBoundariesLeapYearAndIsoWeekNumbers()
    {
        // December 2026 starts on Tuesday (ISO week 49) and ends on Thursday (ISO week 53)
        var dec2026 = CalendarMonthGrid.Build(2026, 12, new DateOnly(2026, 12, 19), new DateOnly(2026, 12, 19));
        dec2026.Should().HaveCount(5);
        dec2026[0].IsoWeek.Should().Be(49);
        dec2026[0].Days[0].Date.Should().Be(new DateOnly(2026, 11, 30));
        dec2026[0].Days[0].IsCurrentMonth.Should().BeFalse();
        dec2026[^1].IsoWeek.Should().Be(53);
        dec2026[^1].Days[^1].Date.Should().Be(new DateOnly(2027, 1, 3));

        // Selected and today flags
        var dec19 = dec2026.SelectMany(r => r.Days).Single(d => d.Date == new DateOnly(2026, 12, 19));
        dec19.IsToday.Should().BeTrue();
        dec19.IsSelected.Should().BeTrue();
        dec19.IsCurrentMonth.Should().BeTrue();

        // Leap year February 2024 includes Feb 29
        var feb2024 = CalendarMonthGrid.Build(2024, 2, new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 29));
        feb2024.SelectMany(r => r.Days).Should().Contain(d => d.Date == new DateOnly(2024, 2, 29) && d.IsCurrentMonth);
    }

    [Fact]
    public void CalendarDayTimelineLayout_ShouldAssignSeparateColumnsToOverlappingEvents()
    {
        var e1 = new CalendarOccurrenceDto
        {
            CalendarEventId = 1,
            Title = "Möte A",
            Date = new DateOnly(2026, 12, 16),
            OriginalDate = new DateOnly(2026, 12, 16),
            StartTime = new TimeOnly(10, 0),
            EndTime = new TimeOnly(11, 30)
        };
        var e2 = new CalendarOccurrenceDto
        {
            CalendarEventId = 2,
            Title = "Möte B",
            Date = new DateOnly(2026, 12, 16),
            OriginalDate = new DateOnly(2026, 12, 16),
            StartTime = new TimeOnly(10, 30),
            EndTime = new TimeOnly(12, 0)
        };
        var e3 = new CalendarOccurrenceDto
        {
            CalendarEventId = 3,
            Title = "Eftermiddag",
            Date = new DateOnly(2026, 12, 16),
            OriginalDate = new DateOnly(2026, 12, 16),
            StartTime = new TimeOnly(14, 0),
            EndTime = new TimeOnly(15, 0)
        };

        var blocks = CalendarDayTimelineLayout.LayoutTimedEvents([e1, e2, e3]);
        blocks.Should().HaveCount(3);

        var b1 = blocks.Single(b => b.Occurrence.CalendarEventId == 1);
        var b2 = blocks.Single(b => b.Occurrence.CalendarEventId == 2);
        var b3 = blocks.Single(b => b.Occurrence.CalendarEventId == 3);

        b1.TotalColumns.Should().Be(2);
        b2.TotalColumns.Should().Be(2);
        b1.ColumnIndex.Should().NotBe(b2.ColumnIndex);

        b3.TotalColumns.Should().Be(1);
        b3.ColumnIndex.Should().Be(0);
    }

    [Fact]
    public void FilterEngine_MyAndSharedEvents_ShouldFilterSharedCalendarEventsByParticipantLinkWithoutChangingGlobalVisibility()
    {
        const int ebba = 1;
        const int saga = 2;
        const int mamma = 3;

        var ebbaFloorball = MakeItem(
            origin: CalendarEventOrigin.Native,
            calendarSourceId: 1,
            provider: CalendarSourceProvider.SharedFamily,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            participantIds: [ebba],
            title: "Innebandy – Ebba");

        var sagaF20 = MakeItem(
            origin: CalendarEventOrigin.Native,
            calendarSourceId: 1,
            provider: CalendarSourceProvider.SharedFamily,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            participantIds: [saga],
            title: "Innebandy F20 – Saga");

        var sagaF19External = MakeItem(
            origin: CalendarEventOrigin.External,
            calendarSourceId: 2,
            provider: CalendarSourceProvider.GoogleCalendar,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            participantIds: [saga],
            title: "Innebandy F19 – Saga");

        var sharedDinner = MakeItem(
            origin: CalendarEventOrigin.External,
            calendarSourceId: 2,
            provider: CalendarSourceProvider.GoogleCalendar,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            participantIds: [],
            title: "Fredagsmiddag");

        var bothGirls = MakeItem(
            origin: CalendarEventOrigin.Native,
            calendarSourceId: 1,
            provider: CalendarSourceProvider.SharedFamily,
            scope: CalendarOwnershipScope.Household,
            ownerId: null,
            participantIds: [ebba, saga],
            title: "Gemensam träning");

        var allItems = new[] { ebbaFloorball, sagaF20, sagaF19External, sharedDinner, bothGirls };

        // Ebba sees her own, shared family, and multi-participant events she participates in — never Saga's individual events.
        var forEbba = CalendarFilterEngine.Filter(allItems, CalendarFilterCriteria.MyAndSharedEvents(ebba));
        forEbba.Select(i => i.Title).Should().BeEquivalentTo(
            "Innebandy – Ebba",
            "Fredagsmiddag",
            "Gemensam träning");

        // Saga sees her own, shared family, and multi-participant events she participates in — never Ebba's individual events.
        var forSaga = CalendarFilterEngine.Filter(allItems, CalendarFilterCriteria.MyAndSharedEvents(saga));
        forSaga.Select(i => i.Title).Should().BeEquivalentTo(
            "Innebandy F20 – Saga",
            "Innebandy F19 – Saga",
            "Fredagsmiddag",
            "Gemensam träning");

        // Mamma sees only shared family events.
        var forMamma = CalendarFilterEngine.Filter(allItems, CalendarFilterCriteria.MyAndSharedEvents(mamma));
        forMamma.Select(i => i.Title).Should().BeEquivalentTo("Fredagsmiddag");

        // Ordinary global calendar visibility rules remain unchanged when viewing All.
        var globalForEbba = CalendarFilterEngine.Filter(allItems, CalendarFilterCriteria.All(ebba));
        globalForEbba.Should().HaveCount(5);
    }
}
