using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Models;
using Phew.Core.Services;
using static Phew.Client.Components.Calendar.CalendarPushSettingsCard;

namespace Phew.Tests.Components;

public class FamilyPageTests : TestContext
{
    private static readonly DateOnly Today = new(2027, 1, 11);
    private readonly Feed feed = new();

    public FamilyPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/schedule.js").Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();
        var dates = new SwedishLocalDateProvider();
        dates.SetClientLocalDate(Today);
        Services.AddSingleton(new LocalDateSyncService(dates));
        Services.AddSingleton<TimeProvider>(new FixedTime());
        Services.AddSingleton<ConnectivityService>();
        Services.AddSingleton<RealtimeEventService>();
        Services.AddSingleton(new HttpClient(feed) { BaseAddress = new Uri("http://localhost/") });
        Services.AddSingleton<CalendarAndMenuClient>();
        Services.AddSingleton<AdminClient>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void ListsOnlyActiveProfilesWithDirectLinks(int count)
    {
        feed.People = Enumerable.Range(1, count + 1).Select(i =>
            new FamilyMemberSummaryDto { Id = i, Name = $"Person {i}", IsActive = i <= count }).ToList();
        var cut = RenderComponent<FamilyPage>();
        cut.WaitForAssertion(() => cut.FindAll(".profiles a").Count.Should().Be(count));
        if (count == 0) cut.Markup.Should().Contain("lagt till en profil");
        else
        {
            cut.Markup.Should().Contain("Välj familjemedlem").And.NotContain("Vem vill du titta på?");
            cut.Find($".profiles a[href='family/{count}']").TextContent.Should().Contain($"Person {count}");
        }
        feed.Paths.Should().HaveCount(2);
    }

