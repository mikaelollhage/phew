using FluentAssertions;
using Phew.Core.Models;
using Phew.Core.Services;

namespace Phew.Tests.Core;

public class SwedishLocalDateProviderTests
{
    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
    }
    [Fact]
    public void GetLocalToday_ShouldResolveInitialSwedishDateFromTimeProvider()
    {
        // 2026-11-29 23:30 UTC is 2026-11-30 00:30 CET in Europe/Stockholm
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 23, 30, 0, TimeSpan.Zero));
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 30), "Europe/Stockholm");

        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public void GetLocalToday_ShouldAdvanceAcrossMidnightAfterClientInitialization()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 22, 59, 0, TimeSpan.Zero)); // 23:59 CET
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 29), "Europe/Stockholm");
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 29));

        fakeTime.Advance(TimeSpan.FromMinutes(2)); // 00:01 CET on 2026-11-30

        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public void GetLocalToday_ShouldAdvanceAcrossMultipleDays()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 29), "Europe/Stockholm");
        fakeTime.Advance(TimeSpan.FromDays(4));

        provider.GetLocalToday().Should().Be(new DateOnly(2026, 12, 3));
    }

    [Fact]
    public void GetLocalToday_ShouldRespectBrowserTimezoneDifferingFromServerTimezone()
    {
        // 2026-11-30 04:30 UTC = 2026-11-30 05:30 in Stockholm, but 2026-11-29 23:30 in America/New_York
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 4, 30, 0, TimeSpan.Zero));
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 29), "America/New_York");
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 29));

        // 30 minutes later: 2026-11-30 05:00 UTC = 2026-11-30 00:00 in America/New_York
        fakeTime.Advance(TimeSpan.FromMinutes(30));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public void GetLocalToday_ShouldHandleMonthYearAndIsoWeekYearRollover()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 22, 55, 0, TimeSpan.Zero)); // 23:55 CET
        var provider = new SwedishLocalDateProvider(fakeTime);
        provider.SetClientLocalDate(new DateOnly(2026, 12, 31), "Europe/Stockholm");

        CalendarWeek.FromDate(provider.GetLocalToday()).IsoYear.Should().Be(2026);
        CalendarWeek.FromDate(provider.GetLocalToday()).IsoWeek.Should().Be(53);

        // Advance past New Year midnight -> 2027-01-01 (still ISO 2026-W53)
        fakeTime.Advance(TimeSpan.FromMinutes(10));
        provider.GetLocalToday().Should().Be(new DateOnly(2027, 1, 1));
        CalendarWeek.FromDate(provider.GetLocalToday()).IsoYear.Should().Be(2026);
        CalendarWeek.FromDate(provider.GetLocalToday()).IsoWeek.Should().Be(53);

        // Advance 3 days to Monday 2027-01-04 -> ISO 2027-W01
        fakeTime.Advance(TimeSpan.FromDays(3));
        provider.GetLocalToday().Should().Be(new DateOnly(2027, 1, 4));
        CalendarWeek.FromDate(provider.GetLocalToday()).IsoYear.Should().Be(2027);
        CalendarWeek.FromDate(provider.GetLocalToday()).IsoWeek.Should().Be(1);
    }

    [Fact]
    public void GetLocalToday_ShouldHandleSwedishDaylightSavingTransitions()
    {
        // Spring forward: 2026-03-29 (02:00 CET -> 03:00 CEST, 23-hour day)
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 3, 28, 22, 59, 0, TimeSpan.Zero)); // 23:59 CET
        var provider = new SwedishLocalDateProvider(fakeTime);
        provider.SetClientLocalDate(new DateOnly(2026, 3, 28), "Europe/Stockholm");

        fakeTime.Advance(TimeSpan.FromMinutes(2)); // 2026-03-28 23:01 UTC = 2026-03-29 00:01 CET
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 3, 29));

        // 23 hours later: 2026-03-29 22:01 UTC = 2026-03-30 00:01 CEST
        fakeTime.Advance(TimeSpan.FromHours(23));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 3, 30));

        // Autumn back: 2026-10-25 (03:00 CEST -> 02:00 CET, 25-hour day)
        fakeTime.SetUtcNow(new DateTimeOffset(2026, 10, 24, 21, 59, 0, TimeSpan.Zero)); // 23:59 CEST
        provider.SetClientLocalDate(new DateOnly(2026, 10, 24), "Europe/Stockholm");

        fakeTime.Advance(TimeSpan.FromMinutes(2)); // 2026-10-24 22:01 UTC = 2026-10-25 00:01 CEST
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 10, 25));

        // 24 hours later is only 23:01 CET on 2026-10-25 (still Sunday!)
        fakeTime.Advance(TimeSpan.FromHours(24));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 10, 25));

        // 1 more hour -> 2026-10-26 00:01 CET
        fakeTime.Advance(TimeSpan.FromHours(1));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 10, 26));
    }

    [Fact]
    public void GetLocalToday_ShouldFallbackSafelyWhenTimeZoneIsInvalidOrMissing()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 29), "Invalid/Timezone_Id");
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 29));

        // Even with a manual date-only override, advancing TimeProvider advances the date
        provider.SetClientLocalDate(new DateOnly(2026, 12, 5));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 12, 5));

        fakeTime.Advance(TimeSpan.FromDays(2));
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 12, 7));
    }

    [Fact]
    public void SetClientLocalDate_ShouldHandleTimezoneChangeWhileOpen()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 23, 30, 0, TimeSpan.Zero));
        var provider = new SwedishLocalDateProvider(fakeTime);

        provider.SetClientLocalDate(new DateOnly(2026, 11, 30), "Europe/Stockholm");
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 30));

        // User travels / switches timezone to America/New_York at the same UTC instant
        provider.SetClientLocalDate(new DateOnly(2026, 11, 29), "America/New_York");
        provider.GetLocalToday().Should().Be(new DateOnly(2026, 11, 29));
    }
}
