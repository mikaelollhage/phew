using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Infrastructure.Services;
using static Phew.Core.Models.ScheduleReminderTiming;

namespace Phew.Tests.Push;

public partial class CalendarReminderSchedulerTests
{
    private const string Pe = "Idrott och hälsa (7A/IDH)\nIDH\nABC";

    private async Task<(ScheduleReminderService Service, ScheduleRuleRequest Input, ScheduleReminderRequest Single,
        ExternalCalendarEventInput Item, ExternalCalendarEventService Import)> RuleSetupAsync()
    {
        var (single, item, import) = await SchoolAsync(false);
        item.Title = Pe;
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);
        _timeProvider.SetUtcNow(new(2027, 3, 25, 8, 0, 0, TimeSpan.Zero));
        var input = new ScheduleRuleRequest(single.Endpoint, single.Auth, SourceId: single.SourceId,
            OwnerId: single.OwnerId, ExternalEventId: single.ExternalEventId, Timing: PreviousDayAt,
            LocalTime: new(18, 0), Message: "Packa gympakläder");
        return (new(_dbFactory, _timeProvider), input, single, item, import);
    }

    [Fact]
    public async Task RulePreviewConversionAndLifecycleAreAtomicAndScopedToDevice()
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        var original = (await service.ExecuteAsync("create", null, single)).Items.Single();
        input = input with { ConvertId = original.Id };
        var preview = await service.RulesAsync("preview", input);
        preview.PreviewUtc.Should().Be(new DateTimeOffset(2027, 3, 27, 17, 0, 0, TimeSpan.Zero));
        (await service.ExecuteAsync("list", null, single)).Items.Should().ContainSingle();
        var rule = (await service.RulesAsync("create", input)).Rules.Single();
        rule.NextUtc.Should().Be(preview.PreviewUtc);
        var detail = await service.ExecuteAsync("list", null, single);
        detail.Rules.Should().ContainSingle();
        detail.Items.Should().BeEmpty();
        input = input with { ConvertId = null };
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("create", input));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("list", input with { Auth = "bad" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("create", input with { OwnerId = 999 }));
        var second = (await service.ExecuteAsync("create", null, single)).Items.Single();
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("create", input with { ConvertId = second.Id }));
        (await service.ExecuteAsync("list", null, single)).Items.Should().ContainSingle();
        await service.ExecuteAsync("delete", second.Id, single);
        input = input with { RuleId = rule.Id, ExpectedUpdate = rule.UpdatedAt };
        var paused = (await service.RulesAsync("pause", input)).Rules.Single();
        paused.Active.Should().BeFalse();
        paused.NextUtc.Should().BeNull();
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("resume", input));
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);
        (await service.ExecuteAsync("overview", null, single)).ActiveEvents.Should().BeEmpty();
        var resumed = (await service.RulesAsync("resume", input with { ExpectedUpdate = paused.UpdatedAt })).Rules.Single();
        resumed.NextUtc.Should().Be(preview.PreviewUtc);
        var updated = (await service.RulesAsync("update", input with { ExpectedUpdate = resumed.UpdatedAt,
            Timing = FiveMinutes, Weekday = DayOfWeek.Sunday, Message = "Badkläder" })).Rules.Single();
        updated.NextUtc.Should().Be(item.StartUtc.AddMinutes(-5));
        updated.Message.Should().Be("Badkläder");
        (await service.RulesAsync("delete", input with { ExpectedUpdate = updated.UpdatedAt })).Rules.Should().BeEmpty();
        (await service.ExecuteAsync("overview", null, single)).ActiveEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SchoolChangesReevaluateCodeDayAndUidWithoutGeneratingHolidayLessons(bool weekday)
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        input = input with { Weekday = weekday ? DayOfWeek.Sunday : null, Timing = ThirtyMinutes };
        await service.RulesAsync("create", input);
        async Task<DateTimeOffset?> Sync()
        {
            await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);
            return (await service.RulesAsync("list", input)).Rules.Single().NextUtc;
        }
        item.Title = "Idrott (8B/IDH)\nIDH\nTEST";
        item.ExternalEventId = "new-uid";
        item.StartUtc = item.StartUtc.AddMinutes(25);
        item.EndUtc = item.EndUtc.AddMinutes(25);
        (await Sync()).Should().Be(item.StartUtc.AddMinutes(-30));
        (await Sync()).Should().Be(item.StartUtc.AddMinutes(-30));
        item.Title = "Idrott (8B/MA)\nMA";
        (await Sync()).Should().BeNull();
        item.Title = Pe;
        item.IsCancelled = true;
        (await Sync()).Should().BeNull();
        item.IsCancelled = false;
        item.StartUtc = item.StartUtc.AddDays(1);
        item.EndUtc = item.EndUtc.AddDays(1);
        (await Sync()).Should().Be(weekday ? null : item.StartUtc.AddMinutes(-30));
        await import.ReconcileFullSnapshotAsync(single.SourceId, []);
        (await service.RulesAsync("list", input)).Rules.Single().NextUtc.Should().BeNull();
        item.StartUtc = item.StartUtc.AddDays(202);
        item.EndUtc = item.EndUtc.AddDays(202);
        item.ExternalEventId = "term";
        (await Sync()).Should().Be(item.StartUtc.AddMinutes(-30));
        var extra = new ExternalCalendarEventInput { Title = Pe, ExternalEventId = "extra",
            StartUtc = item.StartUtc.AddHours(2), EndUtc = item.EndUtc.AddHours(2), TimeZoneId = item.TimeZoneId };
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item, extra]);
        (await service.ExecuteAsync("overview", null, single)).ActiveEvents.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Idrott")]
    [InlineData("Fysik (7A/FY)\nMA")]
    [InlineData("Matteläxa (7A/MA)\nMA")]
    [InlineData("Inlämningsuppgift (7A/SO)\nSO")]
    public async Task UnreliableSubjectsAndAssignmentsOnlyAllowIndividualReminders(string title)
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        item.Title = title;
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);
        await Assert.ThrowsAsync<ArgumentException>(() => service.RulesAsync("create", input));
        (await service.ExecuteAsync("create", null, single)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task OverlapsProduceOneHomeEntryAndOnePushAcrossSchedulersAndReimport()
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        var other = await AddSubscriptionAsync("https://web.push.apple.com/other", true);
        var rule = (await service.RulesAsync("create", input)).Rules.Single();
        await service.RulesAsync("create", input with { Weekday = DayOfWeek.Sunday });
        await service.ExecuteAsync("create", null, single with { Timing = PreviousEvening, Message = input.Message });
        var home = new UpcomingScheduleRequest(input.OwnerId, input.Endpoint, input.Auth);
        (await service.UpcomingAsync(home, default)).Should().ContainSingle();
        (await service.UpcomingAsync(home with { Endpoint = other.Endpoint, Auth = other.Auth }, default)).Should().BeEmpty();
        var client = new RecordingWebPushClient((_, _) => new(true, 201, null, false, false));
        _timeProvider.SetUtcNow(rule.NextUtc!.Value);
        await Task.WhenAll(CreateScheduler(client).RunOnceAsync(), CreateScheduler(client).RunOnceAsync());
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);
        await CreateScheduler(client).RunOnceAsync();
        var sent = client.SentPayloads.Single();
        sent.SubscriptionId.Should().NotBe(other.Id);
        using var payload = JsonDocument.Parse(sent.PayloadJson);
        payload.RootElement.GetProperty("body").GetString().Should().Be(input.Message);
        payload.RootElement.GetProperty("url").GetString().Should().Be($"/schedule?datum=2027-03-28&member={input.OwnerId}");
        (await service.ExecuteAsync("overview", null, single)).ActiveEvents.Should().BeEmpty();
        await service.RulesAsync("delete", input with { RuleId = rule.Id, ExpectedUpdate = rule.UpdatedAt });
        await using var db = _dbFactory.CreateDbContext();
        (await db.CalendarReminderDeliveries.CountAsync(d => d.Status == CalendarReminderDeliveryStatus.Sent)).Should().Be(1);
    }

    [Fact]
    public async Task RulesDoNotCrossBetweenChildrenOrSources()
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        await service.RulesAsync("create", input);
        await using var db = _dbFactory.CreateDbContext();
        var owner = await db.FamilyMembers.SingleAsync(m => m.Id == input.OwnerId);
        var otherChild = new FamilyMember { Name = "Barn B", SortOrder = 2 };
        var secondSource = new CalendarSource
        {
            Provider = CalendarSourceProvider.IcsSubscription, SubscriptionType = CalendarSubscriptionType.Schedule,
            OwnershipScope = CalendarOwnershipScope.Personal, OwnerFamilyMember = owner, DisplayName = "Extra skola"
        };
        var otherChildSource = new CalendarSource
        {
            Provider = CalendarSourceProvider.IcsSubscription, SubscriptionType = CalendarSubscriptionType.Schedule,
            OwnershipScope = CalendarOwnershipScope.Personal, OwnerFamilyMember = otherChild, DisplayName = "Barn B skola"
        };
        db.AddRange(otherChild, secondSource, otherChildSource);
        await db.SaveChangesAsync();

        var sameSubject = new ExternalCalendarEventInput
        {
            ExternalEventId = "other-idh", Title = Pe, TimeZoneId = item.TimeZoneId,
            StartUtc = item.StartUtc.AddDays(1), EndUtc = item.EndUtc.AddDays(1)
        };
        await import.ReconcileFullSnapshotAsync(secondSource.Id, [sameSubject]);
        await import.ReconcileFullSnapshotAsync(otherChildSource.Id, [sameSubject]);

        var overview = await service.ExecuteAsync("overview", null, single);
        overview.ActiveEvents.Should().ContainSingle();
        var deliveries = await db.CalendarReminderDeliveries.Include(d => d.ScheduleEvent).ToListAsync();
        deliveries.Should().ContainSingle().Which.ScheduleEvent!.CalendarSourceId.Should().Be(single.SourceId);
    }

    [Theory]
    [InlineData(2027, 3, 29, 8, 0, PreviousDayAt, 2027, 3, 28, 16, 0)] // Sommartid (CEST, UTC+2)
    [InlineData(2027, 11, 1, 8, 0, PreviousDayAt, 2027, 10, 31, 17, 0)] // Vintertid (CET, UTC+1)
    [InlineData(2027, 3, 30, 8, 0, TwoDaysAt, 2027, 3, 28, 16, 0)]     // Två dagar innan över sommartidsomslag
    public async Task DaylightSavingTransitionsCalculateSwedishLocalEvening(
        int year, int month, int day, int hour, int minute,
        ScheduleReminderTiming timing, int expYear, int expMonth, int expDay, int expHour, int expMinute)
    {
        var (service, input, single, item, import) = await RuleSetupAsync();
        _timeProvider.SetUtcNow(new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).AddDays(-5));
        var stockholm = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        var localStart = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        item.StartUtc = new DateTimeOffset(localStart, stockholm.GetUtcOffset(localStart)).ToUniversalTime();
        item.EndUtc = item.StartUtc.AddHours(1);
        await import.ReconcileFullSnapshotAsync(single.SourceId, [item]);

        var rule = (await service.RulesAsync("create", input with { Timing = timing, LocalTime = new(18, 0) })).Rules.Single();
        rule.NextUtc.Should().Be(new DateTimeOffset(expYear, expMonth, expDay, expHour, expMinute, 0, TimeSpan.Zero));
    }
}
