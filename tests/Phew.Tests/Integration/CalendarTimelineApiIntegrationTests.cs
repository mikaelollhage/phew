using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Integration;

public class CalendarTimelineApiIntegrationTests : IDisposable
{
    private readonly string _tempDataPath;

    public CalendarTimelineApiIntegrationTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew-cal-timeline-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDataPath);
    }

    private WebApplicationFactory<Program> CreateFactory()
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Storage:DataPath", _tempDataPath);
            });
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDataPath))
                Directory.Delete(_tempDataPath, recursive: true);
        }
        catch { }
    }

    [Fact]
    public async Task ScheduleReminderApiScopesMessagesToVerifiedSubscription()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var lesson = new ExternalCalendarEvent
        {
            CalendarSource = new() { Provider = CalendarSourceProvider.IcsSubscription,
                SubscriptionType = CalendarSubscriptionType.Schedule, OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMember = new() { Name = "Elev" }, DisplayName = "Skola" },
            ExternalEventId = "lesson", Title = "Bild", StartUtc = DateTimeOffset.UtcNow.AddDays(2),
            EndUtc = DateTimeOffset.UtcNow.AddDays(2).AddHours(1)
        };
        var sub = new PushSubscriptionEntity { Endpoint = "https://web.push.apple.com/example", Auth = "test", IsActive = true };
        db.Add(lesson);
        db.Add(sub);
        await db.SaveChangesAsync();

        const string url = "/api/v1/calendar/schedules/reminders/";
        var input = new ScheduleReminderRequest(lesson.CalendarSourceId, "lesson",
            lesson.CalendarSource.OwnerFamilyMemberId!.Value, sub.Endpoint, sub.Auth,
            ScheduleReminderTiming.PreviousEvening, Message: "Packa");
        using var created = await client.PostAsJsonAsync(url + "create", input);
        created.EnsureSuccessStatusCode();
        var row = (await created.Content.ReadFromJsonAsync<ScheduleReminderList>())!.Items.Single();
        row.Message.Should().Be("Packa");
        using var wrong = await client.PostAsJsonAsync(url + "list", input with { Auth = "wrong" });
        (await wrong.Content.ReadFromJsonAsync<ScheduleReminderList>())!.Items.Should().BeEmpty();
        using var deleted = await client.PostAsJsonAsync(url + $"delete?id={row.Id}", input);
        deleted.EnsureSuccessStatusCode();
        (await db.CalendarReminderDeliveries.AnyAsync(d => d.Id == row.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task SharedSourceInitialization_ShouldBeAutomaticIdempotentAndPreserveExistingEvents()
    {
        int sharedSourceId;
        int nativeEventId;

        using (var factory1 = CreateFactory())
        using (var client = factory1.CreateClient())
        {
            // Startup automatically creates one shared household calendar source
            var sourcesResp = await client.GetFromJsonAsync<CalendarSourcesResponseDto>("/api/v1/calendar/sources");
            sourcesResp.Should().NotBeNull();
            sourcesResp!.Sources.Should().ContainSingle(s =>
                s.Provider == CalendarSourceProvider.SharedFamily &&
                s.OwnershipScope == CalendarOwnershipScope.Household &&
                s.OwnerFamilyMemberId == null &&
                s.RemindersEnabled);

            sharedSourceId = sourcesResp.Sources.Single().Id;

            // External providers are exposed as unconnected metadata only
            sourcesResp.ExternalProviders.Select(p => p.Provider).Should().BeEquivalentTo(new[]
            {
                CalendarSourceProvider.GoogleCalendar,
                CalendarSourceProvider.MicrosoftOutlook,
                CalendarSourceProvider.AppleICloud
            });

            // Insert a legacy-style unowned event with CalendarSourceId = null directly
            using var scope = factory1.Services.CreateScope();
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            var legacyEvent = new CalendarEvent
            {
                Title = "Befintlig familjehändelse",
                StartDate = new DateOnly(2026, 12, 24),
                IsAllDay = true,
                CalendarSourceId = null,
                OwnerFamilyMemberId = null
            };
            db.CalendarEvents.Add(legacyEvent);
            await db.SaveChangesAsync();
            nativeEventId = legacyEvent.Id;

            // Re-running DbInitializer must be idempotent (still 1 shared source) and link the unowned event
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);
            await DbInitializer.InitializeAsync(db, NullLogger.Instance);

            var sharedSources = await db.CalendarSources
                .AsNoTracking()
                .Where(s => s.Provider == CalendarSourceProvider.SharedFamily)
                .ToListAsync();
            sharedSources.Should().ContainSingle();
            sharedSources[0].Id.Should().Be(sharedSourceId);

            var reloadedEvent = await db.CalendarEvents.AsNoTracking().SingleAsync(e => e.Id == nativeEventId);
            reloadedEvent.CalendarSourceId.Should().Be(sharedSourceId);
            reloadedEvent.OwnerFamilyMemberId.Should().BeNull();
        }
    }

    [Fact]
    public async Task SourcesAndTimelineApi_ShouldSupportLazyPersonalSourcesEditingFilteringVisibilityAndBackwardCompatibleWeekEndpoint()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        int annaId;
        int erikId;
        int erikExternalSourceId;

        using (var scope = factory.Services.CreateScope())
        {
            var familyService = scope.ServiceProvider.GetRequiredService<FamilyMemberService>();
            var sourceService = scope.ServiceProvider.GetRequiredService<CalendarSourceService>();
            var calendarService = scope.ServiceProvider.GetRequiredService<CalendarService>();
            var externalService = scope.ServiceProvider.GetRequiredService<ExternalCalendarEventService>();

            var anna = await familyService.CreateAsync("Anna");
            var erik = await familyService.CreateAsync("Erik");
            annaId = anna.Id;
            erikId = erik.Id;

            // No personal sources should have been eagerly created for Anna or Erik
            (await sourceService.GetByOwnerAsync(annaId)).Should().BeEmpty();
            (await sourceService.GetByOwnerAsync(erikId)).Should().BeEmpty();

            // Shared native event
            await calendarService.CreateEventAsync(new CalendarEventInput
            {
                Title = "Julmiddag",
                StartDate = new DateOnly(2026, 12, 24),
                ReminderMinutesBefore = CalendarReminderOptions.Minutes15,
                IsAllDay = false,
                StartTime = new TimeOnly(17, 0),
                EndTime = new TimeOnly(20, 0)
            });

            // Simulated external source for Erik (default reminders disabled!)
            var erikOutlook = await sourceService.CreateSourceAsync(new CalendarSourceInput
            {
                Provider = CalendarSourceProvider.MicrosoftOutlook,
                OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMemberId = erikId,
                ExternalCalendarId = "erik-outlook-01",
                DisplayName = "Eriks Outlook",
                DefaultVisibility = CalendarVisibility.BusyOnly
            });
            erikOutlook.RemindersEnabled.Should().BeFalse();
            erikExternalSourceId = erikOutlook.Id;

            await externalService.UpsertExternalEventAsync(new ExternalCalendarEventInput
            {
                CalendarSourceId = erikExternalSourceId,
                ExternalEventId = "outlook-1",
                Title = "Kundmöte",
                Location = "Kontoret",
                Description = "Hemligt",
                StartUtc = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero),
                EndUtc = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero),
                ParticipantMemberIds = [erikId]
            });

            await externalService.UpsertExternalEventAsync(new ExternalCalendarEventInput
            {
                CalendarSourceId = erikExternalSourceId,
                ExternalEventId = "outlook-2",
                Title = "Julklappsöverraskning",
                VisibilityOverride = CalendarVisibility.OwnerOnly,
                StartUtc = new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero),
                EndUtc = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero),
                ParticipantMemberIds = [erikId]
            });
        }

        // 1. Lazy personal native source creation via API (idempotent)
        var createPersonalResp = await client.PostAsync($"/api/v1/calendar/sources/personal/{annaId}", null);
        createPersonalResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var annaPersonal = await createPersonalResp.Content.ReadFromJsonAsync<CalendarSourceDto>();
        annaPersonal.Should().NotBeNull();
        annaPersonal!.OwnerFamilyMemberId.Should().Be(annaId);
        annaPersonal.Provider.Should().Be(CalendarSourceProvider.NativePhew);
        annaPersonal.RemindersEnabled.Should().BeTrue();

        var secondCreatePersonalResp = await client.PostAsync($"/api/v1/calendar/sources/personal/{annaId}", null);
        secondCreatePersonalResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var annaPersonalAgain = await secondCreatePersonalResp.Content.ReadFromJsonAsync<CalendarSourceDto>();
        annaPersonalAgain!.Id.Should().Be(annaPersonal.Id);

        // Unknown family member -> 404
        var missingMemberResp = await client.PostAsync("/api/v1/calendar/sources/personal/99999", null);
        missingMemberResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 2. Update source settings (display name, color, visibility, reminder preferences)
        var updateResp = await client.PutAsJsonAsync($"/api/v1/calendar/sources/{annaPersonal.Id}", new UpdateCalendarSourceRequest
        {
            DisplayName = "Annas egen kalender",
            ColorKey = "lavender",
            IsEnabled = true,
            DefaultVisibility = CalendarVisibility.BusyOnly,
            RemindersEnabled = true,
            AllowDuplicateReminders = true
        });
        updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var updatedSource = await updateResp.Content.ReadFromJsonAsync<CalendarSourceDto>();
        updatedSource!.DisplayName.Should().Be("Annas egen kalender");
        updatedSource.ColorKey.Should().Be("lavender");
        updatedSource.DefaultVisibility.Should().Be(CalendarVisibility.BusyOnly);
        updatedSource.AllowDuplicateReminders.Should().BeTrue();

        // 3. Timeline API validation
        var badRangeResp = await client.GetAsync("/api/v1/calendar/timeline?startDate=2026-12-25&endDate=2026-12-24");
        badRangeResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var tooLongRangeResp = await client.GetAsync("/api/v1/calendar/timeline?startDate=2026-01-01&endDate=2027-06-01");
        tooLongRangeResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badActiveMemberResp = await client.GetAsync("/api/v1/calendar/timeline?startDate=2026-12-24&endDate=2026-12-24&activeFamilyMemberId=0");
        badActiveMemberResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badSourceIdsResp = await client.GetAsync("/api/v1/calendar/timeline?startDate=2026-12-24&endDate=2026-12-24&excludedSourceIds=abc");
        badSourceIdsResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. Timeline API as Anna: sees native shared event + Erik's BusyOnly redacted, hides Erik's OwnerOnly
        var asAnna = await client.GetFromJsonAsync<CalendarTimelineResponseDto>(
            $"/api/v1/calendar/timeline?startDate=2026-12-24&endDate=2026-12-24&activeFamilyMemberId={annaId}");
        asAnna.Should().NotBeNull();
        asAnna!.Items.Should().HaveCount(2);
        asAnna.Items.Single(i => i.Title == "Julmiddag").ReminderMinutesBefore.Should().Be(15);
        asAnna.Items.Should().Contain(i => i.Title == "Julmiddag" && i.Origin == CalendarEventOrigin.Native);
        asAnna.Items.Should().Contain(i =>
            i.Title == CalendarVisibilityPolicy.BusyOnlyRedactedTitle &&
            i.IsDetailsRedacted &&
            i.Origin == CalendarEventOrigin.External &&
            i.Location == null &&
            i.Notes == null);
        asAnna.Items.Should().NotContain(i => i.Title == "Julklappsöverraskning");

        // 5. Timeline API as Erik excluding external events -> only native shared event
        var nativeOnly = await client.GetFromJsonAsync<CalendarTimelineResponseDto>(
            $"/api/v1/calendar/timeline?startDate=2026-12-24&endDate=2026-12-24&activeFamilyMemberId={erikId}&includeExternalEvents=false");
        nativeOnly!.Items.Should().ContainSingle(i => i.Title == "Julmiddag" && i.Origin == CalendarEventOrigin.Native);

        // 6. Existing /api/v1/calendar/week endpoint remains 100% backward-compatible
        var weekResp = await client.GetFromJsonAsync<CalendarWeekResponseDto>("/api/v1/calendar/week?weekDate=2026-12-24");
        weekResp.Should().NotBeNull();
        weekResp!.Occurrences.Should().ContainSingle(o => o.Title == "Julmiddag");
        weekResp.FamilyMembers.Select(m => m.Name).Should().Contain(["Anna", "Erik"]);
    }

    [Fact]
    public async Task PersonalCalendarDeletionApi_ShouldProtectSharedAndExternalSourcesAndMoveEventsSafely()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var initialSources = await client.GetFromJsonAsync<CalendarSourcesResponseDto>("/api/v1/calendar/sources");
        var sharedSourceId = initialSources!.Sources.Single(s => s.Provider == CalendarSourceProvider.SharedFamily).Id;

        // 1. Shared family calendar MUST NOT be deletable via API
        var sharedPreview = await client.GetFromJsonAsync<CalendarSourceDeletePreviewDto>(
            $"/api/v1/calendar/sources/{sharedSourceId}/delete-preview");
        sharedPreview!.CanDelete.Should().BeFalse();
        sharedPreview.BlockReason.Should().NotBeNullOrWhiteSpace();

        var deleteSharedResp = await client.DeleteAsync($"/api/v1/calendar/sources/{sharedSourceId}");
        deleteSharedResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        int pappaId;
        int mammaId;
        int externalSourceId;
        int pappaPersonalEventId;

        using (var scope = factory.Services.CreateScope())
        {
            var familyService = scope.ServiceProvider.GetRequiredService<FamilyMemberService>();
            var sourceService = scope.ServiceProvider.GetRequiredService<CalendarSourceService>();
            var calendarService = scope.ServiceProvider.GetRequiredService<CalendarService>();

            var pappa = await familyService.CreateAsync("Pappa");
            var mamma = await familyService.CreateAsync("Mamma");
            pappaId = pappa.Id;
            mammaId = mamma.Id;

            var ext = await sourceService.CreateSourceAsync(new CalendarSourceInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMemberId = pappaId,
                ExternalCalendarId = "pappa-google",
                DisplayName = "Pappas Google"
            });
            externalSourceId = ext.Id;

            var pappaPersonal = await sourceService.EnsurePersonalNativeSourceAsync(pappaId);
            var ev = await calendarService.CreateEventAsync(new CalendarEventInput
            {
                Title = "Pappas löprunda",
                StartDate = new DateOnly(2026, 12, 26),
                IsAllDay = false,
                StartTime = new TimeOnly(8, 0),
                EndTime = new TimeOnly(9, 0),
                CalendarSourceId = pappaPersonal.Id,
                OwnerFamilyMemberId = pappaId,
                ParticipantMemberIds = [pappaId]
            });
            pappaPersonalEventId = ev.Id;
        }

        // 2. External calendar deletion is blocked via personal delete endpoint
        var deleteExternalResp = await client.DeleteAsync($"/api/v1/calendar/sources/{externalSourceId}");
        deleteExternalResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. Create empty personal calendar for Mamma and delete directly
        var mammaPersonalResp = await client.PostAsync($"/api/v1/calendar/sources/personal/{mammaId}", null);
        var mammaPersonal = await mammaPersonalResp.Content.ReadFromJsonAsync<CalendarSourceDto>();

        var deleteEmptyResp = await client.DeleteAsync($"/api/v1/calendar/sources/{mammaPersonal!.Id}");
        deleteEmptyResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var emptyResult = await deleteEmptyResp.Content.ReadFromJsonAsync<CalendarSourceDeleteResultDto>();
        emptyResult!.Deleted.Should().BeTrue();
        emptyResult.MovedEventCount.Should().Be(0);

        // 4. Personal calendar WITH events: preview reports event count + move targets
        var allSources = await client.GetFromJsonAsync<CalendarSourcesResponseDto>("/api/v1/calendar/sources");
        var pappaSource = allSources!.Sources.Single(s =>
            s.Provider == CalendarSourceProvider.NativePhew && s.OwnerFamilyMemberId == pappaId);
        pappaSource.EventCount.Should().Be(1);
        pappaSource.CanDelete.Should().BeTrue();

        var preview = await client.GetFromJsonAsync<CalendarSourceDeletePreviewDto>(
            $"/api/v1/calendar/sources/{pappaSource.Id}/delete-preview");
        preview!.CanDelete.Should().BeTrue();
        preview.EventCount.Should().Be(1);
        preview.AvailableMoveTargets.Should().Contain(t => t.Id == sharedSourceId);

        // Deleting WITHOUT move target is blocked (never silently deletes or orphans events!)
        var blockedNoTargetResp = await client.DeleteAsync($"/api/v1/calendar/sources/{pappaSource.Id}");
        blockedNoTargetResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Moving to an external source is blocked
        var blockedExternalTargetResp = await client.DeleteAsync(
            $"/api/v1/calendar/sources/{pappaSource.Id}?moveEventsToSourceId={externalSourceId}");
        blockedExternalTargetResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Deleting WITH valid move target (shared household calendar) succeeds and preserves event!
        var moveDeleteResp = await client.DeleteAsync(
            $"/api/v1/calendar/sources/{pappaSource.Id}?moveEventsToSourceId={sharedSourceId}");
        moveDeleteResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var moveResult = await moveDeleteResp.Content.ReadFromJsonAsync<CalendarSourceDeleteResultDto>();
        moveResult!.Deleted.Should().BeTrue();
        moveResult.MovedEventCount.Should().Be(1);
        moveResult.MovedToSourceId.Should().Be(sharedSourceId);

        using (var scope = factory.Services.CreateScope())
        {
            var calendarService = scope.ServiceProvider.GetRequiredService<CalendarService>();
            var movedEvent = await calendarService.GetEventByIdAsync(pappaPersonalEventId);
            movedEvent.Should().NotBeNull();
            movedEvent!.Title.Should().Be("Pappas löprunda");
            movedEvent.CalendarSourceId.Should().Be(sharedSourceId);
            movedEvent.OwnerFamilyMemberId.Should().Be(pappaId);
        }
    }
}
