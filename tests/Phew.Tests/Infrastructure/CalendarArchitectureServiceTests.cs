using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public class CalendarArchitectureServiceTests : IDisposable
{
    private readonly string _dbPath;
    private readonly TestDbContextFactory _dbFactory;
    private readonly CalendarNotifier _calendarNotifier;
    private readonly FamilyMemberService _familyMemberService;
    private readonly CalendarService _calendarService;
    private readonly CalendarSourceService _sourceService;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly CalendarQueryService _queryService;

    public CalendarArchitectureServiceTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"phew_cal21_{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _dbFactory = new TestDbContextFactory(options);
        using (var db = _dbFactory.CreateDbContext())
        {
            db.Database.Migrate();
            db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
        }

        _calendarNotifier = new CalendarNotifier();
        _familyMemberService = new FamilyMemberService(
            _dbFactory,
            new FamilyMemberNotifier(),
            calendarNotifier: _calendarNotifier);
        _calendarService = new CalendarService(
            _dbFactory,
            _calendarNotifier,
            NullLogger<CalendarService>.Instance);
        _sourceService = new CalendarSourceService(
            _dbFactory,
            _calendarNotifier,
            NullLogger<CalendarSourceService>.Instance);
        _externalEventService = new ExternalCalendarEventService(
            _dbFactory,
            _calendarNotifier,
            NullLogger<ExternalCalendarEventService>.Instance);
        _queryService = new CalendarQueryService(
            _dbFactory,
            _calendarService,
            _externalEventService);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_dbPath))
                File.Delete(_dbPath);
        }
        catch { }
    }

    [Fact]
    public async Task CalendarSources_ShouldSupportPersonalAndHouseholdOwnershipAndEnforceInvariants()
    {
        var anna = await _familyMemberService.CreateAsync("Anna");
        await _familyMemberService.UpdateCalendarVisibilityAsync(anna.Id, CalendarVisibility.BusyOnly);

        var annaGoogle = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "anna@gmail.com",
            DisplayName = "Annas Google",
            DefaultVisibility = CalendarVisibility.Family,
            ProviderAccountHint = "anna@gmail.com"
        });

        var annaOutlook = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.MicrosoftOutlook,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "anna-work-cal",
            DisplayName = "Annas Jobb",
            DefaultVisibility = CalendarVisibility.BusyOnly
        });

        var sharedFamily = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.SharedFamily,
            OwnershipScope = CalendarOwnershipScope.Household,
            DisplayName = "Familjens kalender",
            DefaultVisibility = CalendarVisibility.Family
        });

        var householdIcloud = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.AppleICloud,
            OwnershipScope = CalendarOwnershipScope.Household,
            ExternalCalendarId = "icloud-family-01",
            DisplayName = "Apple Familjen"
        });

        annaGoogle.SyncStatus.Should().Be(CalendarSyncStatus.Pending);
        sharedFamily.SyncStatus.Should().Be(CalendarSyncStatus.NotApplicable);

        var annaSources = await _sourceService.GetByOwnerAsync(anna.Id);
        annaSources.Select(s => s.Id).Should().BeEquivalentTo([annaGoogle.Id, annaOutlook.Id]);

        var householdSources = await _sourceService.GetHouseholdSourcesAsync();
        householdSources.Select(s => s.Id).Should().BeEquivalentTo([sharedFamily.Id, householdIcloud.Id]);

        // Duplicate external calendar ID for same owner + provider is rejected
        var duplicateAct = () => _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "anna@gmail.com",
            DisplayName = "Dubblett"
        });
        await duplicateAct.Should().ThrowAsync<InvalidOperationException>();

        // Personal source without owner is rejected
        var missingOwnerAct = () => _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            DisplayName = "Ogiltig personlig"
        });
        await missingOwnerAct.Should().ThrowAsync<ArgumentException>();

        // SharedFamily provider with Personal ownership is rejected
        var invalidSharedAct = () => _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.SharedFamily,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            DisplayName = "Ogiltig gemensam"
        });
        await invalidSharedAct.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ExternalEvents_ShouldEnforceUniquenessAndRemainSeparateFromNativeEvents()
    {
        var anna = await _familyMemberService.CreateAsync("Anna");
        var erik = await _familyMemberService.CreateAsync("Erik");

        var googleSource = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "primary",
            DisplayName = "Annas Google"
        });

        var nativeSource = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.NativePhew,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            DisplayName = "Annas PHEW!"
        });

        // Native event cannot be linked to an external source
        var invalidNativeLink = () => _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Ogiltig koppling",
            StartDate = new DateOnly(2026, 12, 21),
            IsAllDay = true,
            CalendarSourceId = googleSource.Id
        });
        await invalidNativeLink.Should().ThrowAsync<ArgumentException>();

        // External event cannot be linked to a native source
        var invalidExternalLink = () => _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = nativeSource.Id,
            ExternalEventId = "ext-1",
            Title = "Ogiltig extern",
            StartUtc = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero)
        });
        await invalidExternalLink.Should().ThrowAsync<ArgumentException>();

        // Create a native event and an external event on the same date
        var nativeEvent = await _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Familjemiddag",
            StartDate = new DateOnly(2026, 12, 21),
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            EndTime = new TimeOnly(19, 30),
            CalendarSourceId = nativeSource.Id,
            OwnerFamilyMemberId = anna.Id,
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        var firstUpsert = await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = googleSource.Id,
            ExternalEventId = "google-evt-123",
            Title = "Teams-möte",
            Description = "Veckoavstämning",
            StartUtc = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero),
            ProviderETag = "etag-v1",
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        // Second upsert with same (CalendarSourceId, ExternalEventId) updates in place without duplicating
        var secondUpsert = await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = googleSource.Id,
            ExternalEventId = "google-evt-123",
            Title = "Teams-möte (uppdaterad)",
            Description = "Uppdaterad agenda",
            StartUtc = new DateTimeOffset(2026, 12, 21, 14, 30, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 21, 15, 30, 0, TimeSpan.Zero),
            ProviderETag = "etag-v2",
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        secondUpsert.Id.Should().Be(firstUpsert.Id);
        secondUpsert.Title.Should().Be("Teams-möte (uppdaterad)");
        secondUpsert.ProviderETag.Should().Be("etag-v2");

        // Backward compatibility: existing CalendarService.GetOccurrencesAsync only returns native events
        var nativeOccurrences = await _calendarService.GetOccurrencesAsync(
            new DateOnly(2026, 12, 21),
            new DateOnly(2026, 12, 21));
        nativeOccurrences.Should().ContainSingle();
        nativeOccurrences[0].CalendarEventId.Should().Be(nativeEvent.Id);
        nativeOccurrences[0].Title.Should().Be("Familjemiddag");

        // Deleting external event never affects native event
        await _externalEventService.DeleteExternalEventAsync(firstUpsert.Id);
        (await _calendarService.GetEventByIdAsync(nativeEvent.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task CalendarQueryService_ShouldCombineNativeAndExternalEventsWithOwnershipParticipationVisibilityAndFilters()
    {
        var anna = await _familyMemberService.CreateAsync("Anna");
        var erik = await _familyMemberService.CreateAsync("Erik");

        var annaGoogle = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "anna-cal",
            DisplayName = "Annas Google",
            DefaultVisibility = CalendarVisibility.Family
        });

        var erikWork = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.MicrosoftOutlook,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = erik.Id,
            ExternalCalendarId = "erik-work",
            DisplayName = "Eriks Outlook",
            DefaultVisibility = CalendarVisibility.BusyOnly
        });

        // Shared native event
        await _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Middag tillsammans",
            StartDate = new DateOnly(2026, 12, 22),
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            EndTime = new TimeOnly(19, 0)
        });

        // Anna owns external event, both Anna and Erik participate
        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = annaGoogle.Id,
            ExternalEventId = "skolavslutning",
            Title = "Skolavslutning",
            StartUtc = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero),
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        // Erik's BusyOnly external event
        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = erikWork.Id,
            ExternalEventId = "kundmote",
            Title = "Hemligt kundmöte",
            Location = "Kontoret",
            Description = "Konfidentiellt",
            StartUtc = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero)
        });

        // Erik's OwnerOnly external event
        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = erikWork.Id,
            ExternalEventId = "present",
            Title = "Köpa present till Anna",
            VisibilityOverride = CalendarVisibility.OwnerOnly,
            StartUtc = new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 22, 11, 30, 0, TimeSpan.Zero)
        });

        var date = new DateOnly(2026, 12, 22);

        // Viewing as Anna (all events): sees shared, her own event, Erik's BusyOnly redacted as "Upptagen", and does NOT see Erik's OwnerOnly
        var asAnnaAll = await _queryService.GetTimelineItemsAsync(date, date, CalendarFilterCriteria.All(anna.Id));
        asAnnaAll.Should().HaveCount(3);
        asAnnaAll.Should().Contain(i => i.Title == "Middag tillsammans" && i.Origin == CalendarEventOrigin.Native);
        asAnnaAll.Should().Contain(i => i.Title == "Skolavslutning" && i.Origin == CalendarEventOrigin.External && i.OwnerFamilyMemberId == anna.Id);
        asAnnaAll.Should().Contain(i =>
            i.Title == CalendarVisibilityPolicy.BusyOnlyRedactedTitle &&
            i.IsDetailsRedacted &&
            i.Location == null &&
            i.Notes == null &&
            i.OwnerFamilyMemberId == erik.Id);
        asAnnaAll.Should().NotContain(i => i.Title == "Köpa present till Anna");

        // Viewing as Erik (My + Shared + Participating, hiding other members' non-participating events):
        // Sees his own BusyOnly with full details, his own OwnerOnly, shared dinner, AND Anna's event where Erik participates!
        var asErikMyAndShared = await _queryService.GetTimelineItemsAsync(
            date,
            date,
            CalendarFilterCriteria.MyAndSharedEvents(erik.Id, includeParticipating: true));
        asErikMyAndShared.Select(i => i.Title).Should().BeEquivalentTo(
            "Hemligt kundmöte",
            "Köpa present till Anna",
            "Skolavslutning",
            "Middag tillsammans");
    }

    [Fact]
    public async Task SafeDeletion_DeletingSourceOrFamilyMember_ShouldNeverDestroyNativeHistoricalEvents()
    {
        var anna = await _familyMemberService.CreateAsync("Anna");
        var erik = await _familyMemberService.CreateAsync("Erik");

        var annaNativeSource = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.NativePhew,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            DisplayName = "Annas lokala"
        });

        var annaGoogle = await _sourceService.CreateSourceAsync(new CalendarSourceInput
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = anna.Id,
            ExternalCalendarId = "anna-google",
            DisplayName = "Annas Google"
        });

        var nativeEvent = await _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Historisk födelsedag",
            StartDate = new DateOnly(2026, 12, 23),
            IsAllDay = true,
            CalendarSourceId = annaNativeSource.Id,
            OwnerFamilyMemberId = anna.Id,
            ParticipantMemberIds = [anna.Id, erik.Id]
        });

        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = annaGoogle.Id,
            ExternalEventId = "ext-99",
            Title = "Extern händelse",
            StartUtc = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 23, 11, 0, 0, TimeSpan.Zero),
            ParticipantMemberIds = [erik.Id]
        });

        // Deleting a family member who still owns calendar sources is safely blocked
        var blockedDelete = () => _familyMemberService.DeleteAsync(anna.Id);
        await blockedDelete.Should().ThrowAsync<InvalidOperationException>();

        // Deleting the native source unlinks the native event without deleting it
        (await _sourceService.DeleteSourceAsync(annaNativeSource.Id)).Should().BeTrue();
        var preservedNative = await _calendarService.GetEventByIdAsync(nativeEvent.Id);
        preservedNative.Should().NotBeNull();
        preservedNative!.Title.Should().Be("Historisk födelsedag");
        preservedNative.CalendarSourceId.Should().BeNull();
        preservedNative.OwnerFamilyMemberId.Should().Be(anna.Id);

        // Deleting the external source deletes its external events, still preserving native events
        (await _sourceService.DeleteSourceAsync(annaGoogle.Id)).Should().BeTrue();
        (await _externalEventService.GetBySourceAsync(annaGoogle.Id, includeCancelledOrDeleted: true)).Should().BeEmpty();
        (await _calendarService.GetEventByIdAsync(nativeEvent.Id)).Should().NotBeNull();

        // Now Anna has no calendar sources and can be deleted; her historical native event is STILL preserved with OwnerFamilyMemberId = null
        await _familyMemberService.DeleteAsync(anna.Id);
        var afterMemberDelete = await _calendarService.GetEventByIdAsync(nativeEvent.Id);
        afterMemberDelete.Should().NotBeNull();
        afterMemberDelete!.OwnerFamilyMemberId.Should().BeNull();
        afterMemberDelete.Title.Should().Be("Historisk födelsedag");
    }

    private sealed class TestDbContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
