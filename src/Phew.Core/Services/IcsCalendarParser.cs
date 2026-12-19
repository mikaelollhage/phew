using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Phew.Core.Models;

namespace Phew.Core.Services;

public sealed record IcsParseResult(
    bool Succeeded,
    IReadOnlyList<IcsExpandedEvent> Events,
    string? CalendarName = null,
    string? DefaultTimeZoneId = null,
    string? ErrorMessage = null);

public sealed record IcsExpandedEvent(
    string ExternalEventId,
    string? ExternalSeriesMasterId,
    string Title,
    string? Description,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateOnly? AllDayStartDate,
    DateOnly? AllDayEndDateExclusive,
    string TimeZoneId,
    bool IsAllDay,
    string? Location,
    bool IsCancelled,
    string? RecurrenceRule,
    string? ProviderRecurrenceReference,
    bool IsRecurrenceOverride,
    bool IsProviderPrivate);

/// <summary>
/// RFC 5545-compatible iCalendar (.ics) parser and bounded recurrence expander.
/// Zero external dependencies; designed to safely parse real-world feeds (school timetables,
/// SportAdmin, Google/Apple/Outlook ICS exports) while rejecting malformed input cleanly.
/// </summary>
public static class IcsCalendarParser
{
    public const int MaxExpandedOccurrencesPerEvent = 2000;
    public const int MaxTotalExpandedEvents = 25_000;
    public const string OverrideReferencePrefix = "OVERRIDE:";
    private const string FallbackTitle = "(Utan titel)";

    public static IcsParseResult Parse(
        string icsContent,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return new IcsParseResult(false, [], ErrorMessage: "ICS-flödet var tomt.");
        }

        if (windowEndUtc < windowStartUtc)
        {
            return new IcsParseResult(false, [], ErrorMessage: "Ogiltigt synkroniseringsintervall.");
        }

        var unfoldedLines = UnfoldLines(icsContent);
        if (unfoldedLines.Count == 0)
        {
            return new IcsParseResult(false, [], ErrorMessage: "ICS-flödet innehöll inga giltiga rader.");
        }

        var componentStack = new Stack<string>();
        var sawBeginVCalendar = false;
        var sawEndVCalendar = false;
        string? calendarName = null;
        string? calendarTimeZoneId = null;

        var rawEvents = new List<RawVEvent>();
        RawVEvent? currentEvent = null;

        foreach (var rawLine in unfoldedLines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                continue;

            if (!TryParseContentLine(rawLine, out var propName, out var parameters, out var propValue))
            {
                // Non-content line before BEGIN:VCALENDAR means this is likely HTML or garbage
                if (!sawBeginVCalendar)
                {
                    return new IcsParseResult(false, [], ErrorMessage: "Svaret är inte ett giltigt iCalendar/ICS-flöde.");
                }
                continue;
            }

            if (propName == "BEGIN")
            {
                var comp = propValue.Trim().ToUpperInvariant();
                if (comp == "VCALENDAR")
                {
                    sawBeginVCalendar = true;
                }
                else if (comp == "VEVENT" && componentStack.Count > 0 && componentStack.Peek() == "VCALENDAR")
                {
                    currentEvent = new RawVEvent();
                }

                componentStack.Push(comp);
                continue;
            }

            if (propName == "END")
            {
                var comp = propValue.Trim().ToUpperInvariant();
                if (componentStack.Count == 0 || componentStack.Peek() != comp)
                {
                    return new IcsParseResult(false, [], ErrorMessage: $"Ogiltig ICS-struktur: oväntat END:{comp}.");
                }

                componentStack.Pop();

                if (comp == "VEVENT" && currentEvent != null)
                {
                    rawEvents.Add(currentEvent);
                    currentEvent = null;
                }
                else if (comp == "VCALENDAR")
                {
                    sawEndVCalendar = true;
                }

                continue;
            }

            if (componentStack.Count == 0)
                continue;

            var activeComp = componentStack.Peek();

            if (activeComp == "VCALENDAR")
            {
                if (propName == "X-WR-CALNAME" && string.IsNullOrWhiteSpace(calendarName))
                {
                    calendarName = UnescapeText(propValue).Trim();
                }
                else if (propName == "X-WR-TIMEZONE" && string.IsNullOrWhiteSpace(calendarTimeZoneId))
                {
                    calendarTimeZoneId = propValue.Trim();
                }
            }
            else if (activeComp == "VEVENT" && currentEvent != null)
            {
                ApplyEventProperty(currentEvent, propName, parameters, propValue);
            }
            // Properties inside VALARM, VTIMEZONE, STANDARD, DAYLIGHT are intentionally ignored here.
        }

        if (!sawBeginVCalendar || !sawEndVCalendar || componentStack.Count > 0)
        {
            return new IcsParseResult(false, [], ErrorMessage: "Ofullständigt eller ogiltigt iCalendar/ICS-flöde (saknar BEGIN/END:VCALENDAR).");
        }

        var defaultTzId = NormalizeTimeZoneId(calendarTimeZoneId) ?? ExternalCalendarEvent.DefaultTimeZoneId;
        var defaultTz = ResolveTimeZone(defaultTzId);

        // Separate master/standalone events from RECURRENCE-ID overrides
        var overridesByUid = new Dictionary<string, List<ParsedVEvent>>(StringComparer.Ordinal);
        var masters = new List<ParsedVEvent>();

