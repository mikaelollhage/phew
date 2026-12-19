using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed partial class ScheduleReminderService(IDbContextFactory<AppDbContext> factory, TimeProvider clock)
{
    internal static bool Available(ExternalCalendarEvent e, int? owner) =>
        owner.HasValue && !e.IsCancelled && !e.IsDeletedAtProvider &&
        e.CalendarSource is { IsEnabled: true, SubscriptionType: CalendarSubscriptionType.Schedule,
            OwnerFamilyMember.IsActive: true } source && source.OwnerFamilyMemberId == owner &&
        (e.OwnerFamilyMemberId ?? owner) == owner;

    internal static DateTime Anchor(ExternalCalendarEvent e, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(e.StartUtc, zone).DateTime;
        return e.IsAllDay
            ? (e.AllDayStartDate ?? DateOnly.FromDateTime(local)).ToDateTime(CalendarReminderOptions.AllDayAnchorTime)
            : local;
    }

    private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone) =>
        SwedishLocalDateProvider.ConvertSwedishLocalToUtc(local, zone);

    internal static DateTimeOffset Trigger(ExternalCalendarEvent e, ScheduleReminderTiming timing, DateTimeOffset custom)
    {
        var zone = IcsCalendarParser.ResolveTimeZone(e.TimeZoneId);
        var local = Anchor(e, zone);
        var start = e.IsAllDay ? ToUtc(local, zone) : e.StartUtc;
        return timing switch
        {
            ScheduleReminderTiming.Start => start,
            ScheduleReminderTiming.FiveMinutes => start.AddMinutes(-5),
            ScheduleReminderTiming.ThirtyMinutes => start.AddMinutes(-30),
            ScheduleReminderTiming.FifteenMinutes => start.AddMinutes(-15),
            ScheduleReminderTiming.OneHour => start.AddHours(-1),
            ScheduleReminderTiming.PreviousEvening => ToUtc(local.Date.AddDays(-1).AddHours(18), zone),
            ScheduleReminderTiming.OneDay => ToUtc(local.AddDays(-1), zone),
            ScheduleReminderTiming.TwoDays => ToUtc(local.AddDays(-2), zone),
            ScheduleReminderTiming.Custom => custom,
            _ => throw new ArgumentException("Välj tid för påminnelsen.")
        };
    }

    private static void Schedule(CalendarReminderDelivery row, DateTimeOffset trigger, DateOnly day, DateTimeOffset now)
    {
        row.OccurrenceDisplayDate = day;
        row.NextAttemptAtUtc = row.ScheduledTriggerUtc = trigger;
        // Allow one 30-second polling interval plus dispatch jitter, never replay a backlog.
        row.ExpiresAtUtc = trigger.AddSeconds(45);
        row.UpdatedAt = now;
        row.AttemptCount = 0;
        row.LastError = null;
        row.LastHttpStatusCode = null;
    }

    public async Task<List<UpcomingScheduleReminder>> UpcomingAsync(UpcomingScheduleRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Auth) || string.IsNullOrWhiteSpace(request.Endpoint))
            return [];

        await using var db = await factory.CreateDbContextAsync(ct);
        var devices = db.PushSubscriptions.Where(s => s.IsActive && s.Endpoint == request.Endpoint &&
            s.Auth == request.Auth).Select(s => s.Id);
        var now = clock.GetUtcNow();
        var until = now.AddDays(8);
        var rows = await db.CalendarReminderDeliveries.AsNoTracking()
            .Include(d => d.ScheduleEvent).ThenInclude(e => e!.CalendarSource).ThenInclude(s => s!.OwnerFamilyMember)
            .Where(d => d.ScheduleOwnerId == request.OwnerId && devices.Contains(d.PushSubscriptionId) &&
                d.Status == CalendarReminderDeliveryStatus.Pending &&
                d.ScheduledTriggerUtc > now && d.ScheduledTriggerUtc < until)
            .OrderBy(d => d.ScheduledTriggerUtc).ToListAsync(ct);
        return rows.Where(d => d.ScheduleEvent != null && Available(d.ScheduleEvent, request.OwnerId))
            .DistinctBy(d => (d.ScheduleEventId, d.ScheduledTriggerUtc, d.ScheduleMessage))
            .Select(d => new UpcomingScheduleReminder(d.ScheduledTriggerUtc, d.ScheduleEvent!.Title, d.ScheduleMessage))
            .ToList();
    }

    public async Task<ScheduleReminderList> ExecuteAsync(string action, long? id, ScheduleReminderRequest request,
        CancellationToken ct = default)
    {
        if (action is not ("list" or "overview" or "create" or "update" or "delete") ||
            (action is "update" or "delete") != id.HasValue)
            throw new ArgumentException("Ogiltig åtgärd.");

        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var device = await db.PushSubscriptions.SingleOrDefaultAsync(s => s.IsActive &&
            s.Endpoint == request.Endpoint && s.Auth == request.Auth, ct);
        if (device == null || string.IsNullOrWhiteSpace(request.Auth))
            return new(false, "", []);

        if (action == "overview")
        {
            var instant = clock.GetUtcNow();
            var start = request.Date;
            var end = start?.AddDays(20);
            var ids = await db.CalendarReminderDeliveries.AsNoTracking().Where(d =>
                d.PushSubscriptionId == device.Id && d.ScheduleEventId != null &&
                d.Status == CalendarReminderDeliveryStatus.Pending && d.ScheduledTriggerUtc > instant &&
                (!start.HasValue || d.OccurrenceDisplayDate >= start && d.OccurrenceDisplayDate <= end) &&
                !d.ScheduleEvent!.IsCancelled && !d.ScheduleEvent.IsDeletedAtProvider &&
                d.ScheduleEvent.CalendarSource!.IsEnabled && d.ScheduleEvent.CalendarSource.OwnerFamilyMemberId == d.ScheduleOwnerId)
                .Select(d => d.ScheduleEventId!.Value).Distinct().ToListAsync(ct);
            return new(true, "", []) { ActiveEvents = ids };
        }

        var e = await db.ExternalCalendarEvents.Include(x => x.CalendarSource).ThenInclude(s => s!.OwnerFamilyMember)
            .SingleOrDefaultAsync(x => x.CalendarSourceId == request.SourceId &&
                x.ExternalEventId == request.ExternalEventId, ct);
        if (e == null || !Available(e, request.OwnerId))
            throw new ArgumentException("Schemaposten är inte tillgänglig. Uppdatera schemat.");

        var zone = IcsCalendarParser.ResolveTimeZone(e.TimeZoneId);
        var day = DateOnly.FromDateTime(Anchor(e, zone));
        var rows = await db.CalendarReminderDeliveries.Where(d => d.ScheduleEventId == e.Id &&
            d.ScheduleRuleId == null && d.ScheduleOwnerId == request.OwnerId && d.PushSubscriptionId == device.Id).ToListAsync(ct);
        var row = rows.SingleOrDefault(d => d.Id == id);
        if (id.HasValue && (row == null || row.Status == CalendarReminderDeliveryStatus.InProgress ||
            action == "update" && row.Status != CalendarReminderDeliveryStatus.Pending))
            throw new ArgumentException("Påminnelsen har ändrats. Öppna schemaposten igen.");

        var now = clock.GetUtcNow();
        if (action == "delete")
        {
            db.Remove(row!);
            rows.Remove(row!);
        }
        else if (action is "create" or "update")
        {
            var timing = request.Timing ?? throw new ArgumentException("Välj tid för påminnelsen.");
            var custom = default(DateTimeOffset);
            if (timing == ScheduleReminderTiming.Custom)
            {
                if (request.Date is not {} date || request.Time is not {} time || date > day ||
                    zone.IsInvalidTime(date.ToDateTime(time)))
                    throw new ArgumentException("Välj en giltig tid senast på schemadagen.");
                custom = ToUtc(date.ToDateTime(time), zone);
            }
            var trigger = Trigger(e, timing, custom);
            if (trigger <= now) throw new ArgumentException("Välj en tid i framtiden.");
            var message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim();
            if (message?.Length > CalendarReminderDelivery.MaxMessageLength)
                throw new ArgumentException("Meddelandet är för långt.");
            if (rows.Any(d => d != row && d.ScheduledTriggerUtc == trigger && d.ScheduleMessage == message &&
                d.Status is CalendarReminderDeliveryStatus.Pending or CalendarReminderDeliveryStatus.InProgress))
                throw new ArgumentException("Den påminnelsen finns redan.");

            if (row == null)
            {
                row = new() { ScheduleEventId = e.Id, ScheduleOwnerId = request.OwnerId,
                    PushSubscriptionId = device.Id, OccurrenceOriginalDate = day, CreatedAt = now };
                rows.Add(row);
                db.Add(row);
            }
            row.ScheduleTiming = timing;
            row.ScheduleMessage = message;
            Schedule(row, trigger, day, now);
        }
        await db.SaveChangesAsync(ct);
        var rules = await ListRulesAsync(db, device.Id, now, ct, e);
        await transaction.CommitAsync(ct);
        return new(true, zone.Id, rows.OrderBy(r => r.ScheduledTriggerUtc).Select(r =>
        {
            var local = TimeZoneInfo.ConvertTime(r.ScheduledTriggerUtc, zone).DateTime;
            return new ScheduleReminderDto(r.Id, r.ScheduleTiming!.Value, DateOnly.FromDateTime(local),
                TimeOnly.FromDateTime(local), r.ScheduleMessage, r.Status);
        }).ToList()) { Rules = rules };
    }

    // Runs inside the import transaction. The importer preserves the row for each (source, external UID).
    internal static async Task ReconcileAsync(AppDbContext db, int sourceId, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.CalendarReminderDeliveries.Include(d => d.ScheduleEvent)
            .ThenInclude(e => e!.CalendarSource).ThenInclude(s => s!.OwnerFamilyMember)
            .Where(d => d.ScheduleEvent!.CalendarSourceId == sourceId && d.ScheduleRuleId == null &&
                d.Status == CalendarReminderDeliveryStatus.Pending)
            .OrderBy(d => d.Id).ToListAsync(ct);
        var seen = new HashSet<(int?, int, DateTimeOffset, string?)>();
        foreach (var row in rows)
        {
            var e = row.ScheduleEvent!;
            if (!Available(e, row.ScheduleOwnerId))
            {
                row.Status = CalendarReminderDeliveryStatus.Cancelled;
                continue;
            }
            var trigger = Trigger(e, row.ScheduleTiming!.Value, row.ScheduledTriggerUtc);
            var zone = IcsCalendarParser.ResolveTimeZone(e.TimeZoneId);
            var day = DateOnly.FromDateTime(Anchor(e, zone));
            if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(trigger, zone).DateTime) > day ||
                !seen.Add((row.ScheduleEventId, row.PushSubscriptionId, trigger, row.ScheduleMessage)))
                row.Status = CalendarReminderDeliveryStatus.Cancelled;
            else if (trigger != row.ScheduledTriggerUtc && trigger <= now)
                row.Status = CalendarReminderDeliveryStatus.Expired;
            else if (trigger != row.ScheduledTriggerUtc || day != row.OccurrenceDisplayDate)
                Schedule(row, trigger, day, now);
        }
        await db.SaveChangesAsync(ct);
        await ReconcileRulesAsync(db, sourceId, now, ct);
    }
}
