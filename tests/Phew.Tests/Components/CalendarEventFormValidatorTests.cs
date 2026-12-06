using FluentAssertions;
using Phew.Core.Models;
using Phew.Client.Components.Calendar;
using Xunit;

namespace Phew.Tests.Components;

public class CalendarEventFormValidatorTests
{
    [Fact]
    public void ValidateAll_ValidTimedEvent_ReturnsNoErrors()
    {
        var input = new CalendarFormValidationInput(
            Title: "Fotboll",
            DateString: "2026-11-10",
            IsAllDay: false,
            StartTimeString: "17:00",
            EndTimeString: "18:30",
            Location: "IP",
            Notes: null,
            ReminderMinutesBefore: 30,
            IsRecurring: false,
            EditScope: CalendarEditScope.NewEvent,
            RecurrenceIntervalWeeks: 1,
            RecurrenceDaysMask: IsoWeekdayMask.Tuesday,
            RecurrenceEndDateString: null);

        var result = CalendarEventFormValidator.ValidateAll(input);

        result.IsValid.Should().BeTrue();
        result.FieldErrors.Should().BeEmpty();
        result.ParsedDate.Should().Be(new DateOnly(2026, 11, 10));
        result.ParsedStartTime.Should().Be(new TimeOnly(17, 0));
        result.ParsedEndTime.Should().Be(new TimeOnly(18, 30));
    }

    [Fact]
    public void ValidateAll_EndTimeBeforeOrEqualStartTime_ReturnsPlainSwedishError()
    {
        var input = new CalendarFormValidationInput(
            Title: "Simskola",
            DateString: "2026-11-10",
            IsAllDay: false,
            StartTimeString: "13:00",
            EndTimeString: "11:30",
            Location: null,
            Notes: null,
            ReminderMinutesBefore: null,
            IsRecurring: false,
            EditScope: CalendarEditScope.SingleOccurrence,
            RecurrenceIntervalWeeks: 1,
            RecurrenceDaysMask: IsoWeekdayMask.None,
            RecurrenceEndDateString: null);

        var result = CalendarEventFormValidator.ValidateAll(input);

        result.IsValid.Should().BeFalse();
        result.FieldErrors.Should().ContainKey(CalendarFormField.EndTime);
        result.FieldErrors[CalendarFormField.EndTime].Should().Be("Sluttiden måste vara senare än starttiden.");
        result.FieldErrors[CalendarFormField.EndTime].Should().NotContain("Parameter");
    }

    [Fact]
    public void ValidateAll_RecurringValidationErrors_AreMappedToFields()
    {
        var input = new CalendarFormValidationInput(
            Title: "Veckomöte",
            DateString: "2026-11-10",
            IsAllDay: false,
            StartTimeString: "09:00",
            EndTimeString: "",
            Location: null,
            Notes: null,
            ReminderMinutesBefore: null,
            IsRecurring: true,
            EditScope: CalendarEditScope.EntireSeries,
            RecurrenceIntervalWeeks: 0,
            RecurrenceDaysMask: IsoWeekdayMask.None,
            RecurrenceEndDateString: "2026-11-01");

        var result = CalendarEventFormValidator.ValidateAll(input);

        result.IsValid.Should().BeFalse();
        result.FieldErrors.Should().ContainKey(CalendarFormField.RecurrenceIntervalWeeks);
        result.FieldErrors.Should().ContainKey(CalendarFormField.RecurrenceEndDate);
        result.FieldErrors.Should().ContainKey(CalendarFormField.RecurrenceDaysMask);
        result.FieldErrors[CalendarFormField.RecurrenceEndDate].Should()
            .Be("Slutdatum för upprepning kan inte vara tidigare än startdatum.");
    }

    [Fact]
    public void TryMapServiceArgumentException_EndTimeParam_MapsWithoutExposingRawMessage()
    {
        var input = new CalendarFormValidationInput(
            Title: "Test",
            DateString: "2026-11-10",
            IsAllDay: false,
            StartTimeString: "13:00",
            EndTimeString: "11:30",
            Location: null,
            Notes: null,
            ReminderMinutesBefore: null,
            IsRecurring: false,
            EditScope: CalendarEditScope.NewEvent,
            RecurrenceIntervalWeeks: 1,
            RecurrenceDaysMask: IsoWeekdayMask.Tuesday,
            RecurrenceEndDateString: null);

        var ex = new ArgumentException("Sluttid måste vara senare än starttid.", "endTime");

        var mapped = CalendarEventFormValidator.TryMapServiceArgumentException(
            ex,
            input,
            out var field,
            out var message);

        mapped.Should().BeTrue();
        field.Should().Be(CalendarFormField.EndTime);
        message.Should().Be("Sluttiden måste vara senare än starttiden.");
        message.Should().NotContain("Parameter");
        message.Should().NotContain("endTime");
    }
}
