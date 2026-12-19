using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Phew.Client.Components.Schedule;
using Phew.Client.Services;
using Phew.Core.Models;
using Phew.Core.Services;
using static Phew.Client.Components.Calendar.CalendarPushSettingsCard;

namespace Phew.Client.Pages;

public partial class FamilyPage
{
    [Parameter] public int? MemberId { get; set; }
    private CancellationTokenSource? request;
    private DateOnly today;
    private Dictionary<int, FamilyMemberSummaryDto>? members;
    private FamilyMemberSummaryDto? member;
    private List<CalendarOccurrenceDto> activities = [];
    private List<CalendarOccurrenceDto> calendarAlerts = [];
    private List<ScheduleLesson> lessons = [];
    private List<UpcomingScheduleReminder> reminders = [];
    private readonly List<string> errors = [];
    private bool loading, hasSchool, disposed;

    private static string Initial(FamilyMemberSummaryDto person) =>
        System.Globalization.StringInfo.GetNextTextElement(person.Name.Trim()).ToUpperInvariant();

    protected override void OnInitialized()
    {
        Clock.OnDateChanged += DateChanged;
        Events.OnModuleChanged += ModuleChanged;
        Events.OnReconnected += Reload;
    }

    protected override Task OnParametersSetAsync()
    {
        members = null;
        member = null;
        reminders = [];
        return LoadAsync();
    }

    private void DateChanged(DateOnly date) => Reload();
    private void ModuleChanged(string module, long version)
    {
        if (module is "family" or "calendar" or "schedule") Reload();
    }

    private void Reload() => _ = InvokeAsync(async () =>
    {
        if (disposed) return;
        await LoadAsync();
        StateHasChanged();
    });

    private static async Task<T?> ReadAsync<T>(Task<T> task) where T : class?
    {
        try { return await task; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or JSException) { return null; }
    }

    private async Task LoadAsync()
    {
        request?.Cancel();
        request?.Dispose();
        request = new();
        var ct = request.Token;
        loading = true;
        errors.Clear();
        var start = Clock.CurrentDate;
        var end = MemberId.HasValue ? start.AddDays(6) : start;
        var filter = MemberId is int id ? CalendarFilterCriteria.MyAndSharedEvents(id) : CalendarFilterCriteria.All();
        // The last day's reminders can point to an event one day beyond the visible week.
        var calendarEnd = MemberId.HasValue ? end.AddDays(1) : end;
        var calendarTask = ReadAsync(Api.GetCalendarTimelineAsync(start, calendarEnd, filter, ct));
        var schoolTask = ReadAsync(Api.GetScheduleRangeAsync(start, end, MemberId, ct: ct));
        var calendar = await calendarTask;
        var school = await schoolTask;
        if (ct.IsCancellationRequested) return;
        var people = calendar?.FamilyMembers ?? school?.FamilyMembers ?? await ReadAsync(Admin.GetFamilyMembersAsync(false, ct));
        if (ct.IsCancellationRequested) return;
        today = start;
        if (calendar == null) errors.Add("kalendern");
        if (school == null) errors.Add("schemat");
        if (people == null) errors.Add("profilerna");
        members = people?.Where(m => m.IsActive).OrderBy(m => m.SortOrder).ThenBy(m => m.Name).ToDictionary(m => m.Id);
        member = MemberId.HasValue ? members?.GetValueOrDefault(MemberId.Value) : null;
        var names = members?.ToDictionary(m => m.Key, m => m.Value.Name) ?? [];
        var sources = calendar?.Sources.ToDictionary(s => s.Id) ?? [];
        var occurrences = CalendarFilterEngine.Filter(calendar?.Items ?? [], filter)
            .Select(i => CalendarAndMenuClient.MapTimelineItemToOccurrence(i, names, sources))
            .DistinctBy(o => (o.CalendarEventId, o.OriginalDate))
            .OrderBy(o => o.Date).ThenBy(o => o.StartTime).ToList();
        activities = occurrences.Where(o => o.Date <= end).ToList();
        calendarAlerts = occurrences.Where(o => o.ReminderMinutesBefore.HasValue).ToList();
        lessons = (school?.Items ?? []).Where(i => i.OwnerFamilyMemberId is int owner && names.ContainsKey(owner)
                && (!MemberId.HasValue || owner == MemberId))
            .OrderBy(i => i.Date).ThenBy(i => i.StartTime).Select(ScheduleLesson.From).ToList();
        hasSchool = lessons.Count > 0 || school?.Sources.Any(s => s.IsEnabled && s.OwnerFamilyMemberId == MemberId) == true;
        reminders = [];
        loading = false;
        if (member != null)
        {
            StateHasChanged();
            await RefreshRemindersAsync();
        }
    }

    private async Task RefreshRemindersAsync()
    {
        if (member == null || request == null || disposed) return;
        var ct = request.Token;
        var owner = member.Id;
        const string label = "schemapåminnelser";
        errors.Remove(label);
        try
        {
            var env = await JS.InvokeAsync<PushEnvironmentState?>("phewPush.getEnvironmentState", ct, true);
            if (ct.IsCancellationRequested) return;
            if (env is not { IsSupported: true, Permission: "granted", Preference: not "false",
                Endpoint: { Length: > 0 }, Auth: { Length: > 0 } })
            {
                reminders = [];
                return;
            }
            var result = await ReadAsync(Api.GetUpcomingRemindersAsync(new(owner, env.Endpoint, env.Auth), ct));
            if (ct.IsCancellationRequested) return;
            reminders = result ?? [];
            if (result == null) errors.Add(label);
        }
        catch (JSException) { if (!ct.IsCancellationRequested) errors.Add(label); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        disposed = true;
        Clock.OnDateChanged -= DateChanged;
        Events.OnModuleChanged -= ModuleChanged;
        Events.OnReconnected -= Reload;
        request?.Cancel();
        request?.Dispose();
    }
}
