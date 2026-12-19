using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client.Components.Calendar;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Components;

public class CalendarPersonalExperienceTests : TestContext
{
    private readonly StubHttpHandler _httpHandler = new();

    public CalendarPersonalExperienceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();

        var httpClient = new HttpClient(_httpHandler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(httpClient);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<ILocalDateProvider, SwedishLocalDateProvider>();
        Services.AddSingleton<ConnectivityService>();
        Services.AddSingleton<LocalDateSyncService>();
        Services.AddSingleton<RealtimeEventService>();
        Services.AddSingleton<CalendarAndMenuClient>();
        Services.AddScoped<ActiveFamilyMemberContext>();
    }

    [Fact]
    public void CalendarPage_ViewSwitcher_ShouldSwitchAcrossAllFourViewsAndPreserveDateAndFilterContext()
    {
        var anchorDate = new DateOnly(2026, 12, 16);
        var week = CalendarWeek.FromDate(anchorDate);

        _httpHandler.MapGet("/api/v1/calendar/week", () => new CalendarWeekResponseDto
        {
            WeekStartDate = week.WeekStartDate,
            WeekEndDate = week.WeekEndDate,
            FamilyMembers =
            [
                new FamilyMemberSummaryDto { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
                new FamilyMemberSummaryDto { Id = 2, Name = "Ebba", ColorKey = "lavender", IsActive = true, SortOrder = 2 }
            ],
            Occurrences =
            [
                new CalendarOccurrenceDto
                {
                    CalendarEventId = 101,
                    Title = "Innebandy",
                    Date = anchorDate,
                    OriginalDate = anchorDate,
                    StartTime = new TimeOnly(16, 45),
                    EndTime = new TimeOnly(18, 0),
                    ParticipantMemberIds = [2],
                    FamilyMembers = ["Ebba"]
                }
            ]
        });

        _httpHandler.MapGet("/api/v1/calendar/sources", () => new CalendarSourcesResponseDto
        {
            Sources =
            [
                new CalendarSourceDto
                {
                    Id = 1,
                    Provider = CalendarSourceProvider.SharedFamily,
                    OwnershipScope = CalendarOwnershipScope.Household,
                    DisplayName = "Familjekalender",
                    EffectiveColorKey = "sage",
                    IsEnabled = true
                }
            ]
        });

        _httpHandler.MapGet("/api/v1/calendar/timeline", () => new CalendarTimelineResponseDto
        {
            RangeStart = new DateOnly(2026, 11, 30),
            RangeEnd = new DateOnly(2027, 1, 3),
            FamilyMembers =
            [
                new FamilyMemberSummaryDto { Id = 1, Name = "Pappa", ColorKey = "dusty-blue", IsActive = true, SortOrder = 1 },
                new FamilyMemberSummaryDto { Id = 2, Name = "Ebba", ColorKey = "lavender", IsActive = true, SortOrder = 2 }
            ],
            Items =
            [
                new CalendarTimelineItem
                {
                    Origin = CalendarEventOrigin.Native,
                    NativeCalendarEventId = 101,
                    CalendarSourceId = 1,
                    Date = anchorDate,
                    StartTime = new TimeOnly(16, 45),
                    EndTime = new TimeOnly(18, 0),
                    Title = "Innebandy",
                    ParticipantMemberIds = [2],
                    LegacyFamilyMemberNames = ["Ebba"]
                },
                new CalendarTimelineItem
                {
                    Origin = CalendarEventOrigin.Native,
                    NativeCalendarEventId = 102,
                    CalendarSourceId = 1,
                    Date = new DateOnly(2026, 12, 19),
                    IsAllDay = true,
                    Title = "Lördagsutflykt",
                    ParticipantMemberIds = []
                }
            ]
        });

        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("http://localhost/calendar?datum=2026-12-16");

        var cut = RenderComponent<CalendarPage>();

        // Starts on Week view
        cut.WaitForAssertion(() =>
        {
            cut.Find("button.calendar-view-tab[data-view='week']").GetAttribute("aria-selected").Should().Be("true");
            cut.FindAll(".calendar-day-section").Should().HaveCount(7);
        });

        // Switch to Month view and select December 19
        cut.Find("button.calendar-view-tab[data-view='month']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-month-grid-card").Should().NotBeNull();
            cut.Find("[data-date='2026-12-19']").Click();
            cut.Find(".calendar-month-selected-day").TextContent.Should().Contain("Lördag 19 december");
            cut.Find(".calendar-month-selected-day").TextContent.Should().Contain("Lördagsutflykt");
        });

