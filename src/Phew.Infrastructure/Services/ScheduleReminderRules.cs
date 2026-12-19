using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using static Phew.Core.Models.CalendarReminderDeliveryStatus;
using static Phew.Core.Models.ScheduleReminderTiming;

namespace Phew.Infrastructure.Services;

public sealed partial class ScheduleReminderService
{
    // A snapshot cannot tell whether a due notification was already sent after backup.
    internal static Task ExpireRestoredAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.CalendarReminderDeliveries.Where(d => d.ScheduleEventId != null &&
            (d.Status == InProgress || d.Status == Pending && d.ScheduledTriggerUtc <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Status, Expired)
                .SetProperty(d => d.UpdatedAt, now), ct);

    private static IQueryable<ExternalCalendarEvent> Lessons(AppDbContext db, int sourceId) =>
        db.ExternalCalendarEvents.Include(e => e.CalendarSource).ThenInclude(s => s!.OwnerFamilyMember)
            .Where(e => e.CalendarSourceId == sourceId && !e.IsAllDay && !e.IsCancelled && !e.IsDeletedAtProvider);

    private static DateTime LocalStart(ExternalCalendarEvent e) =>
        Anchor(e, IcsCalendarParser.ResolveTimeZone(e.TimeZoneId));

    private static bool Matches(ScheduleReminderRule rule, ExternalCalendarEvent e) =>
        rule.SourceId == e.CalendarSourceId && Available(e, rule.OwnerId) &&
        (rule.Weekday == null || LocalStart(e).DayOfWeek == rule.Weekday) &&
        ScheduleSubject.ForRule(e.Title, e.IsAllDay)?.Code.ToUpperInvariant() == rule.Code;

    private static DateTimeOffset RuleTrigger(ScheduleReminderRule rule, ExternalCalendarEvent e)
    {
        if (rule.Timing is PreviousDayAt or TwoDaysAt)
        {
            var day = DateOnly.FromDateTime(LocalStart(e)).AddDays(rule.Timing == PreviousDayAt ? -1 : -2);
            return ToUtc(day.ToDateTime(rule.LocalTime!.Value), IcsCalendarParser.ResolveTimeZone(e.TimeZoneId));
        }
        return Trigger(e, rule.Timing, default);
    }

    private static void Configure(ScheduleReminderRule rule, ScheduleRuleRequest input)
    {
        if (input.Weekday is {} weekday && !Enum.IsDefined(weekday))
            throw new ArgumentException("Välj en veckodag.");
        if (input.Timing is not (Start or FiveMinutes or FifteenMinutes or ThirtyMinutes or OneHour or PreviousDayAt or TwoDaysAt))
            throw new ArgumentException("Välj en relativ tid.");
        rule.Weekday = input.Weekday;
        rule.Timing = input.Timing;
        rule.LocalTime = null;
        if (input.Timing is PreviousDayAt or TwoDaysAt)
        {
            if (input.LocalTime is not {} time || time.Ticks % TimeSpan.TicksPerMinute != 0)
                throw new ArgumentException("Välj ett klockslag.");
            rule.LocalTime = time;
        }
        rule.Message = string.IsNullOrWhiteSpace(input.Message) ? null : input.Message.Trim();
        if (rule.Message?.Length > CalendarReminderDelivery.MaxMessageLength)
            throw new ArgumentException("Meddelandet är för långt.");
    }

