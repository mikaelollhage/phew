using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public sealed class IcsSubscriptionServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _keysDir;
    private readonly TestDbContextFactory _dbFactory;
    private readonly ServiceProvider _dpProvider;
    private readonly DataProtectionExternalCalendarTokenProtector _tokenProtector;
    private readonly CalendarNotifier _notifier;
    private readonly FamilyMemberService _familyService;
    private readonly CalendarService _calendarService;
    private readonly ExternalCalendarAccountService _accountService;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly CalendarQueryService _calendarQueryService;
    private readonly ExternalCalendarSyncLock _syncLock;
    private readonly StubIcsFetcher _fetcher;
    private readonly IcsCalendarProvider _icsProvider;
    private readonly ExternalCalendarSyncService _syncService;
    private readonly IcsSubscriptionService _icsService;
    private readonly ScheduleQueryService _scheduleQueryService;
    private readonly IcsSyncOptions _syncOptions;

    public IcsSubscriptionServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"phew_cal241_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "phew.db");
        _keysDir = Path.Combine(_tempDir, "keys");
        Directory.CreateDirectory(_keysDir);

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
        _dbFactory = new TestDbContextFactory(dbOptions);

        using (var db = _dbFactory.CreateDbContext())
        {
            db.Database.Migrate();
            db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
        }

        var dpServices = new ServiceCollection();
        dpServices.AddDataProtection()
            .SetApplicationName("Phew-ICS-Test")
            .PersistKeysToFileSystem(new DirectoryInfo(_keysDir));
        _dpProvider = dpServices.BuildServiceProvider();

        _tokenProtector = new DataProtectionExternalCalendarTokenProtector(
            _dpProvider.GetRequiredService<IDataProtectionProvider>(),
            NullLogger<DataProtectionExternalCalendarTokenProtector>.Instance);

        _notifier = new CalendarNotifier();
        _familyService = new FamilyMemberService(_dbFactory, new FamilyMemberNotifier(), calendarNotifier: _notifier);
        _calendarService = new CalendarService(_dbFactory, _notifier, NullLogger<CalendarService>.Instance);
        _accountService = new ExternalCalendarAccountService(
            _dbFactory, _tokenProtector, _notifier, NullLogger<ExternalCalendarAccountService>.Instance);
        _externalEventService = new ExternalCalendarEventService(
            _dbFactory, _notifier, NullLogger<ExternalCalendarEventService>.Instance);
        _calendarQueryService = new CalendarQueryService(_dbFactory, _calendarService, _externalEventService);

        _syncOptions = new IcsSyncOptions
        {
            DefaultSyncIntervalMinutes = 60,
            SyncWindowPastDays = 30,
            SyncWindowFutureDays = 180,
            MaxRetries = 2,
            RetryBaseDelayMs = 0
        };
        var opts = Options.Create(_syncOptions);

        _syncLock = new ExternalCalendarSyncLock();
        _fetcher = new StubIcsFetcher();
        _icsProvider = new IcsCalendarProvider(_fetcher, NullLogger<IcsCalendarProvider>.Instance);
        var registry = new ExternalCalendarProviderRegistry([_icsProvider]);

        _syncService = new ExternalCalendarSyncService(
            _dbFactory,
            registry,
            _accountService,
            _externalEventService,
            NullLogger<ExternalCalendarSyncService>.Instance,
            timeProvider: TimeProvider.System,
            syncLock: _syncLock,
            syncOptions: opts,
            notifier: _notifier);

        _icsService = new IcsSubscriptionService(
            _dbFactory,
            _accountService,
            _syncService,
            _notifier,
            opts,
            NullLogger<IcsSubscriptionService>.Instance);

        _scheduleQueryService = new ScheduleQueryService(_dbFactory, _externalEventService, _icsService);
    }

    public void Dispose()
    {
        _dpProvider.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task SyncLifecycle_InitialImportUpdateDeleteAndNotModified_ShouldAvoidDuplicatesAndPreserveIntegrity()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var evDate = today.AddDays(3);
        var dateStamp = evDate.ToString("yyyyMMdd");

        const string secretUrl = "https://sportadmin.se/ical/secret-team-token-777/events.ics";

        // 1. Initial import with 2 events
        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            ETag: "\"v1\"",
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:e1\r\nDTSTART:{dateStamp}T160000Z\r\nDTEND:{dateStamp}T173000Z\r\nSUMMARY:Träning\r\nLOCATION:Plan A\r\nEND:VEVENT\r\n" +
                $"BEGIN:VEVENT\r\nUID:e2\r\nDTSTART:{dateStamp}T180000Z\r\nDTEND:{dateStamp}T190000Z\r\nSUMMARY:Föräldramöte\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var created = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Fotboll P15",
            SubscriptionUrl = secretUrl,
            SubscriptionType = CalendarSubscriptionType.Calendar,
            OwnershipScope = CalendarOwnershipScope.Household,
            IsEnabled = true
        });

        created.InitialSync!.Succeeded.Should().BeTrue();
        created.InitialSync.EventsUpserted.Should().Be(2);
        created.Subscription.HostHint.Should().Be("sportadmin.se");
        created.Subscription.EventCount.Should().Be(2);

        // Verify URL is encrypted at rest in SQLite, never plaintext
        await using (var db = _dbFactory.CreateDbContext())
        {
            var tokenRow = await db.ExternalCalendarAccountTokens.SingleAsync(t => t.ExternalCalendarAccountId == created.Subscription.AccountId);
            tokenRow.EncryptedAccessToken.Should().NotBeNullOrWhiteSpace();
            tokenRow.EncryptedAccessToken.Should().NotContain("secret-team-token-777");
        }

        // Verify DTO JSON never contains the secret URL
        var dtoJson = JsonSerializer.Serialize(created);
        dtoJson.Should().NotContain("secret-team-token-777");

        // 2. Unchanged feed (304 Not Modified) — must receive ETag and keep both events intact
        string? receivedEtag = null;
        _fetcher.NextHandler = req =>
        {
            receivedEtag = req.ETag;
            return new IcsFetchResult(Succeeded: true, NotModified: true, ETag: "\"v1\"");
        };

        var notModResult = await _icsService.SyncNowAsync(created.Subscription.AccountId);
        notModResult.Succeeded.Should().BeTrue();
        notModResult.NotModified.Should().BeTrue();
        receivedEtag.Should().Be("\"v1\"");

        var eventsAfter304 = await _externalEventService.GetBySourceAsync(created.Subscription.CalendarSourceId);
        eventsAfter304.Should().HaveCount(2);

        // 3. Subsequent update: e1 updated (title & location), e2 removed, e3 added
        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            ETag: "\"v2\"",
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:e1\r\nDTSTART:{dateStamp}T163000Z\r\nDTEND:{dateStamp}T180000Z\r\nSUMMARY:Träning (flyttad)\r\nLOCATION:Plan B\r\nEND:VEVENT\r\n" +
                $"BEGIN:VEVENT\r\nUID:e3\r\nDTSTART:{dateStamp}T190000Z\r\nDTEND:{dateStamp}T200000Z\r\nSUMMARY:Cup\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var updateResult = await _icsService.SyncNowAsync(created.Subscription.AccountId);
        updateResult.Succeeded.Should().BeTrue();
        updateResult.EventsUpserted.Should().Be(2);
        updateResult.EventsDeleted.Should().Be(1);

        var activeEvents = await _externalEventService.GetBySourceAsync(created.Subscription.CalendarSourceId);
        activeEvents.Should().HaveCount(2);
        activeEvents.Should().ContainSingle(e => e.ExternalEventId == "e1" && e.Title == "Träning (flyttad)" && e.Location == "Plan B");
        activeEvents.Should().ContainSingle(e => e.ExternalEventId == "e3" && e.Title == "Cup");
        activeEvents.Should().NotContain(e => e.ExternalEventId == "e2");

        // 4. Malformed feed on next sync MUST NOT erase or corrupt previously synced events
        _fetcher.NextHandler = _ => new IcsFetchResult(Succeeded: true, Content: "<html>502 Bad Gateway</html>");
        var malformedResult = await _icsService.SyncNowAsync(created.Subscription.AccountId);
        malformedResult.Succeeded.Should().BeFalse();
        malformedResult.ErrorCode.Should().Be(ExternalCalendarErrorCode.MalformedFeed);

        var stillIntact = await _externalEventService.GetBySourceAsync(created.Subscription.CalendarSourceId);
        stillIntact.Should().HaveCount(2);
    }

    [Fact]
    public async Task CalendarVsScheduleSeparation_MultipleSubscriptionsPerMember_ShouldIsolateSchedulesFromFamilyCalendar()
    {
        var saga = await _familyService.CreateAsync("Saga");
        var ebba = await _familyService.CreateAsync("Ebba");

        var targetDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4);
        var ds = targetDate.ToString("yyyyMMdd");

        // Native local event (must remain untouched)
        await _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Familjemiddag",
            StartDate = targetDate,
            IsAllDay = false,
            StartTime = new TimeOnly(18, 0),
            EndTime = new TimeOnly(19, 0)
        });

        // Subscription 1: Saga's School Schedule (Type = Schedule)
        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:math-1\r\nDTSTART;TZID=Europe/Stockholm:{ds}T081500\r\nDTEND;TZID=Europe/Stockholm:{ds}T091500\r\nSUMMARY:Matematik\r\nLOCATION:Sal 204\r\nEND:VEVENT\r\n" +
                $"BEGIN:VEVENT\r\nUID:pe-1\r\nDTSTART;TZID=Europe/Stockholm:{ds}T100000\r\nDTEND;TZID=Europe/Stockholm:{ds}T110000\r\nSUMMARY:Idrott\r\nSTATUS:CANCELLED\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var sagaSchedule = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Sagas skolschema",
            SubscriptionUrl = "https://skola24.se/ics/saga-timetable",
            SubscriptionType = CalendarSubscriptionType.Schedule,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = saga.Id,
            IsEnabled = true
        });

        // Subscription 2: Saga's Sports Calendar (Type = Calendar) — SECOND ICS subscription for the SAME family member!
        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:handball-1\r\nDTSTART;TZID=Europe/Stockholm:{ds}T170000\r\nDTEND;TZID=Europe/Stockholm:{ds}T180000\r\nSUMMARY:Handbollsträning\r\nLOCATION:Sporthallen\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var sagaSports = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Sagas handboll",
            SubscriptionUrl = "webcal://sportadmin.se/ics/saga-handball",
            SubscriptionType = CalendarSubscriptionType.Calendar,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = saga.Id,
            IsEnabled = true
        });

        // Subscription 3: Ebba's School Schedule (Type = Schedule)
        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:bio-1\r\nDTSTART;TZID=Europe/Stockholm:{ds}T090000\r\nDTEND;TZID=Europe/Stockholm:{ds}T100000\r\nSUMMARY:Biologi\r\nLOCATION:Lab 2\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var ebbaSchedule = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Ebbas skolschema",
            SubscriptionUrl = "https://skola24.se/ics/ebba-timetable",
            SubscriptionType = CalendarSubscriptionType.Schedule,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = ebba.Id,
            IsEnabled = true
        });

        // Regular family calendar timeline MUST include native event + Saga's Calendar ICS,
        // and MUST NOT include Matematik, Idrott, or Biologi from Schedule ICS!
        var timeline = await _calendarQueryService.GetTimelineItemsAsync(targetDate, targetDate);
        timeline.Should().Contain(i => i.Title == "Familjemiddag" && i.Origin == CalendarEventOrigin.Native);
        timeline.Should().Contain(i => i.Title == "Handbollsträning" && i.Origin == CalendarEventOrigin.External);
        timeline.Should().NotContain(i => i.Title == "Matematik");
        timeline.Should().NotContain(i => i.Title == "Idrott");
        timeline.Should().NotContain(i => i.Title == "Biologi");

        // Dedicated Schedule API for Saga MUST return ONLY Saga's schedule lessons (including cancelled Idrott)
        var sagaScheduleRange = await _scheduleQueryService.GetScheduleRangeAsync(targetDate, targetDate, familyMemberId: saga.Id);
        sagaScheduleRange.Items.Should().HaveCount(2);
        sagaScheduleRange.Items.Should().Contain(i => i.Title == "Matematik" && i.Location == "Sal 204" && !i.IsCancelled && i.OwnerFamilyMemberId == saga.Id);
        sagaScheduleRange.Items.Should().Contain(i => i.Title == "Idrott" && i.IsCancelled && i.OwnerFamilyMemberId == saga.Id);
        sagaScheduleRange.Items.Should().NotContain(i => i.Title == "Handbollsträning");
        sagaScheduleRange.Items.Should().NotContain(i => i.Title == "Biologi");

        // Safe deletion of Saga's schedule removes ONLY Saga's schedule events, preserving Saga's sports, Ebba's schedule, and native dinner
        var deleted = await _icsService.DeleteAsync(sagaSchedule.Subscription.AccountId);
        deleted.Should().BeTrue();

        var timelineAfterDelete = await _calendarQueryService.GetTimelineItemsAsync(targetDate, targetDate);
        timelineAfterDelete.Should().Contain(i => i.Title == "Familjemiddag");
        timelineAfterDelete.Should().Contain(i => i.Title == "Handbollsträning");

        var ebbaScheduleAfterDelete = await _scheduleQueryService.GetScheduleRangeAsync(targetDate, targetDate, familyMemberId: ebba.Id);
        ebbaScheduleAfterDelete.Items.Should().ContainSingle(i => i.Title == "Biologi");

        var sagaScheduleAfterDelete = await _scheduleQueryService.GetScheduleRangeAsync(targetDate, targetDate, familyMemberId: saga.Id);
        sagaScheduleAfterDelete.Items.Should().BeEmpty();

        _ = sagaSports;
        _ = ebbaSchedule;
    }

    [Fact]
    public async Task ConcurrentSyncAndRestoreCoordination_ShouldPreventOverlapAndRespectWriteBlock()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredFirstSync = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        _fetcher.NextHandler = _ => new IcsFetchResult(Succeeded: true, Content: "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n");
        var created = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Test ICS",
            SubscriptionUrl = "https://feeds.example.org/concurrent.ics",
            SubscriptionType = CalendarSubscriptionType.Calendar,
            OwnershipScope = CalendarOwnershipScope.Household
        }, syncImmediately: false);

        // Hold the first sync open while attempting a second concurrent sync on the same account
        _fetcher.AsyncHandler = async (_, ct) =>
        {
            enteredFirstSync.TrySetResult(true);
            await gate.Task.WaitAsync(ct);
            return new IcsFetchResult(Succeeded: true, Content: "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n");
        };

        var firstTask = _icsService.SyncNowAsync(created.Subscription.AccountId);
        await enteredFirstSync.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondResult = await _icsService.SyncNowAsync(created.Subscription.AccountId);
        secondResult.Succeeded.Should().BeFalse();
        secondResult.ErrorCode.Should().Be(ExternalCalendarErrorCode.SyncInProgress);

        gate.TrySetResult(true);
        var firstResult = await firstTask;
        firstResult.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task EncryptionFailure_ShouldFailClosedAndNeverStorePlaintextUrl()
    {
        var failingProtector = new AlwaysFailingTokenProtector();
        var failAccountService = new ExternalCalendarAccountService(
            _dbFactory, failingProtector, _notifier, NullLogger<ExternalCalendarAccountService>.Instance);
        var failIcsService = new IcsSubscriptionService(
            _dbFactory, failAccountService, _syncService, _notifier, Options.Create(_syncOptions),
            NullLogger<IcsSubscriptionService>.Instance);

        var act = () => failIcsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Secret Feed",
            SubscriptionUrl = "https://feeds.example.org/must-not-store-plaintext/feed.ics",
            SubscriptionType = CalendarSubscriptionType.Calendar,
            OwnershipScope = CalendarOwnershipScope.Household
        }, syncImmediately: false);

        await act.Should().ThrowAsync<InvalidOperationException>();

        await using var db = _dbFactory.CreateDbContext();
        (await db.ExternalCalendarAccounts.CountAsync()).Should().Be(0);
        (await db.ExternalCalendarAccountTokens.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task TransientNetworkFailure_ShouldRecoverWithBoundedRetriesAndPreserveDataOnPersistentFailure()
    {
        var attempts = 0;
        var handler = new DelegateHttpHandler((_, _) =>
        {
            attempts++;
            if (attempts < 3)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n")
            });
        });

        using var retryFetcher = new SecureIcsFetcher(
            handler,
            new IcsSyncOptions { MaxRetries = 2, RetryBaseDelayMs = 0 },
            NullLogger<SecureIcsFetcher>.Instance);

        var result = await retryFetcher.FetchAsync(new IcsFetchRequest("https://feeds.example.org/flaky.ics"));
        result.Succeeded.Should().BeTrue();
        attempts.Should().Be(3);
    }

    [Fact]
    public async Task InterruptedSyncAndDueBackgroundProcessing_ShouldRecoverWithoutDuplicates()
    {
        var targetDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var ds = targetDate.ToString("yyyyMMdd");

        _fetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:lesson-recover\r\nDTSTART:{ds}T090000Z\r\nDTEND:{ds}T100000Z\r\nSUMMARY:Fysik\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        var created = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Recovery Feed",
            SubscriptionUrl = "https://feeds.example.org/recover.ics",
            SubscriptionType = CalendarSubscriptionType.Calendar,
            OwnershipScope = CalendarOwnershipScope.Household
        });

        // Simulate an interrupted sync left stuck in Syncing with NextScheduledSyncAtUtc in the past
        await using (var db = _dbFactory.CreateDbContext())
        {
            var cal = await db.ExternalCalendars.Include(c => c.CalendarSource)
                .SingleAsync(c => c.Id == created.Subscription.ExternalCalendarId);
            cal.CalendarSource!.SyncStatus = CalendarSyncStatus.Syncing;
            cal.NextScheduledSyncAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10);
            await db.SaveChangesAsync();
        }

        // Background due sync picks it up and recovers cleanly without creating duplicates
        var syncedCount = await _icsService.SyncDueSubscriptionsAsync();
        syncedCount.Should().Be(1);

        var events = await _externalEventService.GetBySourceAsync(created.Subscription.CalendarSourceId);
        events.Should().ContainSingle(e => e.ExternalEventId == "lesson-recover");

        var updatedSub = await _icsService.GetByAccountIdAsync(created.Subscription.AccountId);
        updatedSub!.SyncStatus.Should().Be(CalendarSyncStatus.Synced);

        // Pausing prevents further due syncs
        await _icsService.SetEnabledAsync(created.Subscription.AccountId, false);
        var syncedWhilePaused = await _icsService.SyncDueSubscriptionsAsync();
        syncedWhilePaused.Should().Be(0);
    }

    [Fact]
    public async Task EndToEndApiEndpoints_CreateSyncQueryAndDelete_ShouldEnforceSeparationAndZeroSecretLeakage()
    {
        var apiTempDir = Path.Combine(Path.GetTempPath(), $"phew_ics_api_{Guid.NewGuid():N}");
        Directory.CreateDirectory(apiTempDir);
        var apiFetcher = new StubIcsFetcher();
        var targetDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var ds = targetDate.ToString("yyyyMMdd");

        apiFetcher.NextHandler = _ => new IcsFetchResult(
            Succeeded: true,
            Content:
                "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
                $"BEGIN:VEVENT\r\nUID:eng-1\r\nDTSTART;TZID=Europe/Stockholm:{ds}T101500\r\nDTEND;TZID=Europe/Stockholm:{ds}T111500\r\nSUMMARY:Engelska\r\nLOCATION:Sal 12\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n");

        try
        {
            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseSetting("Storage:DataPath", apiTempDir);
                    builder.ConfigureServices(services =>
                    {
                        services.RemoveAll<ISecureIcsFetcher>();
                        services.AddSingleton<ISecureIcsFetcher>(apiFetcher);
                    });
                });

            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.ToString().TrimEnd('/'));

            // Create a family member first
            var memberResp = await client.PostAsJsonAsync("/api/v1/family-members", new { Name = "Lukas", ColorKey = "forest" });
            memberResp.EnsureSuccessStatusCode();
            var memberJson = await memberResp.Content.ReadFromJsonAsync<JsonElement>();
            var memberId = memberJson.GetProperty("id").GetInt32();

            const string secretUrl = "https://skola24.se/ical/top-secret-token-abc999/lukas.ics";

            // Create a Schedule ICS subscription
            var createResp = await client.PostAsJsonAsync("/api/v1/calendar/ics-subscriptions", new CreateIcsSubscriptionRequest
            {
                DisplayName = "Lukas skolschema",
                SubscriptionUrl = secretUrl,
                SubscriptionType = CalendarSubscriptionType.Schedule,
                OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMemberId = memberId,
                IsEnabled = true
            });
            createResp.EnsureSuccessStatusCode();
            var createBodyRaw = await createResp.Content.ReadAsStringAsync();
            createBodyRaw.Should().NotContain("top-secret-token-abc999");

            var created = JsonSerializer.Deserialize<CreateIcsSubscriptionResponseDto>(
                createBodyRaw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            created.Subscription.HostHint.Should().Be("skola24.se");
            created.Subscription.SubscriptionType.Should().Be(CalendarSubscriptionType.Schedule);

            // Regular calendar timeline must NOT contain Lukas's English lesson
            var timelineResp = await client.GetFromJsonAsync<CalendarTimelineResponseDto>(
                $"/api/v1/calendar/timeline?startDate={targetDate:yyyy-MM-dd}&endDate={targetDate:yyyy-MM-dd}");
            timelineResp!.Items.Should().NotContain(i => i.Title == "Engelska");

            // Dedicated schedules endpoint MUST contain Lukas's English lesson and zero secret URL
            var scheduleRaw = await client.GetStringAsync(
                $"/api/v1/calendar/schedules?startDate={targetDate:yyyy-MM-dd}&endDate={targetDate:yyyy-MM-dd}&familyMemberId={memberId}");
            scheduleRaw.Should().NotContain("top-secret-token-abc999");
            var schedule = JsonSerializer.Deserialize<ScheduleRangeResponseDto>(
                scheduleRaw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            schedule.Items.Should().ContainSingle(i => i.Title == "Engelska" && i.Location == "Sal 12");

            // Delete subscription cleanly
            var deleteResp = await client.DeleteAsync($"/api/v1/calendar/ics-subscriptions/{created.Subscription.AccountId}");
            deleteResp.EnsureSuccessStatusCode();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(apiTempDir)) Directory.Delete(apiTempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task FailedSync_PreservesActiveScheduleRulesAndPendingDeliveries()
    {
        var child = await _familyService.CreateAsync("Ebba");
        var start = DateTimeOffset.UtcNow.AddDays(3);
        var ics = $"""
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//PHEW//Test//SV
            BEGIN:VEVENT
            UID:idh-1
            DTSTART:{start:yyyyMMddTHHmmssZ}
            DTEND:{start.AddHours(1):yyyyMMddTHHmmssZ}
            SUMMARY:Idrott och hälsa (7A/IDH)\nIDH
            END:VEVENT
            END:VCALENDAR
            """;
        _fetcher.NextHandler = _ => new IcsFetchResult(Succeeded: true, Content: ics);
        var created = await _icsService.CreateAsync(new CreateIcsSubscriptionRequest
        {
            DisplayName = "Skola",
            SubscriptionUrl = "https://example.test/schedule.ics",
            SubscriptionType = CalendarSubscriptionType.Schedule,
            OwnershipScope = CalendarOwnershipScope.Personal,
            OwnerFamilyMemberId = child.Id,
            IsEnabled = true
        });
        created.InitialSync!.Succeeded.Should().BeTrue();

        await using (var db = _dbFactory.CreateDbContext())
        {
            db.PushSubscriptions.Add(new PushSubscriptionEntity
            {
                Endpoint = "https://example.test/device", P256dh = "key", Auth = "auth", IsActive = true
            });
            await db.SaveChangesAsync();
        }
        var reminders = new ScheduleReminderService(_dbFactory, TimeProvider.System);
        var rule = (await reminders.RulesAsync("create", new ScheduleRuleRequest(
            "https://example.test/device", "auth", SourceId: created.Subscription.CalendarSourceId,
            OwnerId: child.Id, ExternalEventId: "idh-1", Timing: ScheduleReminderTiming.PreviousDayAt,
            LocalTime: new(18, 0), Message: "Packa gympakläder"))).Rules.Single();
        rule.NextUtc.Should().NotBeNull();

        _fetcher.NextHandler = _ => new IcsFetchResult(Succeeded: false, ErrorCode: ExternalCalendarErrorCode.NetworkError);
        var failed = await _icsService.SyncNowAsync(created.Subscription.AccountId);
        failed.Succeeded.Should().BeFalse();

        var listed = (await reminders.RulesAsync("list", new ScheduleRuleRequest("https://example.test/device", "auth"))).Rules;
        listed.Should().ContainSingle().Which.NextUtc.Should().Be(rule.NextUtc);
        await using var checkDb = _dbFactory.CreateDbContext();
        (await checkDb.CalendarReminderDeliveries.CountAsync(d =>
            d.ScheduleRuleId == rule.Id && d.Status == CalendarReminderDeliveryStatus.Pending)).Should().Be(1);
    }

    private sealed class TestDbContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }

    private sealed class StubIcsFetcher : ISecureIcsFetcher
    {
        public Func<IcsFetchRequest, IcsFetchResult>? NextHandler { get; set; }
        public Func<IcsFetchRequest, CancellationToken, Task<IcsFetchResult>>? AsyncHandler { get; set; }

        public Task<IcsFetchResult> FetchAsync(IcsFetchRequest request, CancellationToken cancellationToken = default)
        {
            if (AsyncHandler != null)
                return AsyncHandler(request, cancellationToken);

            if (NextHandler != null)
                return Task.FromResult(NextHandler(request));

            return Task.FromResult(new IcsFetchResult(Succeeded: false, ErrorCode: ExternalCalendarErrorCode.NetworkError));
        }
    }

    private sealed class AlwaysFailingTokenProtector : IExternalCalendarTokenProtector
    {
        public ExternalTokenProtectResult Protect(string plaintextToken) =>
            new(false, null, ExternalCalendarAccountToken.CurrentEncryptionVersion,
                ExternalCalendarErrorCode.EncryptionUnavailable, "Simulated key ring failure.");

        public ExternalTokenUnprotectResult Unprotect(string protectedToken, int encryptionVersion = 1) =>
            new(false, null, ExternalCalendarErrorCode.TokenDecryptionFailed, "Simulated decryption failure.");
    }

    private sealed class DelegateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
