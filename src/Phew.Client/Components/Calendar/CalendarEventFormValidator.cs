using System.Globalization;
using Phew.Core.Models;

namespace Phew.Client.Components.Calendar;

public enum CalendarFormField
{
    Title,
    Date,
    StartTime,
    EndTime,
    Location,
    Reminder,
    RecurrenceIntervalWeeks,
    RecurrenceEndDate,
    RecurrenceDaysMask,
    Notes
}

public sealed record CalendarFormValidationInput(
    string? Title,
    string? DateString,
    bool IsAllDay,
    string? StartTimeString,
    string? EndTimeString,
    string? Location,
    string? Notes,
    int? ReminderMinutesBefore,
    bool IsRecurring,
    CalendarEditScope EditScope,
    int RecurrenceIntervalWeeks,
    IsoWeekdayMask RecurrenceDaysMask,
    string? RecurrenceEndDateString);

public sealed record CalendarFormValidationResult(
    IReadOnlyDictionary<CalendarFormField, string> FieldErrors,
    DateOnly? ParsedDate,
    TimeOnly? ParsedStartTime,
    TimeOnly? ParsedEndTime,
    DateOnly? ParsedRecurrenceEndDate)
{
    public bool IsValid => FieldErrors.Count == 0;
}

public static class CalendarEventFormValidator
{
    public const string TitleRequiredMessage = "Rubrik måste anges.";
    public const string DateInvalidMessage = "Ange ett giltigt datum.";
    public const string StartTimeRequiredMessage = "Starttid måste anges.";
    public const string StartTimeInvalidMessage = "Ange en giltig starttid (HH:mm).";
    public const string EndTimeInvalidMessage = "Ange en giltig sluttid (HH:mm).";
    public const string EndTimeBeforeStartTimeMessage = "Sluttiden måste vara senare än starttiden.";
    public const string ReminderInvalidMessage = "Välj en giltig påminnelse.";
    public const string RecurrenceDaysRequiredMessage = "Välj minst en veckodag för den återkommande händelsen.";
    public const string RecurrenceEndDateInvalidMessage = "Ange ett giltigt slutdatum för upprepningen.";
    public const string RecurrenceEndDateBeforeStartMessage = "Slutdatum för upprepning kan inte vara tidigare än startdatum.";
    public const string EventNotFoundMessage = "Händelsen kunde inte hittas. Den kan ha tagits bort.";
    public const string GenericSaveErrorMessage = "Händelsen kunde inte sparas. Försök igen.";

    public static string TitleMaxLengthMessage => $"Rubriken får vara högst {CalendarEvent.MaxTitleLength} tecken.";
    public static string LocationMaxLengthMessage => $"Platsen får vara högst {CalendarEvent.MaxLocationLength} tecken.";
    public static string NotesMaxLengthMessage => $"Anteckningen får vara högst {CalendarEvent.MaxNotesLength} tecken.";
    public static string RecurrenceIntervalRangeMessage =>
        $"Upprepningsintervallet måste vara mellan 1 och {CalendarEvent.MaxRecurrenceIntervalWeeks} veckor.";

    private static readonly CalendarFormField[] FieldOrder =
    [
        CalendarFormField.Title,
        CalendarFormField.Date,
        CalendarFormField.StartTime,
        CalendarFormField.EndTime,
        CalendarFormField.Location,
        CalendarFormField.Reminder,
        CalendarFormField.RecurrenceIntervalWeeks,
        CalendarFormField.RecurrenceEndDate,
        CalendarFormField.RecurrenceDaysMask,
        CalendarFormField.Notes
    ];