    public async Task<ScheduleRuleResult> RulesAsync(string action, ScheduleRuleRequest input, CancellationToken ct = default)
    {
        if (action is not ("list" or "preview" or "create" or "update" or "pause" or "resume" or "delete"))
            throw new ArgumentException("Okänd regelåtgärd.");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var device = await db.PushSubscriptions.SingleOrDefaultAsync(s => s.IsActive &&
            s.Endpoint == input.Endpoint && s.Auth == input.Auth, ct);
        if (device == null || string.IsNullOrWhiteSpace(input.Auth))
            throw new ArgumentException("Aktivera notiser igen på den här enheten.");
        var now = clock.GetUtcNow();
        if (action == "list") return new(await ListRulesAsync(db, device.Id, now, ct));

        ScheduleReminderRule rule;
        if (action == "create" || action == "preview" && input.RuleId == null)
        {
            var item = await Lessons(db, input.SourceId).SingleOrDefaultAsync(e => e.ExternalEventId == input.ExternalEventId, ct);
            if (item == null || !Available(item, input.OwnerId) ||
                ScheduleSubject.ForRule(item.Title, item.IsAllDay) is not {} subject ||
                input.Weekday is {} day && day != LocalStart(item).DayOfWeek)
                throw new ArgumentException("Kontrollera ämne och veckodag i schemat.");
            rule = new() { SourceId = item.CalendarSourceId, OwnerId = input.OwnerId, PushSubscriptionId = device.Id,
                Subject = subject.Name, Code = subject.Code.ToUpperInvariant(), CreatedAt = now };
            if (input.ConvertId.HasValue)
            {
                var old = await db.CalendarReminderDeliveries.SingleOrDefaultAsync(d => d.Id == input.ConvertId &&
                    d.ScheduleRuleId == null && d.Status == Pending && d.ScheduleEventId == item.Id &&
                    d.ScheduleOwnerId == input.OwnerId && d.PushSubscriptionId == device.Id, ct);
                if (old == null) throw new ArgumentException("Påminnelsen har ändrats. Öppna den igen.");
                if (action == "create") db.Remove(old);
            }
            if (action == "create") db.Add(rule);
        }
        else
        {
            rule = await db.ScheduleReminderRules.SingleOrDefaultAsync(r => r.Id == input.RuleId &&
                r.PushSubscriptionId == device.Id, ct) ?? throw new ArgumentException("Regeln finns inte på enheten.");
            if (input.ExpectedUpdate != rule.UpdatedAt)
                throw new ArgumentException("Regeln har ändrats. Öppna den igen.");
        }

        if (action is "preview" or "create" or "update") Configure(rule, input);
        if (action == "preview")
        {
            var sent = db.CalendarReminderDeliveries.Where(d => d.ScheduleRuleId == rule.Id &&
                (d.Status == Sent || d.Status == InProgress)).Select(d => d.ScheduleEventId);
            var events = await Lessons(db, rule.SourceId).AsNoTracking()
                .Where(e => e.StartUtc > now && !sent.Contains(e.Id)).ToListAsync(ct);
            return new([], events.Where(e => Matches(rule, e)).Select(e => (DateTimeOffset?)RuleTrigger(rule, e))
                .Where(at => at > now).Min());
        }

        if (action == "delete") db.Remove(rule);
        if (action is "pause" or "resume") rule.Active = action == "resume";
        if (action != "delete" && rule.Active && await db.ScheduleReminderRules.AnyAsync(r =>
            r.Id != rule.Id && r.Active && r.PushSubscriptionId == device.Id && r.SourceId == rule.SourceId &&
            r.OwnerId == rule.OwnerId && r.Code == rule.Code && r.Weekday == rule.Weekday &&
            r.Timing == rule.Timing && r.LocalTime == rule.LocalTime && r.Message == rule.Message, ct))
            throw new ArgumentException("En likadan aktiv regel finns redan.");
        rule.UpdatedAt = now > rule.UpdatedAt ? now : rule.UpdatedAt.AddTicks(1);
        await db.SaveChangesAsync(ct);
        await ReconcileRulesAsync(db, rule.SourceId, now, ct);
        var result = await ListRulesAsync(db, device.Id, now, ct);
        await transaction.CommitAsync(ct);
        return new(result);
    }

    private static async Task<List<ScheduleRuleDto>> ListRulesAsync(AppDbContext db, int deviceId,
        DateTimeOffset now, CancellationToken ct, ExternalCalendarEvent? lesson = null)
    {
        var query = from r in db.ScheduleReminderRules.AsNoTracking()
                    join owner in db.FamilyMembers on r.OwnerId equals owner.Id
                    join source in db.CalendarSources on r.SourceId equals source.Id
                    where r.PushSubscriptionId == deviceId && source.OwnerFamilyMemberId == r.OwnerId
                    orderby owner.SortOrder, r.Subject, r.Id
                    select new { Rule = r, owner.Name, source.DisplayName,
                        Next = db.CalendarReminderDeliveries.Where(d => d.ScheduleRuleId == r.Id &&
                            d.Status == Pending && d.ScheduledTriggerUtc > now && source.IsEnabled && owner.IsActive)
                            .OrderBy(d => d.ScheduledTriggerUtc).Select(d => (DateTimeOffset?)d.ScheduledTriggerUtc).FirstOrDefault() };
        if (lesson != null) query = query.Where(x => x.Rule.SourceId == lesson.CalendarSourceId);
        var rows = await query.ToListAsync(ct);
        return rows.Where(x => lesson == null || Matches(x.Rule, lesson)).Select(x =>
        {
            var r = x.Rule;
            return new ScheduleRuleDto(r.Id, r.OwnerId, x.Name, r.SourceId, x.DisplayName, r.Code, r.Subject,
                r.Weekday, r.Timing, r.LocalTime, r.Message, r.Active, r.UpdatedAt, x.Next);
        }).ToList();
    }