        // Switch to Day view -> preserves December 19!
        cut.Find("button.calendar-view-tab[data-view='day']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-day-timeline-view").GetAttribute("data-date").Should().Be("2026-12-19");
            cut.Find(".calendar-day-allday-section").TextContent.Should().Contain("Lördagsutflykt");
        });

        // Clicking an hour slot (e.g. 10:00) opens CalendarEventFormModal prefilled with 2026-12-19 and 10:00
        cut.Find("button[aria-label='Skapa händelse kl. 10:00']").Click();
        cut.Find("#calendar-event-date").GetAttribute("value").Should().Be("2026-12-19");
        cut.Find("#calendar-event-start-time").GetAttribute("value").Should().Be("10:00");
        cut.Find(".calendar-form-close-btn").Click();

        // Switch to Agenda view -> displays chronological grouped events
        cut.Find("button.calendar-view-tab[data-view='agenda']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".calendar-agenda-view").TextContent.Should().Contain("Innebandy");
            cut.Find(".calendar-agenda-view").TextContent.Should().Contain("Lördagsutflykt");
        });
    }

    [Fact]
    public void ActiveFamilyMemberSelector_ShouldRenderHouseholdDefaultMembersAndSourcesLink()
    {
        int? selected = null;
        var members = new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Anna", ColorKey = "lavender", IsActive = true },
            new() { Id = 2, Name = "Erik", ColorKey = "dusty-blue", IsActive = true }
        };

        var cut = RenderComponent<ActiveFamilyMemberSelector>(p => p
            .Add(x => x.Members, members)
            .Add(x => x.ActiveFamilyMemberId, selected)
            .Add(x => x.OnActiveMemberChanged, id => selected = id));

        cut.Find("a.calendar-sources-link-btn").GetAttribute("href").Should().Be("/calendar/sources");
        cut.FindAll("select#calendar-active-member-select option").Select(o => o.TextContent).Should().Equal(
            "Familjen (alla)", "Anna", "Erik");

        cut.Find("select#calendar-active-member-select").Change("1");
        selected.Should().Be(1);

        cut.Find("select#calendar-active-member-select").Change("");
        selected.Should().BeNull();
    }

    [Fact]
    public void CalendarMemberFilterBar_ShouldRenderSimplifiedPresetsAndCollapsedAdvancedFilters()
    {
        var members = new List<FamilyMemberSummaryDto>
        {
            new() { Id = 1, Name = "Anna", ColorKey = "lavender", IsActive = true },
            new() { Id = 2, Name = "Erik", ColorKey = "dusty-blue", IsActive = true }
        };
        var sources = new List<CalendarSourceDto>
        {
            new() { Id = 10, DisplayName = "Familjekalender", EffectiveColorKey = "sage", IsEnabled = true },
            new() { Id = 11, DisplayName = "Annas kalender", EffectiveColorKey = "lavender", IsEnabled = true }
        };

        var activePreset = CalendarFilterPreset.MineAndShared;
        var criteria = CalendarFilterPresets.BuildCriteria(activePreset, 1);

        var cut = RenderComponent<CalendarMemberFilterBar>(p => p
            .Add(x => x.Members, members)
            .Add(x => x.State, CalendarMemberFilterState.CreateDefault([1, 2]))
            .Add(x => x.ActiveFamilyMemberId, 1)
            .Add(x => x.ActivePreset, activePreset)
            .Add(x => x.OnPresetSelected, preset => activePreset = preset)
            .Add(x => x.TimelineCriteria, criteria)
            .Add(x => x.CalendarSources, sources)
            .Add(x => x.OnTimelineCriteriaChanged, updated => criteria = updated));

        // Simplified presets visible by default; advanced filters collapsed
        cut.Markup.Should().Contain("Visa aktiviteter");
        cut.Markup.Should().Contain("Alla aktiviteter");
        cut.Markup.Should().Contain("Mina aktiviteter");
        cut.Markup.Should().Contain("Mina och gemensamma aktiviteter");
        cut.Markup.Should().Contain("Anpassat urval");
        cut.Markup.Should().Contain("Avancerade filter");
        cut.Markup.Should().NotContain("Källtyper");

        // Expanding Avancerade filter reveals members, source types, and individual calendar sources
        cut.Find("button.calendar-advanced-toggle-btn").Click();
        cut.Markup.Should().Contain("Familjemedlemmar");
        cut.Markup.Should().Contain("PHEW!-händelser");
        cut.Markup.Should().Contain("Externa kalendrar");
        cut.Markup.Should().Contain("Familjekalender");
        cut.Markup.Should().Contain("Annas kalender");

        // Toggle "Externa kalendrar" off
        var externalBtn = cut.FindAll("button.calendar-filter-chip").Single(b => b.TextContent.Contains("Externa kalendrar"));
        externalBtn.Click();
        criteria.IncludeExternalEvents.Should().BeFalse();
    }

    [Fact]
    public void CalendarSourcesPage_ShouldRenderSwitchOverflowMenuAndSafeDeleteDialogForPersonalCalendarOnly()
    {
        _httpHandler.MapGet("/api/v1/calendar/sources", () => new CalendarSourcesResponseDto
        {
            Sources =
            [
                new CalendarSourceDto
                {
                    Id = 1,
                    Provider = CalendarSourceProvider.SharedFamily,
                    OwnershipScope = CalendarOwnershipScope.Household,
                    DisplayName = "Familjekalender",
                    EffectiveColorKey = "sage",
                    IsEnabled = true,
                    DefaultVisibility = CalendarVisibility.Family,
                    RemindersEnabled = true,
                    CanDelete = false
                },
                new CalendarSourceDto
                {
                    Id = 2,
                    Provider = CalendarSourceProvider.NativePhew,
                    OwnershipScope = CalendarOwnershipScope.Personal,
                    OwnerFamilyMemberId = 1,
                    OwnerName = "Anna",
                    DisplayName = "Annas kalender",
                    EffectiveColorKey = "lavender",
                    IsEnabled = true,
                    DefaultVisibility = CalendarVisibility.Family,
                    RemindersEnabled = true,
                    EventCount = 3,
                    CanDelete = true
                }
            ],
            FamilyMembers =
            [
                new FamilyMemberSummaryDto { Id = 1, Name = "Anna", ColorKey = "lavender", IsActive = true },
                new FamilyMemberSummaryDto { Id = 2, Name = "Erik", ColorKey = "dusty-blue", IsActive = true }
            ],
            ExternalProviders =
            [
                new CalendarProviderSummaryDto { Provider = CalendarSourceProvider.GoogleCalendar, DisplayName = "Google Kalender", IsExternal = true },
                new CalendarProviderSummaryDto { Provider = CalendarSourceProvider.MicrosoftOutlook, DisplayName = "Microsoft Outlook", IsExternal = true },
                new CalendarProviderSummaryDto { Provider = CalendarSourceProvider.AppleICloud, DisplayName = "Apple Kalender (iCloud)", IsExternal = true }
            ]
        });

        _httpHandler.MapGet("/api/v1/calendar/sources/2/delete-preview", () => new CalendarSourceDeletePreviewDto
        {
            SourceId = 2,
            DisplayName = "Annas kalender",
            EventCount = 3,
            CanDelete = true,
            AvailableMoveTargets =
            [
                new CalendarSourceTargetOptionDto
                {
                    Id = 1,
                    DisplayName = "Familjekalender",
                    OwnershipScope = CalendarOwnershipScope.Household
                }
            ]
        });

        var cut = RenderComponent<CalendarSourcesPage>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Familjekalender");
            cut.Markup.Should().Contain("Annas kalender");
            cut.Markup.Should().Contain("+ Erik");
            cut.Markup.Should().Contain("Visas i kalendern");
            cut.FindAll("button[role='switch']").Should().HaveCount(2);
            cut.Markup.Should().Contain("Kommer snart");
        });

        // Shared calendar overflow menu MUST NOT show "Ta bort kalender"
        cut.Find("article[data-source-id='1'] button.calendar-source-overflow-btn").Click();
        cut.Find("article[data-source-id='1'] .calendar-source-menu").TextContent.Should().Contain("Ändra kalender");
        cut.Find("article[data-source-id='1'] .calendar-source-menu").TextContent.Should().NotContain("Ta bort kalender");

        // Personal calendar overflow menu shows "Ta bort kalender" and opens safe delete dialog with move target
        cut.Find("article[data-source-id='2'] button.calendar-source-overflow-btn").Click();
        cut.Find("article[data-source-id='2'] button.calendar-source-menu-item.is-danger").Click();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Ta bort Annas kalender?");
            cut.Markup.Should().Contain("3 händelser");
            cut.Find("select#calendar-delete-move-target").TextContent.Should().Contain("Familjekalender");
        });
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<object>> _getHandlers = new(StringComparer.OrdinalIgnoreCase);

        public void MapGet(string path, Func<object> handler) => _getHandlers[path] = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (request.Method == HttpMethod.Get && _getHandlers.TryGetValue(path, out var handler))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(handler())
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