        foreach (var raw in rawEvents)
        {
            if (!TryConvertRawEvent(raw, defaultTzId, defaultTz, out var parsed) || parsed == null)
                continue;

            if (parsed.RecurrenceId != null)
            {
                if (!overridesByUid.TryGetValue(parsed.Uid, out var list))
                {
                    list = [];
                    overridesByUid[parsed.Uid] = list;
                }
                list.Add(parsed);
            }
            else
            {
                masters.Add(parsed);
            }
        }

        var expanded = new List<IcsExpandedEvent>();
        var emittedIds = new HashSet<string>(StringComparer.Ordinal);
        var consumedOverrides = new HashSet<ParsedVEvent>();

        foreach (var master in masters)
        {
            if (expanded.Count >= MaxTotalExpandedEvents)
                break;

            var hasRecurrence = !string.IsNullOrWhiteSpace(master.RecurrenceRule) || master.RDates.Count > 0;
            overridesByUid.TryGetValue(master.Uid, out var uidOverrides);

            if (!hasRecurrence)
            {
                if (IsWithinWindow(master.StartUtc, master.EndUtc, windowStartUtc, windowEndUtc))
                {
                    var extId = MakeSafeExternalId(master.Uid);
                    if (emittedIds.Add(extId))
                    {
                        expanded.Add(ToExpandedEvent(master, extId, masterId: null, recRef: null, isOverride: false));
                    }
                }
                continue;
            }

            var duration = master.EndUtc - master.StartUtc;
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            var allDaySpanDays = master.IsAllDay && master.AllDayStartDate.HasValue
                ? Math.Max(1, (master.AllDayEndDateExclusive ?? master.AllDayStartDate.Value.AddDays(1)).DayNumber - master.AllDayStartDate.Value.DayNumber)
                : 1;

            var occurrenceStarts = ExpandOccurrences(master, windowStartUtc, windowEndUtc);

            // Build lookup for EXDATEs
            var exDateKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ex in master.ExDates)
            {
                exDateKeys.Add(FormatOccurrenceKey(ex, master.IsAllDay));
            }

            // Build lookup for RECURRENCE-ID overrides
            var overrideMap = new Dictionary<string, ParsedVEvent>(StringComparer.Ordinal);
            if (uidOverrides != null)
            {
                foreach (var ov in uidOverrides)
                {
                    var key = FormatOccurrenceKey(ov.RecurrenceId!.Value, ov.RecurrenceIdIsAllDay || master.IsAllDay);
                    overrideMap[key] = ov;
                }
            }