    // Runs inside the same SQLite transaction as the import or rule change.
    internal static async Task ReconcileRulesAsync(AppDbContext db, int sourceId, DateTimeOffset now, CancellationToken ct)
    {
        var rules = await db.ScheduleReminderRules.Where(r => r.SourceId == sourceId && r.Active).ToListAsync(ct);
        var rows = await db.CalendarReminderDeliveries.Include(d => d.ScheduleEvent)
            .Where(d => d.ScheduleRuleId != null && d.ScheduleEvent!.CalendarSourceId == sourceId).ToListAsync(ct);
        if (rows.Count == 0 && rules.Count == 0) return;
        var existing = rows.ToDictionary(d => (d.ScheduleRuleId!.Value, d.ScheduleEventId!.Value));
        var pending = rows.Where(d => d.Status == Pending).ToHashSet();
        var sentSlots = rows.Where(d => d.Status == Sent && d.ScheduleEvent!.IsDeletedAtProvider)
            .Select(d => (d.ScheduleRuleId, d.ScheduleEvent!.StartUtc)).ToHashSet();
        var events = await Lessons(db, sourceId).Where(e => e.StartUtc > now.AddSeconds(-45)).ToListAsync(ct);
        var byCode = rules.ToLookup(r => r.Code);
        foreach (var e in events)
        {
            var subject = ScheduleSubject.ForRule(e.Title, e.IsAllDay);
            if (subject == null) continue;
            foreach (var rule in byCode[subject.Code.ToUpperInvariant()])
            {
                if (!Matches(rule, e) || sentSlots.Contains((rule.Id, e.StartUtc))) continue;
                existing.TryGetValue((rule.Id, e.Id), out var row);
                if (row != null && row.Status is not (Pending or Cancelled)) continue;
                var trigger = RuleTrigger(rule, e);
                var day = DateOnly.FromDateTime(LocalStart(e));
                if (row is { Status: Pending } && row.ScheduledTriggerUtc == trigger &&
                    row.OccurrenceDisplayDate == day && row.ScheduleMessage == rule.Message && row.ScheduleTiming == rule.Timing)
                {
                    pending.Remove(row);
                    continue;
                }
                if (trigger <= now) continue;
                if (row == null)
                {
                    row = new() { ScheduleRuleId = rule.Id, ScheduleEventId = e.Id, ScheduleOwnerId = rule.OwnerId,
                        PushSubscriptionId = rule.PushSubscriptionId, OccurrenceOriginalDate = day, CreatedAt = now };
                    db.Add(row);
                }
                pending.Remove(row);
                row.Status = Pending;
                row.ScheduleTiming = rule.Timing;
                row.ScheduleMessage = rule.Message;
                Schedule(row, trigger, day, now);
            }
        }
        foreach (var row in pending) row.Status = Cancelled;
        await db.SaveChangesAsync(ct);
    }

    internal static async Task<bool> CanSendAsync(AppDbContext db, CalendarReminderDelivery row,
        ExternalCalendarEvent item, CancellationToken ct)
    {
        if (!Available(item, row.ScheduleOwnerId) || row.ScheduleTiming == null) return false;
        if (row.ScheduleRuleId is {} id)
        {
            var rule = await db.ScheduleReminderRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
            if (rule == null || !rule.Active || rule.PushSubscriptionId != row.PushSubscriptionId ||
                rule.Message != row.ScheduleMessage || !Matches(rule, item) || RuleTrigger(rule, item) != row.ScheduledTriggerUtc)
                return false;
        }
        else if (Trigger(item, row.ScheduleTiming.Value, row.ScheduledTriggerUtc) != row.ScheduledTriggerUtc) return false;

        // A stable winner even if two schedulers acquired different leases for overlapping reminders.
        return !await db.CalendarReminderDeliveries.AnyAsync(d => d.ScheduleEventId == item.Id &&
            d.PushSubscriptionId == row.PushSubscriptionId && d.ScheduledTriggerUtc == row.ScheduledTriggerUtc &&
            d.ScheduleMessage == row.ScheduleMessage && d.Id < row.Id &&
            (d.Status == Pending || d.Status == InProgress || d.Status == Sent), ct);
    }
}
