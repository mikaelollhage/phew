using FluentAssertions;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public sealed class IcsCalendarParserTests
{
    private static readonly DateTimeOffset WindowStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = new(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);

    [Fact]
    public void Parse_BasicEventWithFoldedLinesEscapesAndValarm_ShouldExtractCorrectFields()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "PRODID:-//PHEW Test//EN\r\n" +
            "X-WR-CALNAME:Fotboll P15\r\n" +
            "X-WR-TIMEZONE:Europe/Stockholm\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:match-001@sportadmin.se\r\n" +
            "DTSTART;TZID=Europe/Stockholm:20260510T100000\r\n" +
            "DTEND;TZID=Europe/Stockholm:20260510T113000\r\n" +
            "SUMMARY:Seriematch\\, IFK\r\n" +
            "  vs AIK\r\n" +
            "DESCRIPTION:Samling 09:15\\nTa med vattenflaska\\; benskydd.\r\n" +
            "LOCATION:IP Plan 2\\, Norra\r\n" +
            "BEGIN:VALARM\r\n" +
            "ACTION:DISPLAY\r\n" +
            "SUMMARY:Alarm title must not overwrite event\r\n" +
            "DESCRIPTION:Alarm description must not overwrite event\r\n" +
            "TRIGGER:-PT15M\r\n" +
            "END:VALARM\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        result.CalendarName.Should().Be("Fotboll P15");
        result.Events.Should().ContainSingle();

        var ev = result.Events[0];
        ev.ExternalEventId.Should().Be("match-001@sportadmin.se");
        ev.Title.Should().Be("Seriematch, IFK vs AIK");
        ev.Description.Should().Be("Samling 09:15\nTa med vattenflaska; benskydd.");
        ev.Location.Should().Be("IP Plan 2, Norra");
        ev.IsAllDay.Should().BeFalse();
        ev.IsCancelled.Should().BeFalse();
        // May 10 in Europe/Stockholm is CEST (UTC+2)
        ev.StartUtc.Should().Be(new DateTimeOffset(2026, 5, 10, 8, 0, 0, TimeSpan.Zero));
        ev.EndUtc.Should().Be(new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Parse_AllDaySingleAndMultiDayEvents_ShouldPreserveLocalDates()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:holiday-1\r\n" +
            "DTSTART;VALUE=DATE:20260606\r\n" +
            "SUMMARY:Nationaldagen\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:camp-1\r\n" +
            "DTSTART;VALUE=DATE:20260710\r\n" +
            "DTEND;VALUE=DATE:20260713\r\n" +
            "SUMMARY:Sommarläger\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        result.Events.Should().HaveCount(2);

        var single = result.Events.Single(e => e.ExternalEventId == "holiday-1");
        single.IsAllDay.Should().BeTrue();
        single.AllDayStartDate.Should().Be(new DateOnly(2026, 6, 6));
        single.AllDayEndDateExclusive.Should().Be(new DateOnly(2026, 6, 7));

        var multi = result.Events.Single(e => e.ExternalEventId == "camp-1");
        multi.IsAllDay.Should().BeTrue();
        multi.AllDayStartDate.Should().Be(new DateOnly(2026, 7, 10));
        multi.AllDayEndDateExclusive.Should().Be(new DateOnly(2026, 7, 13));
    }

    [Fact]
    public void Parse_RecurringWeeklyLessonAcrossDstTransition_ShouldPreserveLocalWallClockTime()
    {
        // Europe/Stockholm switches from CET (+01:00) to CEST (+02:00) on Sunday 2026-03-29.
        // A Monday 08:15 lesson on 2026-03-23 is 07:15 UTC, and on 2026-03-30 must be 06:15 UTC (still 08:15 local!).
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:lesson-math\r\n" +
            "DTSTART;TZID=Europe/Stockholm:20260323T081500\r\n" +
            "DTEND;TZID=Europe/Stockholm:20260323T091500\r\n" +
            "RRULE:FREQ=WEEKLY;COUNT=2\r\n" +
            "SUMMARY:Matematik\r\n" +
            "LOCATION:Sal 204\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        result.Events.Should().HaveCount(2);

        var beforeDst = result.Events[0];
        var afterDst = result.Events[1];

        beforeDst.StartUtc.Should().Be(new DateTimeOffset(2026, 3, 23, 7, 15, 0, TimeSpan.Zero));
        afterDst.StartUtc.Should().Be(new DateTimeOffset(2026, 3, 30, 6, 15, 0, TimeSpan.Zero));

        var tz = IcsCalendarParser.ResolveTimeZone("Europe/Stockholm");
        TimeZoneInfo.ConvertTime(beforeDst.StartUtc, tz).Hour.Should().Be(8);
        TimeZoneInfo.ConvertTime(beforeDst.StartUtc, tz).Minute.Should().Be(15);
        TimeZoneInfo.ConvertTime(afterDst.StartUtc, tz).Hour.Should().Be(8);
        TimeZoneInfo.ConvertTime(afterDst.StartUtc, tz).Minute.Should().Be(15);
    }

    [Fact]
    public void Parse_UtcTimestampsAndWindowsTimeZoneIds_ShouldConvertAccurately()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:utc-ev\r\n" +
            "DTSTART:20260401T120000Z\r\n" +
            "DTEND:20260401T130000Z\r\n" +
            "SUMMARY:UTC Event\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:win-tz-ev\r\n" +
            "DTSTART;TZID=\"W. Europe Standard Time\":20260401T140000\r\n" +
            "DTEND;TZID=\"W. Europe Standard Time\":20260401T150000\r\n" +
            "SUMMARY:Windows TZ Event\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        result.Events.Should().HaveCount(2);
        result.Events.Single(e => e.ExternalEventId == "utc-ev").StartUtc
            .Should().Be(new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));
        result.Events.Single(e => e.ExternalEventId == "win-tz-ev").StartUtc
            .Should().Be(new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Parse_RecurringWithExdateRdateAndRecurrenceIdOverride_ShouldHandleExceptionsAndCancellations()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:svenska-7b\r\n" +
            "DTSTART;TZID=Europe/Stockholm:20260907T090000\r\n" +
            "DTEND;TZID=Europe/Stockholm:20260907T100000\r\n" +
            "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=4\r\n" +
            "EXDATE;TZID=Europe/Stockholm:20260909T090000\r\n" +
            "RDATE;TZID=Europe/Stockholm:20260918T090000\r\n" +
            "SUMMARY:Svenska\r\n" +
            "LOCATION:Sal 101\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:svenska-7b\r\n" +
            "RECURRENCE-ID;TZID=Europe/Stockholm:20260914T090000\r\n" +
            "DTSTART;TZID=Europe/Stockholm:20260914T103000\r\n" +
            "DTEND;TZID=Europe/Stockholm:20260914T113000\r\n" +
            "SUMMARY:Svenska (Vikarie)\r\n" +
            "LOCATION:Biblioteket\r\n" +
            "END:VEVENT\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:svenska-7b\r\n" +
            "RECURRENCE-ID;TZID=Europe/Stockholm:20260916T090000\r\n" +
            "DTSTART;TZID=Europe/Stockholm:20260916T090000\r\n" +
            "DTEND;TZID=Europe/Stockholm:20260916T100000\r\n" +
            "SUMMARY:Svenska\r\n" +
            "STATUS:CANCELLED\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        // Original 4: Sep 7 (Mon), Sep 9 (Wed - EXDATE), Sep 14 (Mon - overridden), Sep 16 (Wed - cancelled override) + RDATE Sep 18 (Fri)
        // Total = 4 occurrences (Sep 7, Sep 14 override, Sep 16 cancelled override, Sep 18 RDATE)
        result.Events.Should().HaveCount(4);

        // EXDATE Sep 9 must be excluded
        result.Events.Should().NotContain(e => e.StartUtc.UtcDateTime.Date == new DateTime(2026, 9, 9));

        // Sep 14 override must reflect moved time and new room
        var moved = result.Events.Single(e => e.StartUtc.UtcDateTime.Date == new DateTime(2026, 9, 14));
        moved.Title.Should().Be("Svenska (Vikarie)");
        moved.Location.Should().Be("Biblioteket");
        moved.IsRecurrenceOverride.Should().BeTrue();
        moved.IsCancelled.Should().BeFalse();
        moved.StartUtc.Should().Be(new DateTimeOffset(2026, 9, 14, 8, 30, 0, TimeSpan.Zero));

        // Sep 16 cancelled override must preserve IsCancelled=true
        var cancelled = result.Events.Single(e => e.StartUtc.UtcDateTime.Date == new DateTime(2026, 9, 16));
        cancelled.IsCancelled.Should().BeTrue();
        cancelled.IsRecurrenceOverride.Should().BeTrue();

        // RDATE Sep 18 must be present
        result.Events.Should().Contain(e => e.StartUtc.UtcDateTime.Date == new DateTime(2026, 9, 18));
    }

    [Fact]
    public void Parse_MissingOptionalFields_ShouldUseSafeDefaults()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "VERSION:2.0\r\n" +
            "BEGIN:VEVENT\r\n" +
            "DTSTART:20260501T100000Z\r\n" +
            "DURATION:PT45M\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var result = IcsCalendarParser.Parse(ics, WindowStart, WindowEnd);

        result.Succeeded.Should().BeTrue();
        result.Events.Should().ContainSingle();
        var ev = result.Events[0];
        ev.Title.Should().Be("(Utan titel)");
        ev.ExternalEventId.Should().StartWith("generated-");
        ev.EndUtc.Should().Be(ev.StartUtc.AddMinutes(45));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html><body>Login required</body></html>")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nSUMMARY:Truncated")]
    [InlineData("BEGIN:VCALENDAR\r\nEND:VEVENT\r\nEND:VCALENDAR")]
    public void Parse_MalformedFeeds_ShouldFailCleanly(string malformed)
    {
        var result = IcsCalendarParser.Parse(malformed, WindowStart, WindowEnd);

        result.Succeeded.Should().BeFalse();
        result.Events.Should().BeEmpty();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
    }
}
