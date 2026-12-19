using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Phew.Core.Models;
using Phew.Core.Services;
using static Phew.Client.Components.Calendar.CalendarDisplayHelper;
using static Phew.Client.Components.Calendar.CalendarPushSettingsCard;
using static Phew.Core.Models.ScheduleReminderTiming;

namespace Phew.Client.Components.Schedule;

public partial class ScheduleReminders
{
    [Parameter] public ScheduleItemDto? Item { get; set; }
    [Parameter] public EventCallback Changed { get; set; }
    private ScheduleReminderList list = new(false, "", []);
    private ScheduleRuleDto? rule;
    private PushEnvironmentState? device;
    private ScheduleSubject? subject;
    private bool busy, editing, previewing;
    private long? id;
    private ScheduleReminderTiming? timing;
    private DateOnly? date;
    private TimeOnly? time;
    private string? message, warning, error, preview;
    private int previewVersion;
    private enum Scope { Single, Day, All }
    private Scope scope;
    private DayOfWeek weekday;
    private bool Recurring => scope != Scope.Single;
    private string? Subject => rule?.Subject ?? subject?.Name;
    private static string Day(DayOfWeek day) => CalendarWeek.GetSwedishDayName(((int)day + 6) % 7).ToLowerInvariant() + "ar";
    private static string Applies(ScheduleRuleDto r) => $"Alla lektioner i {r.Subject}" +
        (r.Weekday is {} day ? $" på {Day(day)}" : "");

    private static string When(ScheduleRuleDto r) => r.Timing switch
    {
        Start => "Vid lektionsstart",
        FiveMinutes => "5 minuter innan",
        FifteenMinutes => "15 minuter innan",
        ThirtyMinutes => "30 minuter innan",
        OneHour => "1 timme innan",
        PreviousDayAt => $"Dagen innan kl. {r.LocalTime:HH:mm}",
        _ => $"Två dagar innan kl. {r.LocalTime:HH:mm}"
    };

    private static string Next(DateTimeOffset? instant)
    {
        if (instant == null) return "Väntar på kommande lektioner";
        var local = TimeZoneInfo.ConvertTime(instant.Value, SwedishLocalDateProvider.GetSwedishTimeZone());
        var day = DateOnly.FromDateTime(local.DateTime);
        return $"{CalendarWeek.GetSwedishDayName(day)} {FormatShortDateSwedish(day)} kl. {local:HH:mm}";
    }

    protected override Task OnInitializedAsync()
    {
        if (Item != null) subject = ScheduleSubject.ForRule(Item.Title, Item.IsAllDay);
        return RunAsync("list");
    }

    private async Task EditAsync(ScheduleReminderDto? row = null, ScheduleRuleDto? existing = null)
    {
        editing = true;
        error = null;
        id = row?.Id;
        rule = existing;
        weekday = existing?.Weekday ?? Item?.Date.DayOfWeek ?? DayOfWeek.Monday;
        scope = existing?.Weekday != null ? Scope.Day : existing != null || row == null && subject != null ? Scope.All : Scope.Single;
        timing = existing?.Timing ?? row?.Timing ?? (Recurring ? PreviousDayAt : null);
        date = row?.Date;
        time = row?.Time ?? existing?.LocalTime ?? new TimeOnly(18, 0);
        message = existing?.Message ?? row?.Message;
        await PreviewAsync();
    }

    private async Task SetScopeAsync(Scope next)
    {
        if (Recurring != (next != Scope.Single))
        {
            if (next == Scope.Single)
            {
                var old = list.Items.SingleOrDefault(x => x.Id == id);
                timing = old?.Timing;
                time = old?.Time;
            }
            else
            {
                timing = timing is Start or FiveMinutes or FifteenMinutes or ThirtyMinutes or OneHour ? timing : PreviousDayAt;
                time = new(18, 0);
            }
        }
        scope = next;
        await PreviewAsync();
    }

    private ScheduleRuleRequest Request(ScheduleRuleDto? target) =>
        new(device!.Endpoint!, device.Auth!, target?.Id, Item?.CalendarSourceId ?? 0, Item?.OwnerFamilyMemberId ?? 0,
            Item?.ExternalEventId, id, scope == Scope.Day ? weekday : null, timing ?? Start, time, message, target?.UpdatedAt);