    [Fact]
    public void SeparatesTasksFiltersActivitiesAndOpensExistingDetails()
    {
        var shared = new CalendarTimelineItem { NativeCalendarEventId = 1, Title = "Gemensam", Date = Today };
        feed.Events = [shared, shared,
            shared with { NativeCalendarEventId = 2, Title = "Annan", OwnerFamilyMemberId = 2 },
            shared with { NativeCalendarEventId = 3, Title = "Match", ParticipantMemberIds = [1, 2], Date = Today.AddDays(1) }];
        feed.School = [
            new() { OwnerFamilyMemberId = 1, Date = Today, Title = "Musik" },
            new() { OwnerFamilyMemberId = 2, Date = Today, Title = "Historia" },
            new() { OwnerFamilyMemberId = 1, Date = Today, Title = "Läxa", Description = "kl. 16:30", IsAllDay = true }];
        var cut = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 1));
        cut.WaitForElement(".lesson");
        cut.FindAll(".calendar-event-item").Count.Should().Be(2);
        cut.Markup.Should().Contain("Gemensam").And.Contain("Match").And.NotContain("Annan").And.NotContain("Historia");
        cut.Find(".plan").TextContent.Should().Contain("Musik").And.NotContain("Läxa");
        cut.FindAll(".lesson").Last().TextContent.Should().Contain("16:30");
        cut.Find(".calendar-event-summary-btn").Click();
        cut.Find(".calendar-event-summary-btn").GetAttribute("aria-expanded").Should().Be("true");
        cut.FindAll(".lesson").Last().Click();
        cut.Find("dialog h2").TextContent.Should().Contain("Läxa");
        cut.SetParametersAndRender(p => p.Add(c => c.MemberId, 2));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Historia").And.NotContain("Musik"));
    }

    [Fact]
    public void ShowsOnlyUpcomingRemindersWithOneReadPerSource()
    {
        JSInterop.Setup<PushEnvironmentState>("phewPush.getEnvironmentState", true)
            .SetResult(new() { IsSupported = true, Permission = "granted", Endpoint = "device", Auth = "auth" });
        feed.Events = [new() { NativeCalendarEventId = 1, Title = "Match", Date = Today,
            StartTime = new(17, 0), ReminderMinutesBefore = 15 }];
        var cut = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 1));
        cut.WaitForAssertion(() => cut.Find("ul.panel").TextContent.Should()
            .Contain("16:45").And.Contain("Kalender").And.Contain("Läxa").And.Contain("Lektion").And.NotContain("Passerad"));
        feed.Paths.Should().HaveCount(3);
        feed.Paths.Last().Should().EndWith("/schedules/upcoming-reminders");
    }

    [Fact]
    public void RecoversFromPartialFailureAndHandlesUnknownProfile()
    {
        feed.FailCalendar = true;
        var cut = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 1));
        cut.WaitForElement(".warning");
        cut.Find("h1").TextContent.Should().Be("A");
        feed.FailCalendar = false;
        cut.Find(".warning button").Click();
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("En lugn dag! Inga aktiviteter inplanerade.")
            .And.NotContain("lektioner").And.NotContain("Kunde inte"));
        cut.SetParametersAndRender(p => p.Add(c => c.MemberId, 99));
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("inaktiv").And.NotContain("Personlig översikt").And.NotContain("Mitt hem"));
    }

    [Fact]
    public void FiltersSharedCalendarEventsByParticipantAcrossTodayUpcomingSevenDaysAndReminders()
    {
        JSInterop.Setup<PushEnvironmentState>("phewPush.getEnvironmentState", true)
            .SetResult(new() { IsSupported = true, Permission = "granted", Endpoint = "device", Auth = "auth" });

        feed.People = [
            new() { Id = 1, Name = "Ebba", IsActive = true },
            new() { Id = 2, Name = "Saga", IsActive = true }
        ];
        feed.Events = [
            new() { Origin = CalendarEventOrigin.Native, CalendarSourceId = 1, NativeCalendarEventId = 1,
                OwnershipScope = CalendarOwnershipScope.Household, ParticipantMemberIds = [1],
                Title = "Innebandy – Ebba", Date = Today, StartTime = new(17, 0), ReminderMinutesBefore = 15 },
            new() { Origin = CalendarEventOrigin.Native, CalendarSourceId = 1, NativeCalendarEventId = 2,
                OwnershipScope = CalendarOwnershipScope.Household, ParticipantMemberIds = [2],
                Title = "Innebandy F20 – Saga", Date = Today, StartTime = new(18, 0), ReminderMinutesBefore = 15 },
            new() { Origin = CalendarEventOrigin.External, CalendarSourceId = 2, ExternalCalendarEventId = 3,
                OwnershipScope = CalendarOwnershipScope.Household, ParticipantMemberIds = [2],
                Title = "Innebandy F19 – Saga", Date = Today.AddDays(2), StartTime = new(19, 0), ReminderMinutesBefore = 30 },
            new() { Origin = CalendarEventOrigin.Native, CalendarSourceId = 1, NativeCalendarEventId = 4,
                OwnershipScope = CalendarOwnershipScope.Household, ParticipantMemberIds = [],
                Title = "Familjemiddag", Date = Today.AddDays(1), StartTime = new(18, 0) },
            new() { Origin = CalendarEventOrigin.Native, CalendarSourceId = 1, NativeCalendarEventId = 5,
                OwnershipScope = CalendarOwnershipScope.Household, ParticipantMemberIds = [1, 2],
                Title = "Gemensam cup", Date = Today.AddDays(3), StartTime = new(10, 0) }
        ];

        var ebbaCut = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 1));
        ebbaCut.WaitForAssertion(() => ebbaCut.Markup.Should().Contain("Personlig översikt"));
        ebbaCut.Markup.Should().Contain("Innebandy – Ebba")
            .And.Contain("Familjemiddag")
            .And.Contain("Gemensam cup")
            .And.NotContain("Innebandy F20 – Saga")
            .And.NotContain("Innebandy F19 – Saga");
        ebbaCut.FindAll(".calendar-event-item").Count.Should().Be(3);
        ebbaCut.FindAll(".date").Select(d => d.TextContent).Should().HaveCount(3);
        ebbaCut.Find("ul.panel").TextContent.Should().Contain("Innebandy – Ebba").And.NotContain("Innebandy F20 – Saga");
        ebbaCut.FindAll("h2 svg").Should().NotBeEmpty();

        var sagaCut = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 2));
        sagaCut.WaitForAssertion(() => sagaCut.Markup.Should().Contain("Innebandy F20 – Saga"));
        sagaCut.Markup.Should().Contain("Innebandy F19 – Saga")
            .And.Contain("Familjemiddag")
            .And.Contain("Gemensam cup")
            .And.NotContain("Innebandy – Ebba");
    }

    [Fact]
    public void AdaptsEmptyStatesAndHomeworkSectionByActualScheduleConnection()
    {
        feed.People = [
            new() { Id = 1, Name = "Barn", IsActive = true },
            new() { Id = 2, Name = "Vuxen", IsActive = true }
        ];
        feed.ScheduleSources = [
            new() { CalendarSourceId = 10, OwnerFamilyMemberId = 1, IsEnabled = true, SubscriptionType = CalendarSubscriptionType.Schedule }
        ];

        // Person WITH active schedule connection (even with 0 lessons today) keeps school empty states.
        var withSchedule = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 1));
        withSchedule.WaitForAssertion(() => withSchedule.Markup.Should().Contain("Inga lektioner eller aktiviteter inplanerade."));
        withSchedule.Markup.Should().Contain("Läxor och uppgifter").And.Contain("Inga läxor de närmaste sju dagarna.");

        // Person WITHOUT active schedule connection hides homework/lesson messaging while keeping 7-day calendar overview.
        var withoutSchedule = RenderComponent<FamilyPage>(p => p.Add(c => c.MemberId, 2));
        withoutSchedule.WaitForAssertion(() => withoutSchedule.Markup.Should().Contain("En lugn dag! Inga aktiviteter inplanerade."));
        withoutSchedule.Markup.Should().NotContain("lektioner").And.NotContain("Läxor och uppgifter").And.Contain("Kommande sju dagar");
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 11, 8, 0, 0, TimeSpan.Zero);
    }

    private sealed class Feed : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public bool FailCalendar;
        public List<FamilyMemberSummaryDto> People = [new() { Id = 1, Name = "A", IsActive = true },
            new() { Id = 2, Name = "B", IsActive = true }];
        public List<CalendarTimelineItem> Events = [];
        public List<ScheduleItemDto> School = [];
        public List<IcsSubscriptionDto> ScheduleSources = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            if (FailCalendar && path.EndsWith("/timeline")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            var now = new FixedTime().GetUtcNow();
            var content = path.Split('/').Last() switch
            {
                "timeline" => JsonContent.Create(new CalendarTimelineResponseDto { FamilyMembers = People, Items = Events }),
                "schedules" => JsonContent.Create(new ScheduleRangeResponseDto { FamilyMembers = People, Items = School, Sources = ScheduleSources }),
                "upcoming-reminders" => JsonContent.Create(new UpcomingScheduleReminder[] {
                    new(now.AddHours(1), "Läxa", null), new(now.AddHours(2), "Matte", null), new(now.AddHours(-1), "Passerad", null) }),
                _ => throw new InvalidOperationException(path)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