            foreach (var occStart in occurrenceStarts)
            {
                if (expanded.Count >= MaxTotalExpandedEvents)
                    break;

                var key = FormatOccurrenceKey(occStart, master.IsAllDay);
                if (exDateKeys.Contains(key))
                    continue;

                if (overrideMap.TryGetValue(key, out var ov))
                {
                    consumedOverrides.Add(ov);
                    if (IsWithinWindow(ov.StartUtc, ov.EndUtc, windowStartUtc, windowEndUtc))
                    {
                        var ovId = MakeSafeExternalId($"{master.Uid}::{key}");
                        if (emittedIds.Add(ovId))
                        {
                            expanded.Add(ToExpandedEvent(
                                ov,
                                ovId,
                                masterId: MakeSafeExternalId(master.Uid),
                                recRef: OverrideReferencePrefix + key,
                                isOverride: true,
                                fallbackRrule: master.RecurrenceRule));
                        }
                    }
                    continue;
                }

                DateTimeOffset occStartUtc;
                DateTimeOffset occEndUtc;
                DateOnly? allDayStart = null;
                DateOnly? allDayEndExclusive = null;

                if (master.IsAllDay)
                {
                    allDayStart = DateOnly.FromDateTime(occStart.LocalDateTime);
                    allDayEndExclusive = allDayStart.Value.AddDays(allDaySpanDays);
                    occStartUtc = LocalDateTimeToUtc(allDayStart.Value.ToDateTime(TimeOnly.MinValue), master.TimeZone);
                    occEndUtc = LocalDateTimeToUtc(allDayEndExclusive.Value.ToDateTime(TimeOnly.MinValue), master.TimeZone);
                }
                else
                {
                    occStartUtc = LocalDateTimeToUtc(occStart.LocalDateTime, master.TimeZone);
                    occEndUtc = occStartUtc + duration;
                }

                if (!IsWithinWindow(occStartUtc, occEndUtc, windowStartUtc, windowEndUtc))
                    continue;

                var extId = MakeSafeExternalId($"{master.Uid}::{key}");
                if (emittedIds.Add(extId))
                {
                    expanded.Add(new IcsExpandedEvent(
                        ExternalEventId: extId,
                        ExternalSeriesMasterId: MakeSafeExternalId(master.Uid),
                        Title: master.Title,
                        Description: master.Description,
                        StartUtc: occStartUtc,
                        EndUtc: occEndUtc,
                        AllDayStartDate: allDayStart,
                        AllDayEndDateExclusive: allDayEndExclusive,
                        TimeZoneId: master.TimeZoneId,
                        IsAllDay: master.IsAllDay,
                        Location: master.Location,
                        IsCancelled: master.IsCancelled,
                        RecurrenceRule: master.RecurrenceRule,
                        ProviderRecurrenceReference: key,
                        IsRecurrenceOverride: false,
                        IsProviderPrivate: master.IsProviderPrivate));
                }
            }
        }

        // Include any RECURRENCE-ID overrides that were moved into the window (or whose master was omitted from feed)
        foreach (var kvp in overridesByUid)
        {
            foreach (var ov in kvp.Value)
            {
                if (consumedOverrides.Contains(ov) || expanded.Count >= MaxTotalExpandedEvents)
                    continue;

                if (!IsWithinWindow(ov.StartUtc, ov.EndUtc, windowStartUtc, windowEndUtc))
                    continue;

                var key = FormatOccurrenceKey(ov.RecurrenceId!.Value, ov.RecurrenceIdIsAllDay || ov.IsAllDay);
                var ovId = MakeSafeExternalId($"{ov.Uid}::{key}");
                if (emittedIds.Add(ovId))
                {
                    expanded.Add(ToExpandedEvent(
                        ov,
                        ovId,
                        masterId: MakeSafeExternalId(ov.Uid),
                        recRef: OverrideReferencePrefix + key,
                        isOverride: true));
                }
            }
        }

        return new IcsParseResult(
            Succeeded: true,
            Events: expanded,
            CalendarName: calendarName,
            DefaultTimeZoneId: defaultTzId);
    }

    private static IcsExpandedEvent ToExpandedEvent(
        ParsedVEvent ev,
        string externalEventId,
        string? masterId,
        string? recRef,
        bool isOverride,
        string? fallbackRrule = null) =>
        new(
            ExternalEventId: externalEventId,
            ExternalSeriesMasterId: masterId,
            Title: ev.Title,
            Description: ev.Description,
            StartUtc: ev.StartUtc,
            EndUtc: ev.EndUtc,
            AllDayStartDate: ev.AllDayStartDate,
            AllDayEndDateExclusive: ev.AllDayEndDateExclusive,
            TimeZoneId: ev.TimeZoneId,
            IsAllDay: ev.IsAllDay,
            Location: ev.Location,
            IsCancelled: ev.IsCancelled,
            RecurrenceRule: ev.RecurrenceRule ?? fallbackRrule,
            ProviderRecurrenceReference: recRef,
            IsRecurrenceOverride: isOverride,
            IsProviderPrivate: ev.IsProviderPrivate);

    private static bool IsWithinWindow(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc) =>
        startUtc <= windowEndUtc && endUtc >= windowStartUtc;

    private static List<string> UnfoldLines(string content)
    {
        // Strip UTF-8 BOM if present
        if (content.Length > 0 && content[0] == '\uFEFF')
            content = content[1..];

        var result = new List<string>();
        var current = new StringBuilder();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                if (current.Length > 0)
                {
                    current.Append(line.AsSpan(1));
                }
            }
            else
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                current.Append(line);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    private static bool TryParseContentLine(
        string line,
        out string name,
        out Dictionary<string, string> parameters,
        out string value)
    {
        name = string.Empty;
        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        value = string.Empty;

        // Find the first unquoted ':' separating name+params from value
        var inQuotes = false;
        var colonIndex = -1;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ':' && !inQuotes)
            {
                colonIndex = i;
                break;
            }
        }

        if (colonIndex <= 0)
            return false;

        var header = line[..colonIndex];
        value = line[(colonIndex + 1)..];

        // Split header by unquoted ';'
        var parts = SplitUnquoted(header, ';');
        if (parts.Count == 0 || string.IsNullOrWhiteSpace(parts[0]))
            return false;

        name = parts[0].Trim().ToUpperInvariant();
        for (var i = 1; i < parts.Count; i++)
        {
            var eqIdx = parts[i].IndexOf('=');
            if (eqIdx <= 0) continue;

            var pName = parts[i][..eqIdx].Trim().ToUpperInvariant();
            var pVal = parts[i][(eqIdx + 1)..].Trim();
            if (pVal.Length >= 2 && pVal[0] == '"' && pVal[^1] == '"')
            {
                pVal = pVal[1..^1];
            }
            parameters[pName] = pVal;
        }

        return true;
    }

    private static List<string> SplitUnquoted(string text, char separator)
    {
        var result = new List<string>();
        var inQuotes = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (text[i] == separator && !inQuotes)
            {
                result.Add(text[start..i]);
                start = i + 1;
            }
        }
        result.Add(text[start..]);
        return result;
    }

    private static void ApplyEventProperty(
        RawVEvent ev,
        string propName,
        Dictionary<string, string> parameters,
        string value)
    {
        switch (propName)
        {
            case "UID":
                ev.Uid = value.Trim();
                break;
            case "SUMMARY":
                ev.Summary = UnescapeText(value).Trim();
                break;
            case "DESCRIPTION":
                ev.Description = UnescapeText(value).Trim();
                break;
            case "LOCATION":
                ev.Location = UnescapeText(value).Trim();
                break;
            case "STATUS":
                ev.Status = value.Trim().ToUpperInvariant();
                break;
            case "CLASS":
                ev.Classification = value.Trim().ToUpperInvariant();
                break;
            case "DTSTART":
                ev.DtStart = new RawDateProp(value.Trim(), parameters);
                break;
            case "DTEND":
                ev.DtEnd = new RawDateProp(value.Trim(), parameters);
                break;
            case "DURATION":
                ev.Duration = value.Trim();
                break;
            case "RRULE":
                ev.RecurrenceRule = value.Trim();
                break;
            case "RECURRENCE-ID":
                ev.RecurrenceId = new RawDateProp(value.Trim(), parameters);
                break;
            case "EXDATE":
                ev.ExDates.Add(new RawDateProp(value.Trim(), parameters));
                break;
            case "RDATE":
                ev.RDates.Add(new RawDateProp(value.Trim(), parameters));
                break;
        }
    }

    private static bool TryConvertRawEvent(
        RawVEvent raw,
        string defaultTzId,
        TimeZoneInfo defaultTz,
        out ParsedVEvent? parsed)
    {
        parsed = null;
        if (raw.DtStart == null)
            return false;

        if (!TryParseDateProp(raw.DtStart, defaultTzId, defaultTz, out var startPoint))
            return false;

        var evTzId = startPoint.TimeZoneId;
        var evTz = startPoint.TimeZone;

        DateTimeOffset endUtc;
        DateOnly? allDayStart = null;
        DateOnly? allDayEndExclusive = null;

        if (startPoint.IsAllDay)
        {
            allDayStart = DateOnly.FromDateTime(startPoint.LocalDateTime);
            if (raw.DtEnd != null && TryParseDateProp(raw.DtEnd, evTzId, evTz, out var endPoint))
            {
                var endDate = DateOnly.FromDateTime(endPoint.LocalDateTime);
                allDayEndExclusive = endDate > allDayStart.Value ? endDate : allDayStart.Value.AddDays(1);
            }
            else if (!string.IsNullOrWhiteSpace(raw.Duration) && TryParseDuration(raw.Duration, out var dur) && dur.TotalDays >= 1)
            {
                allDayEndExclusive = allDayStart.Value.AddDays((int)Math.Ceiling(dur.TotalDays));
            }
            else
            {
                allDayEndExclusive = allDayStart.Value.AddDays(1);
            }

            endUtc = LocalDateTimeToUtc(allDayEndExclusive.Value.ToDateTime(TimeOnly.MinValue), evTz);
        }
        else
        {
            if (raw.DtEnd != null && TryParseDateProp(raw.DtEnd, evTzId, evTz, out var endPoint))
            {
                endUtc = endPoint.UtcDateTime >= startPoint.UtcDateTime ? endPoint.UtcDateTime : startPoint.UtcDateTime;
            }
            else if (!string.IsNullOrWhiteSpace(raw.Duration) && TryParseDuration(raw.Duration, out var dur) && dur >= TimeSpan.Zero)
            {
                endUtc = startPoint.UtcDateTime + dur;
            }
            else
            {
                endUtc = startPoint.UtcDateTime;
            }
        }

        var title = string.IsNullOrWhiteSpace(raw.Summary) ? FallbackTitle : raw.Summary;
        if (title.Length > ExternalCalendarEvent.MaxTitleLength)
        {
            title = title[..ExternalCalendarEvent.MaxTitleLength];
        }

        var uid = string.IsNullOrWhiteSpace(raw.Uid)
            ? $"generated-{ComputeShortHash($"{raw.DtStart.Value}|{raw.DtEnd?.Value}|{title}")}"
            : raw.Uid;

        ParsedDatePoint? recurrenceId = null;
        var recurrenceIdIsAllDay = false;
        if (raw.RecurrenceId != null && TryParseDateProp(raw.RecurrenceId, evTzId, evTz, out var recIdPoint))
        {
            recurrenceId = recIdPoint;
            recurrenceIdIsAllDay = recIdPoint.IsAllDay;
        }

        var exDates = new List<ParsedDatePoint>();
        foreach (var exProp in raw.ExDates)
        {
            foreach (var part in exProp.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseDateProp(new RawDateProp(part.Trim(), exProp.Parameters), evTzId, evTz, out var exPt))
                {
                    exDates.Add(exPt);
                }
            }
        }

        var rDates = new List<ParsedDatePoint>();
        foreach (var rProp in raw.RDates)
        {
            foreach (var part in rProp.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryParseDateProp(new RawDateProp(part.Trim(), rProp.Parameters), evTzId, evTz, out var rPt))
                {
                    rDates.Add(rPt);
                }
            }
        }

        var isCancelled = string.Equals(raw.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase);
        var isPrivate = string.Equals(raw.Classification, "PRIVATE", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(raw.Classification, "CONFIDENTIAL", StringComparison.OrdinalIgnoreCase);

        parsed = new ParsedVEvent
        {
            Uid = uid,
            Title = title,
            Description = string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description,
            Location = string.IsNullOrWhiteSpace(raw.Location) ? null : raw.Location,
            StartPoint = startPoint,
            StartUtc = startPoint.UtcDateTime,
            EndUtc = endUtc,
            AllDayStartDate = allDayStart,
            AllDayEndDateExclusive = allDayEndExclusive,
            IsAllDay = startPoint.IsAllDay,
            TimeZoneId = evTzId,
            TimeZone = evTz,
            IsCancelled = isCancelled,
            IsProviderPrivate = isPrivate,
            RecurrenceRule = raw.RecurrenceRule,
            RecurrenceId = recurrenceId,
            RecurrenceIdIsAllDay = recurrenceIdIsAllDay,
            ExDates = exDates,
            RDates = rDates
        };
        return true;
    }

    private static bool TryParseDateProp(
        RawDateProp prop,
        string fallbackTzId,
        TimeZoneInfo fallbackTz,
        out ParsedDatePoint point)
    {
        point = default;
        var val = prop.Value.Trim();
        if (string.IsNullOrEmpty(val))
            return false;

        var isDateValue =
            (prop.Parameters.TryGetValue("VALUE", out var valueType) &&
             string.Equals(valueType, "DATE", StringComparison.OrdinalIgnoreCase)) ||
            (val.Length == 8 && val.All(char.IsDigit));

        var tzId = prop.Parameters.TryGetValue("TZID", out var rawTzId) && !string.IsNullOrWhiteSpace(rawTzId)
            ? (NormalizeTimeZoneId(rawTzId) ?? fallbackTzId)
            : fallbackTzId;
        var tz = ResolveTimeZone(tzId);

        if (isDateValue)
        {
            if (!DateOnly.TryParseExact(val, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return false;

            var localDt = date.ToDateTime(TimeOnly.MinValue);
            var utc = LocalDateTimeToUtc(localDt, tz);
            point = new ParsedDatePoint(localDt, utc, true, tzId, tz);
            return true;
        }

        if (val.EndsWith('Z'))
        {
            var core = val[..^1];
            if (!DateTime.TryParseExact(core, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var utcDt))
                return false;

            var utcOffset = new DateTimeOffset(DateTime.SpecifyKind(utcDt, DateTimeKind.Utc));
            var localInFallback = TimeZoneInfo.ConvertTime(utcOffset, fallbackTz).DateTime;
            point = new ParsedDatePoint(localInFallback, utcOffset, false, fallbackTzId, fallbackTz, IsUtcOrigin: true);
            return true;
        }

        if (DateTime.TryParseExact(val, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDateTime))
        {
            var utc = LocalDateTimeToUtc(localDateTime, tz);
            point = new ParsedDatePoint(localDateTime, utc, false, tzId, tz);
            return true;
        }

        return false;
    }

    private static List<ParsedDatePoint> ExpandOccurrences(
        ParsedVEvent master,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        var results = new List<ParsedDatePoint>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(ParsedDatePoint pt)
        {
            var key = FormatOccurrenceKey(pt, master.IsAllDay);
            if (seenKeys.Add(key))
            {
                results.Add(pt);
            }
        }

        if (!string.IsNullOrWhiteSpace(master.RecurrenceRule))
        {
            foreach (var pt in ExpandRRule(master, windowStartUtc, windowEndUtc))
            {
                TryAdd(pt);
                if (results.Count >= MaxExpandedOccurrencesPerEvent)
                    break;
            }
        }
        else
        {
            TryAdd(master.StartPoint);
        }

        foreach (var rDate in master.RDates)
        {
            if (results.Count >= MaxExpandedOccurrencesPerEvent)
                break;
            TryAdd(rDate);
        }

        results.Sort((a, b) => a.UtcDateTime.CompareTo(b.UtcDateTime));
        return results;
    }

    private static IEnumerable<ParsedDatePoint> ExpandRRule(
        ParsedVEvent master,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        var rule = ParseRRule(master.RecurrenceRule!, master.TimeZoneId, master.TimeZone);
        if (rule == null)
        {
            yield return master.StartPoint;
            yield break;
        }

        var dtStartLocal = master.StartPoint.LocalDateTime;
        var timeOfDay = dtStartLocal.TimeOfDay;
        var effectiveUntilUtc = rule.UntilUtc.HasValue && rule.UntilUtc.Value < windowEndUtc
            ? rule.UntilUtc.Value
            : windowEndUtc;

        // Expand slightly past windowStartUtc backwards? No, occurrences before dtStartLocal are never valid;
        // we step forward from dtStartLocal up to effectiveUntilUtc, counting all generated instances for COUNT.
        var generatedTotal = 0;
        var yieldedCount = 0;
        var duration = master.EndUtc - master.StartUtc;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;

        // Guard against runaway iteration
        var maxIterations = 20_000;
        var iterations = 0;

        if (rule.Freq == "DAILY")
        {
            var currentDate = DateOnly.FromDateTime(dtStartLocal);
            while (iterations++ < maxIterations && yieldedCount < MaxExpandedOccurrencesPerEvent)
            {
                if (rule.ByMonth.Count > 0 && !rule.ByMonth.Contains(currentDate.Month))
                {
                    currentDate = currentDate.AddDays(rule.Interval);
                    continue;
                }
                if (rule.ByDay.Count > 0 && !rule.ByDay.Any(d => d.Day == currentDate.DayOfWeek))
                {
                    currentDate = currentDate.AddDays(rule.Interval);
                    continue;
                }

                var candidateLocal = currentDate.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay));
                var candidateUtc = LocalDateTimeToUtc(candidateLocal, master.TimeZone);

                if (candidateUtc > effectiveUntilUtc)
                    break;

                if (candidateLocal >= dtStartLocal)
                {
                    generatedTotal++;
                    if (rule.Count.HasValue && generatedTotal > rule.Count.Value)
                        break;

                    if (candidateUtc + duration >= windowStartUtc)
                    {
                        yieldedCount++;
                        yield return new ParsedDatePoint(candidateLocal, candidateUtc, master.IsAllDay, master.TimeZoneId, master.TimeZone);
                    }
                }

                currentDate = currentDate.AddDays(rule.Interval);
            }
        }
        else if (rule.Freq == "WEEKLY")
        {
            var weekDays = rule.ByDay.Count > 0
                ? rule.ByDay.Select(d => d.Day).Distinct().ToList()
                : new List<DayOfWeek> { dtStartLocal.DayOfWeek };

            var weekStart = GetWeekStart(DateOnly.FromDateTime(dtStartLocal), rule.WeekStart);

            while (iterations++ < maxIterations && yieldedCount < MaxExpandedOccurrencesPerEvent)
            {
                var candidatesInWeek = new List<DateOnly>();
                for (var offset = 0; offset < 7; offset++)
                {
                    var d = weekStart.AddDays(offset);
                    if (weekDays.Contains(d.DayOfWeek))
                    {
                        if (rule.ByMonth.Count == 0 || rule.ByMonth.Contains(d.Month))
                        {
                            candidatesInWeek.Add(d);
                        }
                    }
                }

                candidatesInWeek.Sort();
                var exceededUntil = false;

                foreach (var d in candidatesInWeek)
                {
                    var candidateLocal = d.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay));
                    if (candidateLocal < dtStartLocal)
                        continue;

                    var candidateUtc = LocalDateTimeToUtc(candidateLocal, master.TimeZone);
                    if (candidateUtc > effectiveUntilUtc)
                    {
                        exceededUntil = true;
                        break;
                    }

                    generatedTotal++;
                    if (rule.Count.HasValue && generatedTotal > rule.Count.Value)
                    {
                        exceededUntil = true;
                        break;
                    }

                    if (candidateUtc + duration >= windowStartUtc)
                    {
                        yieldedCount++;
                        yield return new ParsedDatePoint(candidateLocal, candidateUtc, master.IsAllDay, master.TimeZoneId, master.TimeZone);
                    }
                }

                if (exceededUntil)
                    break;

                weekStart = weekStart.AddDays(7 * rule.Interval);
                var nextWeekStartUtc = LocalDateTimeToUtc(weekStart.ToDateTime(TimeOnly.MinValue), master.TimeZone);
                if (nextWeekStartUtc > effectiveUntilUtc)
                    break;
            }
        }
        else if (rule.Freq == "MONTHLY")
        {
            var year = dtStartLocal.Year;
            var month = dtStartLocal.Month;

            while (iterations++ < maxIterations && yieldedCount < MaxExpandedOccurrencesPerEvent)
            {
                var monthStartUtc = LocalDateTimeToUtc(new DateTime(year, month, 1), master.TimeZone);
                if (monthStartUtc > effectiveUntilUtc)
                    break;

                if (rule.ByMonth.Count == 0 || rule.ByMonth.Contains(month))
                {
                    var days = GetMonthlyCandidateDays(year, month, dtStartLocal.Day, rule);
                    var exceeded = false;

                    foreach (var d in days)
                    {
                        var candidateLocal = d.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay));
                        if (candidateLocal < dtStartLocal)
                            continue;

                        var candidateUtc = LocalDateTimeToUtc(candidateLocal, master.TimeZone);
                        if (candidateUtc > effectiveUntilUtc)
                        {
                            exceeded = true;
                            break;
                        }

                        generatedTotal++;
                        if (rule.Count.HasValue && generatedTotal > rule.Count.Value)
                        {
                            exceeded = true;
                            break;
                        }

                        if (candidateUtc + duration >= windowStartUtc)
                        {
                            yieldedCount++;
                            yield return new ParsedDatePoint(candidateLocal, candidateUtc, master.IsAllDay, master.TimeZoneId, master.TimeZone);
                        }
                    }

                    if (exceeded)
                        break;
                }

                var nextMonth = new DateOnly(year, month, 1).AddMonths(rule.Interval);
                year = nextMonth.Year;
                month = nextMonth.Month;
            }
        }
        else if (rule.Freq == "YEARLY")
        {
            var year = dtStartLocal.Year;
            var targetMonths = rule.ByMonth.Count > 0 ? rule.ByMonth : new List<int> { dtStartLocal.Month };

            while (iterations++ < maxIterations && yieldedCount < MaxExpandedOccurrencesPerEvent)
            {
                var yearStartUtc = LocalDateTimeToUtc(new DateTime(year, 1, 1), master.TimeZone);
                if (yearStartUtc > effectiveUntilUtc)
                    break;

                var exceeded = false;
                foreach (var m in targetMonths.OrderBy(x => x))
                {
                    var days = GetMonthlyCandidateDays(year, m, dtStartLocal.Day, rule);
                    foreach (var d in days)
                    {
                        var candidateLocal = d.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay));
                        if (candidateLocal < dtStartLocal)
                            continue;

                        var candidateUtc = LocalDateTimeToUtc(candidateLocal, master.TimeZone);
                        if (candidateUtc > effectiveUntilUtc)
                        {
                            exceeded = true;
                            break;
                        }

                        generatedTotal++;
                        if (rule.Count.HasValue && generatedTotal > rule.Count.Value)
                        {
                            exceeded = true;
                            break;
                        }

                        if (candidateUtc + duration >= windowStartUtc)
                        {
                            yieldedCount++;
                            yield return new ParsedDatePoint(candidateLocal, candidateUtc, master.IsAllDay, master.TimeZoneId, master.TimeZone);
                        }
                    }
                    if (exceeded) break;
                }

                if (exceeded)
                    break;

                year += rule.Interval;
            }
        }
        else
        {
            yield return master.StartPoint;
        }
    }

    private static List<DateOnly> GetMonthlyCandidateDays(int year, int month, int defaultDay, ParsedRRule rule)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var result = new HashSet<DateOnly>();

        if (rule.ByDay.Count > 0)
        {
            foreach (var byDay in rule.ByDay)
            {
                var matching = new List<DateOnly>();
                for (var day = 1; day <= daysInMonth; day++)
                {
                    var d = new DateOnly(year, month, day);
                    if (d.DayOfWeek == byDay.Day)
                    {
                        matching.Add(d);
                    }
                }

                if (!byDay.Ordinal.HasValue)
                {
                    foreach (var m in matching) result.Add(m);
                }
                else if (byDay.Ordinal.Value > 0 && byDay.Ordinal.Value <= matching.Count)
                {
                    result.Add(matching[byDay.Ordinal.Value - 1]);
                }
                else if (byDay.Ordinal.Value < 0 && -byDay.Ordinal.Value <= matching.Count)
                {
                    result.Add(matching[matching.Count + byDay.Ordinal.Value]);
                }
            }
        }
        else if (rule.ByMonthDay.Count > 0)
        {
            foreach (var md in rule.ByMonthDay)
            {
                var resolved = md > 0 ? md : daysInMonth + 1 + md;
                if (resolved >= 1 && resolved <= daysInMonth)
                {
                    result.Add(new DateOnly(year, month, resolved));
                }
            }
        }
        else if (defaultDay >= 1 && defaultDay <= daysInMonth)
        {
            result.Add(new DateOnly(year, month, defaultDay));
        }

        return result.OrderBy(d => d).ToList();
    }

    private static DateOnly GetWeekStart(DateOnly date, DayOfWeek weekStart)
    {
        var diff = (7 + (date.DayOfWeek - weekStart)) % 7;
        return date.AddDays(-diff);
    }

    private static ParsedRRule? ParseRRule(string raw, string tzId, TimeZoneInfo tz)
    {
        var parts = raw.Split(';', StringSplitOptions.RemoveEmptyEntries);
        string? freq = null;
        var interval = 1;
        int? count = null;
        DateTimeOffset? untilUtc = null;
        var byDay = new List<ByDaySpec>();
        var byMonthDay = new List<int>();
        var byMonth = new List<int>();
        var weekStart = DayOfWeek.Monday;

        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var k = part[..eq].Trim().ToUpperInvariant();
            var v = part[(eq + 1)..].Trim().ToUpperInvariant();

            switch (k)
            {
                case "FREQ":
                    freq = v;
                    break;
                case "INTERVAL":
                    if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInterval) && parsedInterval >= 1)
                        interval = Math.Min(parsedInterval, 1000);
                    break;
                case "COUNT":
                    if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount) && parsedCount >= 1)
                        count = Math.Min(parsedCount, MaxExpandedOccurrencesPerEvent);
                    break;
                case "UNTIL":
                    if (TryParseDateProp(new RawDateProp(v, new Dictionary<string, string>()), tzId, tz, out var untilPt))
                    {
                        untilUtc = untilPt.IsAllDay
                            ? untilPt.UtcDateTime.AddDays(1).AddSeconds(-1)
                            : untilPt.UtcDateTime;
                    }
                    break;
                case "BYDAY":
                    foreach (var token in v.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (TryParseByDay(token.Trim(), out var spec))
                            byDay.Add(spec);
                    }
                    break;
                case "BYMONTHDAY":
                    foreach (var token in v.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var md) && md is >= -31 and <= 31 && md != 0)
                            byMonthDay.Add(md);
                    }
                    break;
                case "BYMONTH":
                    foreach (var token in v.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bm) && bm is >= 1 and <= 12)
                            byMonth.Add(bm);
                    }
                    break;
                case "WKST":
                    if (TryParseDayOfWeek(v, out var wkst))
                        weekStart = wkst;
                    break;
            }
        }

        if (freq is not ("DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY"))
            return null;

        return new ParsedRRule(freq, interval, count, untilUtc, byDay, byMonthDay, byMonth, weekStart);
    }

    private static bool TryParseByDay(string token, out ByDaySpec spec)
    {
        spec = default;
        if (token.Length < 2) return false;
        var dayCode = token[^2..];
        if (!TryParseDayOfWeek(dayCode, out var dow))
            return false;

        if (token.Length == 2)
        {
            spec = new ByDaySpec(dow, null);
            return true;
        }

        var ordPart = token[..^2];
        if (int.TryParse(ordPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ord) && ord is >= -53 and <= 53 && ord != 0)
        {
            spec = new ByDaySpec(dow, ord);
            return true;
        }

        return false;
    }

    private static bool TryParseDayOfWeek(string code, out DayOfWeek day)
    {
        switch (code)
        {
            case "MO": day = DayOfWeek.Monday; return true;
            case "TU": day = DayOfWeek.Tuesday; return true;
            case "WE": day = DayOfWeek.Wednesday; return true;
            case "TH": day = DayOfWeek.Thursday; return true;
            case "FR": day = DayOfWeek.Friday; return true;
            case "SA": day = DayOfWeek.Saturday; return true;
            case "SU": day = DayOfWeek.Sunday; return true;
            default: day = DayOfWeek.Monday; return false;
        }
    }

    private static bool TryParseDuration(string raw, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim().ToUpperInvariant();
        var negative = false;
        var idx = 0;
        if (s[idx] == '+') idx++;
        else if (s[idx] == '-') { negative = true; idx++; }

        if (idx >= s.Length || s[idx] != 'P') return false;
        idx++;

        var days = 0;
        var hours = 0;
        var minutes = 0;
        var seconds = 0;
        var inTime = false;
        var numStart = -1;

        for (; idx < s.Length; idx++)
        {
            var c = s[idx];
            if (c == 'T')
            {
                inTime = true;
                continue;
            }
            if (char.IsDigit(c))
            {
                if (numStart < 0) numStart = idx;
                continue;
            }
            if (numStart < 0) return false;
            if (!int.TryParse(s[numStart..idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
                return false;
            numStart = -1;

            switch (c)
            {
                case 'W': days += num * 7; break;
                case 'D': days += num; break;
                case 'H' when inTime: hours += num; break;
                case 'M' when inTime: minutes += num; break;
                case 'S' when inTime: seconds += num; break;
                default: return false;
            }
        }

        var span = new TimeSpan(days, hours, minutes, seconds);
        duration = negative ? -span : span;
        return true;
    }

    private static string FormatOccurrenceKey(ParsedDatePoint point, bool isAllDay) =>
        isAllDay
            ? point.LocalDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : point.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static DateTimeOffset LocalDateTimeToUtc(DateTime localDateTime, TimeZoneInfo tz)
    {
        var unspecified = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }

        var offset = tz.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private static string? NormalizeTimeZoneId(string? rawTzId)
    {
        if (string.IsNullOrWhiteSpace(rawTzId))
            return null;

        var trimmed = rawTzId.Trim().Trim('"');
        if (trimmed.StartsWith('/'))
        {
            // Some ICS generators emit "/freeassociation.sourceforge.net/Europe/Stockholm"
            var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                trimmed = $"{parts[^2]}/{parts[^1]}";
            }
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(trimmed, out var ianaId))
        {
            return ianaId;
        }

        return trimmed;
    }

    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            var trimmed = timeZoneId.Trim();
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(trimmed);
            }
            catch
            {
            }

            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var winId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(winId);
                }
                catch
                {
                }
            }

            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(trimmed, out var ianaId))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(ianaId);
                }
                catch
                {
                }
            }
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        }
        catch
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
            }
            catch
            {
                return TimeZoneInfo.Utc;
            }
        }
    }

    private static string UnescapeText(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\\'))
            return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                switch (next)
                {
                    case 'n':
                    case 'N':
                        sb.Append('\n');
                        i++;
                        continue;
                    case ',':
                    case ';':
                    case '\\':
                        sb.Append(next);
                        i++;
                        continue;
                }
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static string MakeSafeExternalId(string raw)
    {
        if (raw.Length <= ExternalCalendarEvent.MaxExternalEventIdLength)
            return raw;

        var hash = ComputeShortHash(raw);
        var prefixLen = ExternalCalendarEvent.MaxExternalEventIdLength - hash.Length - 1;
        return $"{raw[..prefixLen]}_{hash}";
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private sealed class RawVEvent
    {
        public string? Uid { get; set; }
        public string? Summary { get; set; }
        public string? Description { get; set; }
        public string? Location { get; set; }
        public string? Status { get; set; }
        public string? Classification { get; set; }
        public RawDateProp? DtStart { get; set; }
        public RawDateProp? DtEnd { get; set; }
        public string? Duration { get; set; }
        public string? RecurrenceRule { get; set; }
        public RawDateProp? RecurrenceId { get; set; }
        public List<RawDateProp> ExDates { get; } = [];
        public List<RawDateProp> RDates { get; } = [];
    }

    private sealed record RawDateProp(string Value, Dictionary<string, string> Parameters);

    private readonly record struct ParsedDatePoint(
        DateTime LocalDateTime,
        DateTimeOffset UtcDateTime,
        bool IsAllDay,
        string TimeZoneId,
        TimeZoneInfo TimeZone,
        bool IsUtcOrigin = false);

    private sealed class ParsedVEvent
    {
        public string Uid { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string? Description { get; init; }
        public string? Location { get; init; }
        public ParsedDatePoint StartPoint { get; init; }
        public DateTimeOffset StartUtc { get; init; }
        public DateTimeOffset EndUtc { get; init; }
        public DateOnly? AllDayStartDate { get; init; }
        public DateOnly? AllDayEndDateExclusive { get; init; }
        public bool IsAllDay { get; init; }
        public string TimeZoneId { get; init; } = ExternalCalendarEvent.DefaultTimeZoneId;
        public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
        public bool IsCancelled { get; init; }
        public bool IsProviderPrivate { get; init; }
        public string? RecurrenceRule { get; init; }
        public ParsedDatePoint? RecurrenceId { get; init; }
        public bool RecurrenceIdIsAllDay { get; init; }
        public List<ParsedDatePoint> ExDates { get; init; } = [];
        public List<ParsedDatePoint> RDates { get; init; } = [];
    }

    private readonly record struct ByDaySpec(DayOfWeek Day, int? Ordinal);

    private sealed record ParsedRRule(
        string Freq,
        int Interval,
        int? Count,
        DateTimeOffset? UntilUtc,
        List<ByDaySpec> ByDay,
        List<int> ByMonthDay,
        List<int> ByMonth,
        DayOfWeek WeekStart);
}