    public static CalendarFormValidationResult ValidateAll(CalendarFormValidationInput input)
    {
        var errors = new Dictionary<CalendarFormField, string>();

        if (ValidateTitle(input.Title) is { } titleError)
            errors[CalendarFormField.Title] = titleError;

        var parsedDate = TryParseDate(input.DateString, out var date) ? date : (DateOnly?)null;
        if (!parsedDate.HasValue)
            errors[CalendarFormField.Date] = DateInvalidMessage;

        TimeOnly? parsedStartTime = null;
        TimeOnly? parsedEndTime = null;

        if (!input.IsAllDay)
        {
            if (ValidateStartTime(input.IsAllDay, input.StartTimeString, out parsedStartTime) is { } startError)
                errors[CalendarFormField.StartTime] = startError;

            if (ValidateEndTime(input.IsAllDay, input.StartTimeString, input.EndTimeString, out parsedEndTime) is { } endError)
                errors[CalendarFormField.EndTime] = endError;
        }

        if (ValidateLocation(input.Location) is { } locationError)
            errors[CalendarFormField.Location] = locationError;

        if (!CalendarReminderOptions.IsValidReminder(input.IsAllDay, input.ReminderMinutesBefore))
            errors[CalendarFormField.Reminder] = ReminderInvalidMessage;

        DateOnly? parsedRecurrenceEndDate = null;
        if (input.EditScope != CalendarEditScope.SingleOccurrence && input.IsRecurring)
        {
            if (ValidateRecurrenceInterval(input.RecurrenceIntervalWeeks) is { } intervalError)
                errors[CalendarFormField.RecurrenceIntervalWeeks] = intervalError;

            if (ValidateRecurrenceEndDate(input.DateString, input.RecurrenceEndDateString, out parsedRecurrenceEndDate) is { } recEndError)
                errors[CalendarFormField.RecurrenceEndDate] = recEndError;

            if (ValidateRecurrenceDaysMask(input.RecurrenceDaysMask) is { } daysError)
                errors[CalendarFormField.RecurrenceDaysMask] = daysError;
        }

        if (ValidateNotes(input.Notes) is { } notesError)
            errors[CalendarFormField.Notes] = notesError;

        return new CalendarFormValidationResult(
            errors,
            parsedDate,
            parsedStartTime,
            parsedEndTime,
            parsedRecurrenceEndDate);
    }

    public static string? ValidateTitle(string? title)
    {
        var trimmed = title?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return TitleRequiredMessage;
        if (trimmed.Length > CalendarEvent.MaxTitleLength)
            return TitleMaxLengthMessage;
        return null;
    }

    public static string? ValidateDate(string? dateString) =>
        TryParseDate(dateString, out _) ? null : DateInvalidMessage;

    public static string? ValidateStartTime(bool isAllDay, string? startTimeString, out TimeOnly? parsedStartTime)
    {
        parsedStartTime = null;
        if (isAllDay)
            return null;

        if (string.IsNullOrWhiteSpace(startTimeString))
            return StartTimeRequiredMessage;

        if (!TryParseTime(startTimeString, out var st))
            return StartTimeInvalidMessage;

        parsedStartTime = st;
        return null;
    }

    public static string? ValidateEndTime(bool isAllDay, string? startTimeString, string? endTimeString, out TimeOnly? parsedEndTime)
    {
        parsedEndTime = null;
        if (isAllDay || string.IsNullOrWhiteSpace(endTimeString))
            return null;

        if (!TryParseTime(endTimeString, out var et))
            return EndTimeInvalidMessage;

        parsedEndTime = et;

        if (!string.IsNullOrWhiteSpace(startTimeString) &&
            TryParseTime(startTimeString, out var st) &&
            et <= st)
        {
            return EndTimeBeforeStartTimeMessage;
        }

        return null;
    }

    public static string? ValidateLocation(string? location)
    {
        var trimmed = string.IsNullOrWhiteSpace(location) ? null : location.Trim();
        return trimmed?.Length > CalendarEvent.MaxLocationLength ? LocationMaxLengthMessage : null;
    }

    public static string? ValidateNotes(string? notes)
    {
        var trimmed = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        return trimmed?.Length > CalendarEvent.MaxNotesLength ? NotesMaxLengthMessage : null;
    }