    private async Task PreviewAsync()
    {
        var version = ++previewVersion;
        error = preview = null;
        previewing = false;
        if (!Recurring || timing == null || timing is PreviousDayAt or TwoDaysAt && !time.HasValue) return;
        previewing = true;
        try
        {
            var result = await Api.ScheduleRulesAsync("preview", Request(rule));
            if (version == previewVersion) preview = Next(result.PreviewUtc);
        }
        catch (Exception ex)
        {
            if (version == previewVersion) error = ex is ArgumentException ? ex.Message : "Kunde inte beräkna nästa påminnelse.";
        }
        finally { if (version == previewVersion) previewing = false; }
    }

    private void Cancel()
    {
        ++previewVersion;
        previewing = editing = false;
        rule = null;
        id = null;
        error = null;
    }

    private Task Save() => Recurring ? RuleActionAsync(rule == null ? "create" : "update", rule)
        : RunAsync(id.HasValue ? "update" : "create", id);

    private async Task RuleActionAsync(string action, ScheduleRuleDto? target)
    {
        if (busy) return;
        busy = true;
        error = null;
        try
        {
            if (action == "delete" && !await JS.InvokeAsync<bool>("confirm",
                $"Vill du ta bort påminnelsen för {Applies(target!).ToLowerInvariant()}? Det gäller alla framtida matchande lektioner.")) return;
            var result = await Api.ScheduleRulesAsync(action, Request(target));
            Cancel();
            if (Item == null) list = list with { Rules = result.Rules };
            else
            {
                await Changed.InvokeAsync();
                await LoadItemAsync("list", null);
            }
        }
        catch (ArgumentException ex) { error = ex.Message; }
        catch (Exception) { error = "Kunde inte bekräfta ändringen. Öppna påminnelserna igen."; }
        finally { busy = false; }
    }

    private async Task LoadItemAsync(string action, long? target)
    {
        list = await Api.ScheduleRemindersAsync(action, target, new(Item!.CalendarSourceId,
            Item.ExternalEventId, Item.OwnerFamilyMemberId ?? 0, device!.Endpoint!, device.Auth!, timing, date, time, message));
        if (!list.Active) warning = "Pushprenumerationen är inte aktiv. Aktivera notiser igen.";
    }

    private async Task RunAsync(string action, long? target = null)
    {
        if (busy) return;
        busy = true;
        error = null;
        try
        {
            if (Item?.IsCancelled == true)
            {
                warning = "Inställd schemapost.";
                return;
            }
            device = await JS.InvokeAsync<PushEnvironmentState?>("phewPush.getEnvironmentState", true);
            warning = device switch
            {
                { IsIos: true, IsStandalone: false } => "Lägg till PHEW! på hemskärmen och öppna appen därifrån för att få notiser.",
                null or { IsSupported: false } => "Pushnotiser är inte tillgängliga i den här webbläsaren.",
                { Permission: "denied" } => "Notiser är blockerade. Tillåt dem i enhetens eller webbläsarens inställningar.",
                { Permission: not "granted" } => "Tillåt notiser på den här enheten först.",
                { Preference: "false" } => "Notiser är avstängda på den här enheten.",
                _ when string.IsNullOrEmpty(device.Endpoint) || string.IsNullOrEmpty(device.Auth) => "Aktivera pushnotiser på den här enheten.",
                _ => null
            };
            if (warning != null) return;
            if (Item == null)
                list = list with { Rules = (await Api.ScheduleRulesAsync("list", Request(null))).Rules };
            else await LoadItemAsync(action, target);
            if (action != "list") await Changed.InvokeAsync();
            Cancel();
        }
        catch (ArgumentException ex) { error = ex.Message; }
        catch (Exception) { error = "Kunde inte bekräfta påminnelserna. Kontrollera anslutningen och öppna schemaposten igen."; }
        finally { busy = false; }
    }

    private static string Status(CalendarReminderDeliveryStatus status) => status switch
    {
        CalendarReminderDeliveryStatus.Pending => "Aktiv på den här enheten",
        CalendarReminderDeliveryStatus.InProgress => "Skickas",
        CalendarReminderDeliveryStatus.Sent => "Skickad",
        CalendarReminderDeliveryStatus.Cancelled => "Avbruten",
        CalendarReminderDeliveryStatus.Expired => "Tiden passerade",
        _ => "Leverans misslyckades"
    };
}
