using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client.Components.Common;
using static Phew.Client.Components.Calendar.CalendarPushSettingsCard;
using Phew.Client.Components.Schedule;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Components;

public class SchedulePageTests : TestContext
{
    private static readonly DateOnly Monday = new(2027, 1, 11);
    private readonly Feed feed = new();

    public SchedulePageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/schedule.js").Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();
        var dates = new SwedishLocalDateProvider();
        dates.SetClientLocalDate(Monday);
        Services.AddSingleton(new LocalDateSyncService(dates));
        Services.AddSingleton(new ActiveFamilyMemberContext());
        Services.AddSingleton(new HttpClient(feed) { BaseAddress = new Uri("http://localhost/") });
        Services.AddSingleton<CalendarAndMenuClient>();
    }

    [Fact]
    public void PeriodNavigationDisablesAllActionsWhileLoadingAndHidesReturnWhenCurrent()
    {
        var returns = 0;
        var cut = RenderComponent<PeriodNavigation>(p => p
            .Add(n => n.Label, "Test")
            .Add(n => n.Heading, "Vecka 53")
            .Add(n => n.IsCurrent, false)
            .Add(n => n.Disabled, true)
            .Add(n => n.Previous, () => { })
            .Add(n => n.Next, () => { })
            .Add(n => n.Return, () => { returns++; }));
        cut.FindAll("button[disabled]").Count.Should().Be(3);
        cut.SetParametersAndRender(p => p.Add(n => n.Disabled, false));
        cut.Find(".calendar-today-week-btn").Click();
        returns.Should().Be(1);
        cut.SetParametersAndRender(p => p.Add(n => n.IsCurrent, true));
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
    }

    [Fact]
    public void SwitchesViewsAndDatesWithBoundedRequests()
    {
        var cut = RenderComponent<SchedulePage>();
        cut.WaitForElement(".weekly");
        cut.FindAll(".track").Count.Should().Be(6);
        var color = cut.Find(".weekly .track .changed").GetAttribute("style")!.Split(';')[0];
        cut.FindAll(".weekly .track .lesson").Count.Should().Be(3);
        cut.FindAll(".track:not(.outside-window)").Count.Should().Be(3);
        cut.Find(".calendar-view-tab:nth-child(2)").Click();
        cut.FindAll(".daily .hours span").Count.Should().Be(24);
        cut.Find(".daily .changed").GetAttribute("style").Should().StartWith(color);
        cut.Find("[aria-label='Nästa dag']").Click();
        cut.Markup.Should().Contain("Inga schemauppgifter");
        cut.Find("[aria-label='Föregående dag']").Click();
        feed.Requests.Should().HaveCount(1);
        cut.Find(".calendar-view-tab:nth-child(3)").Click();
        cut.WaitForElement(".agenda");
        cut.Find(".agenda .changed").GetAttribute("style").Should().StartWith(color);
        feed.Requests.Last().Should().Contain("startDate=2027-01-11&endDate=2027-01-31&includeCancelled=true");
        cut.Find(".calendar-view-tab:first-child").Click();
        cut.Find("[aria-label='Nästa vecka']").Click();
        cut.Find(".period").TextContent.Should().Contain("v. 3");
        cut.Find("[aria-label='Föregående vecka']").Click();
        cut.Find(".period").TextContent.Should().Contain("v. 2");
    }

    [Fact]
    public async Task MobileWindowAdvancesOneDayWithoutChangingSelectedDateOrReloading()
    {
        var cut = RenderComponent<SchedulePage>();
        var board = cut.FindComponent<ScheduleBoard>();
        string First() => cut.Find(".headers .day-heading:not(.outside-window)").TextContent;
        First().Should().Contain("Måndag");
        cut.Find("[aria-label='Visa en dag senare']").Click();
        First().Should().Contain("Tisdag");
        await cut.InvokeAsync(() => board.Instance.OnSwipeWeekAsync(1));
        First().Should().Contain("Onsdag");
        await cut.InvokeAsync(() => board.Instance.OnSwipeWeekAsync(-1));
        First().Should().Contain("Tisdag");
        cut.Find(".headers .today").TextContent.Should().Contain("Måndag");
        cut.FindAll(".headers .selected").Should().BeEmpty();
        cut.Find(".headers .day-heading:not(.outside-window)").Click();
        cut.Find(".period").TextContent.Should().Contain("Tisdag");
        cut.Find(".calendar-today-week-btn").TextContent.Should().Contain("Gå till idag");
        cut.Find(".calendar-today-week-btn").Click();
        cut.Find(".daily").Should().NotBeNull();
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        feed.Requests.Should().HaveCount(1);
    }

    [Theory]
    [InlineData(1, "Gå till aktuell vecka")]
    [InlineData(2, "Gå till idag")]
    [InlineData(3, "Gå till aktuell vecka")]
    public void ReturnKeepsScheduleViewAndMemberAcrossIsoYear(int tab, string label)
    {
        Services.GetRequiredService<LocalDateSyncService>().UpdateClientDate(new DateOnly(2027, 1, 3));
        var cut = RenderComponent<SchedulePage>();
        cut.Find(".profile:nth-child(2)").Click();
        cut.Find($".calendar-view-tab:nth-child({tab})").Click();
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        cut.Find(".calendar-next-week-btn").Click();
        cut.Find(".calendar-today-week-btn").TextContent.Should().Contain(label);
        cut.Find(".calendar-today-week-btn").Click();
        cut.FindAll(".calendar-today-week-btn").Should().BeEmpty();
        cut.Find(".profile[aria-pressed=true]").TextContent.Should().Contain("B");
        cut.Find($".calendar-view-tab:nth-child({tab})").ClassList.Should().Contain("is-active");
        cut.Find(".period").TextContent.Should().Contain(tab == 2 ? "Söndag" : "v. 53");
    }

    [Fact]
    public void StartsWithActiveProfileAndDoesNotChangeCalendarSelection()
    {
        var profile = Services.GetRequiredService<ActiveFamilyMemberContext>();
        profile.SetActiveMember(2);
        var cut = RenderComponent<SchedulePage>();
        cut.WaitForElement(".untimed");
        cut.Find(".profile[aria-pressed=true]").TextContent.Should().Contain("B");
        cut.Find(".profile:first-child").Click();
        cut.Find(".assignments").TextContent.Should().Contain("Läxa");
        profile.ActiveFamilyMemberId.Should().Be(2);
    }

    [Fact]
    public void CombinesSourcesOnlyForSelectedProfileAndShowsReadOnlyDetails()
    {
        var cut = RenderComponent<SchedulePage>();
        cut.WaitForElement(".weekly");
        cut.FindAll(".profile").Count.Should().Be(2);
        cut.FindAll(".track .lesson").Count.Should().Be(3);
        cut.Find(".track .cancelled").TextContent.Should().Contain("Inställd");
        cut.Find(".track .changed").TextContent.Should().Contain("Ändrad");
        cut.Find(".assignments").TextContent.Should().Contain("Läxa");
        cut.Find(".track .changed").Click();
        cut.Find("dialog").TextContent.Should().Contain("ABCD, ÖÄÅ").And.Contain("G:2").And.Contain("Sal 3").And.Contain("Skola");
        cut.FindAll("dialog input").Should().BeEmpty();
        cut.Find(".profile:nth-child(2)").Click();
        cut.Markup.Should().Contain("Utflykt").And.NotContain("Läxa").And.NotContain("ABCD");
        feed.Requests.Should().HaveCount(1);
    }

    [Fact]
    public void DetailsKeepLongSubjectsAndOriginalTextWhileTimetableUsesSourceCodes()
    {
        var item = feed.Data.Items[0];
        item.Title = "Samhällsorienterande ämnen (G:2/SO)\nSO \nABCD,ÖÄÅ";
        item.Description = item.Title;
        item.StartUtc = new DateTimeOffset(2027, 1, 11, 7, 20, 0, TimeSpan.Zero);
        item.EndUtc = item.StartUtc.AddMinutes(50);
        feed.Data.Items.RemoveAt(2);
        feed.Data.Items.Add(new() { Date = Monday.AddDays(1), OwnerFamilyMemberId = 1, CalendarSourceId = 1,
            StartTime = new(8, 30), EndTime = new(9, 0), Title = "Naturorienterande ämnen (G/NO)\nNO\nABCD" });
        feed.Data.Items.Add(new() { Date = Monday.AddDays(2), OwnerFamilyMemberId = 1, CalendarSourceId = 1,
            StartTime = new(9, 30), EndTime = new(10, 0), Title = "Bild (G/BL)\nBL\nTEST" });
        var cut = RenderComponent<SchedulePage>();
        cut.Find(".track .changed .short-title").TextContent.Should().Be("SO");
        cut.Find(".track .changed").Click();
        var dialog = cut.Find("dialog");
        dialog.GetAttribute("aria-labelledby").Should().Be("lesson-title");
        cut.Find("#lesson-title").TextContent.Should().Be("Samhällsorienterande ämnen");
        cut.Find("dialog .time").TextContent.Should().Be("08:20–09:10");
        dialog.TextContent.Should().Contain("50 minuter").And.Contain("Måndag 11 januari");
        cut.FindAll("dialog details").Should().BeEmpty();
        cut.Find("dialog .reminders").TextContent.Should().Contain("Påminnelser");
        cut.Find("dialog form[method=dialog] button[aria-label='Stäng']").Should().NotBeNull();
        cut.Find(".calendar-view-tab:nth-child(3)").Click();
        cut.Find(".agenda .changed .full-title").TextContent.Should().Be("Samhällsorienterande ämnen");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AssignmentKeepsCalendarDateAndDescriptionWithoutInferringDeadline(bool allDay)
    {
        var item = feed.Data.Items.Single(i => i.IsAllDay && i.OwnerFamilyMemberId == 1);
        item.OwnerName = "Elev A";
        item.SourceDisplayName = "Skolschema";
        item.Title = "Matteläxa";
        item.Description = "Måndag 11 januari 2027 kl: 10:25.";
        item.IsAllDay = allDay;
        if (!allDay)
        {
            item.StartTime = new(11, 15);
            item.EndTime = new(11, 45);
        }
        var cut = RenderComponent<SchedulePage>();
        cut.Find(allDay ? ".assignments .lesson" : ".track [aria-label*='Matteläxa']").Click();
        cut.Find("dialog header div span").TextContent.Should().Be("Läxa · Elev A");
        cut.Find("dialog .when").TextContent.Should().Contain("Måndag 11 januari").And.NotContain("10:25");
        cut.Find("dialog .source-time").TextContent.Should().Contain("Tid enligt källan").And.Contain("10:25");
        cut.FindAll("dialog details").Should().BeEmpty();
        cut.Find("dialog").TextContent.Should().NotContain("Inlämning").And.NotContain("Lektionstid");
        cut.FindAll("dialog .field").Should().ContainSingle();
        if (allDay)
            cut.Find("dialog").TextContent.Should().NotContain("00:00");
        else
            cut.Find("dialog .when").TextContent.Should().Contain("Schematid 11:15–11:45");
    }

    [Fact]
    public void AssignmentPreviewStillExpandsAndOmitsMissingDetails()
    {
        for (var i = 1; i < 3; i++)
            feed.Data.Items.Add(new() { Date = Monday.AddDays(i), CalendarSourceId = 1, OwnerFamilyMemberId = 1,
                IsAllDay = true, Title = "Läxa" });
        var cut = RenderComponent<SchedulePage>();
        cut.FindAll(".assignments .lesson").Count.Should().Be(2);
        cut.Find(".assignments [aria-expanded=false]").Click();
        cut.FindAll(".assignments .lesson").Count.Should().Be(3);
        cut.Find(".assignments .lesson").Click();
        cut.Find("dialog header div span").TextContent.Should().Be("Läxa");
        cut.FindAll("dialog section p, dialog .source, dialog .field").Should().BeEmpty();
        cut.FindAll("dialog details").Should().BeEmpty();
    }

    [Fact]
    public void HandlesUnavailableAndUnconnectedSchedules()
    {
        feed.Error = true;
        var cut = RenderComponent<SchedulePage>();
        cut.WaitForElement("[role=alert]");
        feed.Error = false;
        feed.Data = new();
        cut.Find("[role=alert] button").Click();
        cut.WaitForElement("a[href='/calendar/sources']");
        cut.Markup.Should().Contain("Inget skolschema");
    }

    [Fact]
    public void RecognizesValidatedSubjectsAndFallsBackForMissingMetadata()
    {
        var first = ScheduleLesson.From(new() { Title = "Språk (G:1/SP)\nSP \nÅÄÖ" });
        var next = ScheduleLesson.From(new() { Title = "Språk (G:2/SP)\nSP \nTEST" });
        first.Color.Should().Be(next.Color).And.NotContain("muted");
        first.Subject.Should().Be("Språk");
        ScheduleLesson.From(new() { Title = "Språk (G/SP)\nZZ\nTEST" }).Color.Should().Contain("muted");
        ScheduleLesson.From(new()).Subject.Should().Be("Utan titel");
        ScheduleLesson.From(new() { Title = "Besök", Description = "Läxa", IsAllDay = true }).Homework.Should().BeFalse();
    }

    [Fact]
    public void ArrangesChainsOfOverlapsAndResetsAfterTouchingIntervals()
    {
        ScheduleLesson Slot(int start, int end) => ScheduleLesson.From(new()
            { StartTime = new(start, 0), EndTime = new(end, 0) });
        var slots = ScheduleSlot.Arrange([Slot(8, 10), Slot(9, 11), Slot(10, 12), Slot(12, 13)]).ToList();
        slots.Select(s => s.Columns).Should().Equal(2, 2, 2, 1);
        slots.Select(s => s.Column).Should().Equal(0, 1, 0, 0);
    }

    [Theory]
    [InlineData(true, "default", "hemskärmen")]
    [InlineData(false, "denied", "blockerade")]
    [InlineData(false, "default", "Tillåt")]
    [InlineData(false, "granted", "Aktivera")]
    public void MissingPushExplainsNextStep(bool ios, string permission, string expected)
    {
        JSInterop.Setup<PushEnvironmentState>("phewPush.getEnvironmentState", true)
            .SetResult(new() { IsIos = ios, IsSupported = true, Permission = permission });
        var cut = RenderComponent<SchedulePage>();
        cut.Find(".assignments .lesson").Click();
        cut.Find(".reminders").TextContent.Should().Contain(expected);
        cut.FindAll(".reminders button").Should().BeEmpty();
    }

    [Fact]
    public void ReminderEditorRequiresAnExplicitChoiceAndSupportsCustomTime()
    {
        JSInterop.Setup<PushEnvironmentState>("phewPush.getEnvironmentState", true)
            .SetResult(new() { IsSupported = true, Permission = "granted", Endpoint = "device", Auth = "auth" });
        var cut = RenderComponent<SchedulePage>();
        cut.Find(".assignments .lesson").Click();
        cut.Find(".reminders button").Click();
        cut.Find(".save").HasAttribute("disabled").Should().BeTrue();
        cut.Find(".reminders select").Change("Custom");
        cut.Find(".reminders input[type=date]").Change("2027-01-10");
        cut.Find(".reminders input[type=time]").Change("17:00");
        cut.Find(".reminders input[maxlength]").Change("Packa");
        cut.Find(".reminders form").Submit();
        cut.Find(".reminders article").TextContent.Should().Contain("Packa").And.Contain("17:00");
        cut.Find(".reminders article button").Click();
        cut.Find(".reminders input[maxlength]").Change("Ändrad");
        cut.Find(".reminders form").Submit();
        cut.Find(".reminders article").TextContent.Should().Contain("Ändrad");
        cut.FindAll(".reminders article button").Last().Click();
        cut.FindAll(".reminders article").Should().BeEmpty();
    }

    [Fact]
    public void SubjectDefaultsToAllAndSavingRefreshesTheWholeBoardOnce()
    {
        JSInterop.Setup<PushEnvironmentState>("phewPush.getEnvironmentState", true)
            .SetResult(new() { IsSupported = true, Permission = "granted", Endpoint = "device", Auth = "auth" });
        feed.Data.Items[0].ExternalCalendarEventId = 42;
        var cut = RenderComponent<SchedulePage>();
        cut.Find(".lesson.changed").Click();
        cut.Find(".reminders button").Click();
        cut.Find("input[value=all]").HasAttribute("checked").Should().BeTrue();
        cut.FindAll("option[value=Custom]").Should().BeEmpty();
        cut.Find(".preview").TextContent.Should().Contain("18:00");
        cut.Find(".reminders input[maxlength]").Change("Bok");
        cut.Find(".reminders form").Submit();
        cut.WaitForElement(".lesson.changed .reminder-bell");
        feed.OverviewReads.Should().Be(2);
        cut.Find(".rule").TextContent.Should().Contain("Bok").And.Contain("Alla lektioner i Språk");
        cut.FindAll(".rule button").ElementAt(1).Click();
        cut.FindAll(".reminder-bell").Should().BeEmpty();
        var management = RenderComponent<ScheduleRulesPage>();
        management.Find("h2").TextContent.Should().Be("Elev");
        management.Find(".rule").TextContent.Should().Contain("Pausad");
        management.FindAll(".rule button").ElementAt(1).Click();
        management.Find(".rule").TextContent.Should().Contain("Aktiv");
        management.FindAll(".rule button").Last().Click();
        JSInterop.VerifyInvoke("confirm");
        management.FindAll(".rule").Should().ContainSingle();
    }

    [Fact]
    public void SelectedDateInWeekViewHasNoSelectedDecorationWhileTodayKeepsHighlight()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo(nav.GetUriWithQueryParameter("datum", "2027-01-13"));
        var cut = RenderComponent<SchedulePage>();
        cut.WaitForElement(".headers .day-heading");
        cut.FindAll(".headers .selected").Should().BeEmpty();
        cut.Find(".headers .today").TextContent.Should().Contain("Måndag");

        var cssPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Phew.Client", "Components", "Schedule", "ScheduleBoard.razor.css"));
        var css = File.ReadAllText(cssPath);
        css.Should().NotContain(".day-heading.selected");
        css.Should().NotContain("inset 0 -3px");
    }

    private sealed class Feed : HttpMessageHandler
    {
        public int OverviewReads;
        private ScheduleRuleDto? rule;
        public List<string> Requests { get; } = [];
        public bool Error { get; set; }
        public ScheduleRangeResponseDto Data { get; set; } = new()
        {
            RangeStart = Monday, RangeEnd = Monday.AddDays(6),
            FamilyMembers = [new() { Id = 1, Name = "A" }, new() { Id = 2, Name = "B" }, new() { Id = 3, Name = "C" }],
            Sources = [
                new() { CalendarSourceId = 1, OwnerFamilyMemberId = 1 },
                new() { CalendarSourceId = 2, OwnerFamilyMemberId = 1 },
                new() { CalendarSourceId = 3, OwnerFamilyMemberId = 2 }
            ],
            Items = [
                new() { Date = Monday, OwnerFamilyMemberId = 1, CalendarSourceId = 1, IsException = true,
                    StartTime = new(8, 20), EndTime = new(9, 10), Title = "Språk (G:2/SP)\nSP \nABCD,ÖÄÅ",
                    Location = "Sal 3", SourceDisplayName = "Skola" },
                new() { Date = Monday, OwnerFamilyMemberId = 1, CalendarSourceId = 2, IsCancelled = true,
                    StartTime = new(8, 20), EndTime = new(9, 10), Title = "Workshop" },
                new() { Date = Monday.AddDays(5), OwnerFamilyMemberId = 1, CalendarSourceId = 2,
                    StartTime = new(10, 0), EndTime = new(11, 0), Title = "Besök" },
                new() { Date = Monday, OwnerFamilyMemberId = 1, CalendarSourceId = 1, IsAllDay = true, Title = "Läxa" },
                new() { Date = Monday, OwnerFamilyMemberId = 2, CalendarSourceId = 3, IsAllDay = true, Title = "Utflykt" }
            ]
        };

        private async Task<HttpResponseMessage> RulesAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var input = await request.Content!.ReadFromJsonAsync<ScheduleRuleRequest>(ct);
            var next = new DateTimeOffset(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
            var action = request.RequestUri!.Segments.Last();
            if (action == "create")
                rule = new(7, 1, "Elev", 1, "Skola", "SP", "Språk", input!.Weekday, input.Timing,
                    input.LocalTime, input.Message, true, next, next);
            if (action is "pause" or "resume") rule = rule! with { Active = action == "resume" };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new ScheduleRuleResult(rule == null ? [] : [rule], next)) };
        }

        private async Task<HttpResponseMessage> RemindersAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var input = await request.Content!.ReadFromJsonAsync<ScheduleReminderRequest>(ct);
            var result = new ScheduleReminderList(true, "Europe/Stockholm", []);
            if (request.RequestUri!.Segments.Last() == "overview")
            {
                OverviewReads++;
                if (rule?.Active == true) result.ActiveEvents.Add(42);
            }
            if (rule != null) result.Rules.Add(rule);
            if (request.RequestUri!.Segments.Last() is "create" or "update")
                result.Items.Add(new(1, input!.Timing!.Value, input.Date!.Value, input.Time!.Value,
                    input.Message, CalendarReminderDeliveryStatus.Pending));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/v1/calendar/schedules/rules/"))
                return RulesAsync(request, ct);
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/v1/calendar/schedules/reminders/"))
                return RemindersAsync(request, ct);
            request.RequestUri!.AbsolutePath.Should().Be("/api/v1/calendar/schedules");
            Requests.Add(request.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage(Error ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                { Content = JsonContent.Create(Data) });
        }
    }
}