    public static string? ValidateRecurrenceInterval(int intervalWeeks) =>
        intervalWeeks < 1 || intervalWeeks > CalendarEvent.MaxRecurrenceIntervalWeeks
            ? RecurrenceIntervalRangeMessage
            : null;

    public static string? ValidateRecurrenceDaysMask(IsoWeekdayMask mask) =>
        mask == IsoWeekdayMask.None || !mask.HasValidWeekdaysOnly()
            ? RecurrenceDaysRequiredMessage
            : null;

    public static string? ValidateRecurrenceEndDate(string? startDateString, string? recurrenceEndDateString, out DateOnly? parsedEndDate)
    {
        parsedEndDate = null;
        if (string.IsNullOrWhiteSpace(recurrenceEndDateString))
            return null;

        if (!TryParseDate(recurrenceEndDateString, out var red))
            return RecurrenceEndDateInvalidMessage;

        parsedEndDate = red;

        if (TryParseDate(startDateString, out var startDate) && red < startDate)
            return RecurrenceEndDateBeforeStartMessage;

        return null;
    }

    public static CalendarFormField? GetFirstInvalidField(IReadOnlyDictionary<CalendarFormField, string> errors)
    {
        foreach (var field in FieldOrder)
        {
            if (errors.ContainsKey(field))
                return field;
        }
        return null;
    }

    public static bool TryMapServiceArgumentException(
        ArgumentException ex,
        CalendarFormValidationInput input,
        out CalendarFormField field,
        out string message)
    {
        switch (ex.ParamName)
        {
            case "title":
                field = CalendarFormField.Title;
                message = ValidateTitle(input.Title) ?? TitleRequiredMessage;
                return true;
            case "startTime":
                field = CalendarFormField.StartTime;
                message = ValidateStartTime(input.IsAllDay, input.StartTimeString, out _) ?? StartTimeRequiredMessage;
                return true;
            case "endTime":
                field = CalendarFormField.EndTime;
                message = ValidateEndTime(input.IsAllDay, input.StartTimeString, input.EndTimeString, out _) ?? EndTimeBeforeStartTimeMessage;
                return true;
            case "location":
                field = CalendarFormField.Location;
                message = LocationMaxLengthMessage;
                return true;
            case "notes":
                field = CalendarFormField.Notes;
                message = NotesMaxLengthMessage;
                return true;
            case "reminderMinutesBefore":
                field = CalendarFormField.Reminder;
                message = ReminderInvalidMessage;
                return true;
            case "input":
                if (input.IsRecurring && ValidateRecurrenceInterval(input.RecurrenceIntervalWeeks) is { } intervalMsg)
                {
                    field = CalendarFormField.RecurrenceIntervalWeeks;
                    message = intervalMsg;
                    return true;
                }
                if (input.IsRecurring && ValidateRecurrenceDaysMask(input.RecurrenceDaysMask) is { } daysMsg)
                {
                    field = CalendarFormField.RecurrenceDaysMask;
                    message = daysMsg;
                    return true;
                }
                if (input.IsRecurring && ValidateRecurrenceEndDate(input.DateString, input.RecurrenceEndDateString, out _) is { } recEndMsg)
                {
                    field = CalendarFormField.RecurrenceEndDate;
                    message = recEndMsg;
                    return true;
                }
                break;
        }

        field = default;
        message = string.Empty;
        return false;
    }

    public static bool TryParseDate(string? raw, out DateOnly date) =>
        DateOnly.TryParseExact(raw?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryParseTime(string? raw, out TimeOnly time)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            time = default;
            return false;
        }

        var trimmed = raw.Trim();
        return TimeOnly.TryParseExact(trimmed, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time) ||
               TimeOnly.TryParse(trimmed, CultureInfo.InvariantCulture, out time);
    }
}
