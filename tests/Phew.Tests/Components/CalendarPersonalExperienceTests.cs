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
    public void CalendarMemberFilterBar_ShouldRenderCombinableActiveProfileOriginAndSourceFilters()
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

        var criteria = CalendarFilterCriteria.All(1);

        var cut = RenderComponent<CalendarMemberFilterBar>(p => p
            .Add(x => x.Members, members)
            .Add(x => x.State, CalendarMemberFilterState.CreateDefault([1, 2]))
            .Add(x => x.ActiveFamilyMemberId, 1)
            .Add(x => x.TimelineCriteria, criteria)
            .Add(x => x.CalendarSources, sources)
            .Add(x => x.OnTimelineCriteriaChanged, updated => criteria = updated));

        cut.Find("button.calendar-filter-toggle-btn").Click();

        cut.Markup.Should().Contain("Mina aktiviteter");
        cut.Markup.Should().Contain("Där jag deltar");
        cut.Markup.Should().Contain("Andras aktiviteter");
        cut.Markup.Should().Contain("PHEW!-händelser");
        cut.Markup.Should().Contain("Externa kalendrar");
        cut.Markup.Should().Contain("Familjekalender");
        cut.Markup.Should().Contain("Annas kalender");

        // Toggle "Andras aktiviteter" off
        var othersBtn = cut.FindAll("button.calendar-filter-chip").Single(b => b.TextContent.Contains("Andras aktiviteter"));
        othersBtn.Click();
        criteria.IncludeOtherMembersEvents.Should().BeFalse();
    }

    [Fact]
    public void CalendarSourcesPage_ShouldDisplaySharedSourceLazyPersonalCreateButtonsAndUpcomingExternalProviders()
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
                    RemindersEnabled = true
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

        var cut = RenderComponent<CalendarSourcesPage>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Familjekalender");
            cut.Markup.Should().Contain("+ Skapa för Anna");
            cut.Markup.Should().Contain("+ Skapa för Erik");
            cut.Markup.Should().Contain("Google Kalender");
            cut.Markup.Should().Contain("Microsoft Outlook");
            cut.Markup.Should().Contain("Apple Kalender (iCloud)");
            cut.Markup.Should().Contain("Kommer snart");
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
