using System.Net.Http.Json;
using Microsoft.JSInterop;
using Phew.Core.Models;

namespace Phew.Client.Services;

public sealed class CalendarAndMenuClient
{
    private const string PendingEventsCacheKey = "calendar_pending_single_events";
    private const string RejectedEventsCacheKey = "calendar_rejected_single_events";
    private const string FamilyMembersCacheKey = "family_members_active";

    private readonly HttpClient _http;
    private readonly IJSRuntime _jsRuntime;
    private readonly ConnectivityService? _connectivity;
    private readonly SemaphoreSlim _flushLock = new(1, 1);

    public CalendarAndMenuClient(HttpClient http, IJSRuntime jsRuntime, ConnectivityService? connectivity = null)
    {
        _http = http;
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    public async Task<(CalendarWeekResponseDto? Data, bool FromCache)> GetCalendarWeekAsync(DateOnly weekDate, CancellationToken ct = default)
    {
        var week = CalendarWeek.FromDate(weekDate);
        var cacheKey = $"calendar_week_{week.WeekStartDate:yyyy-MM-dd}";
        try
        {
            var data = await _http.GetFromJsonAsync<CalendarWeekResponseDto>(
                $"/api/v1/calendar/week?weekDate={week.WeekStartDate:yyyy-MM-dd}", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(cacheKey, data);
                if (data.FamilyMembers.Count > 0)
                {
                    await SaveCachedAsync(FamilyMembersCacheKey, data.FamilyMembers);
                }
                var mergedOnline = await MergePendingEventsIntoWeekAsync(week, data);
                return (mergedOnline, false);
            }
        }
        catch (HttpRequestException)
        {
            _connectivity?.UpdateServerReachable(false);
        }
        catch
        {
        }

        var cached = await GetCachedAsync<CalendarWeekResponseDto>(cacheKey);
        var mergedCached = await MergePendingEventsIntoWeekAsync(week, cached);
        return (mergedCached, true);
    }

    public async Task<IReadOnlyList<CalendarOccurrenceDto>> GetPendingOccurrencesInRangeAsync(
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<FamilyMemberSummaryDto>? knownMembers = null)
    {
        var pending = await GetPendingEnvelopeAsync();
        if (pending.Count == 0)
        {
            return Array.Empty<CalendarOccurrenceDto>();
        }

        var members = knownMembers != null && knownMembers.Count > 0
            ? knownMembers
            : (await GetCachedAsync<List<FamilyMemberSummaryDto>>(FamilyMembersCacheKey) ?? new List<FamilyMemberSummaryDto>());

        return ProjectPendingOccurrences(pending, startDate, endDate, members);
    }

    private async Task<CalendarWeekResponseDto?> MergePendingEventsIntoWeekAsync(CalendarWeek week, CalendarWeekResponseDto? baseWeek)
    {
        var pending = await GetPendingEnvelopeAsync();
        _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: pending.Count);

        var members = baseWeek?.FamilyMembers != null && baseWeek.FamilyMembers.Count > 0
            ? baseWeek.FamilyMembers
            : (await GetCachedAsync<List<FamilyMemberSummaryDto>>(FamilyMembersCacheKey) ?? new List<FamilyMemberSummaryDto>());

        var pendingForWeek = ProjectPendingOccurrences(pending, week.WeekStartDate, week.WeekEndDate, members);

        if (baseWeek == null)
        {
            if (pendingForWeek.Count == 0)
            {
                return null;
            }

            return new CalendarWeekResponseDto
            {
                WeekStartDate = week.WeekStartDate,
                WeekEndDate = week.WeekEndDate,
                Occurrences = pendingForWeek,
                FamilyMembers = members.ToList()
            };
        }

        if (pendingForWeek.Count == 0)
        {
            return baseWeek;
        }

        var combined = new List<CalendarOccurrenceDto>(baseWeek.Occurrences.Count + pendingForWeek.Count);
        combined.AddRange(baseWeek.Occurrences);
        combined.AddRange(pendingForWeek);

        return new CalendarWeekResponseDto
        {
            WeekStartDate = baseWeek.WeekStartDate,
            WeekEndDate = baseWeek.WeekEndDate,
            Occurrences = combined,
            FamilyMembers = baseWeek.FamilyMembers.Count > 0 ? baseWeek.FamilyMembers : members.ToList()
        };
    }

    private static List<CalendarOccurrenceDto> ProjectPendingOccurrences(
        IReadOnlyList<PendingOfflineCalendarEvent> pending,
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<FamilyMemberSummaryDto> members)
    {
        var result = new List<CalendarOccurrenceDto>();
        if (pending.Count == 0) return result;

        var memberLookup = members.ToDictionary(m => m.Id, m => m.Name);
        for (var i = 0; i < pending.Count; i++)
        {
            var entry = pending[i];
            if (entry.Input == null) continue;
            var date = entry.Input.StartDate;
            if (date < startDate || date > endDate) continue;

            var participantIds = entry.Input.ParticipantMemberIds?
                .Where(id => id > 0)
                .Distinct()
                .ToList() ?? new List<int>();

            var memberNames = new List<string>();
            foreach (var id in participantIds)
            {
                if (memberLookup.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name))
                {
                    memberNames.Add(name);
                }
            }
            if (memberNames.Count == 0 && entry.Input.FamilyMembers != null)
            {
                memberNames.AddRange(entry.Input.FamilyMembers.Where(n => !string.IsNullOrWhiteSpace(n)));
            }

            result.Add(new CalendarOccurrenceDto
            {
                CalendarEventId = -(i + 1),
                Title = (entry.Input.Title ?? string.Empty).Trim(),
                Date = date,
                OriginalDate = date,
                IsAllDay = entry.Input.IsAllDay,
                StartTime = entry.Input.IsAllDay ? null : entry.Input.StartTime,
                EndTime = entry.Input.IsAllDay ? null : entry.Input.EndTime,
                Location = string.IsNullOrWhiteSpace(entry.Input.Location) ? null : entry.Input.Location.Trim(),
                Notes = string.IsNullOrWhiteSpace(entry.Input.Notes) ? null : entry.Input.Notes.Trim(),
                FamilyMembers = memberNames,
                ParticipantMemberIds = participantIds,
                ReminderMinutesBefore = entry.Input.ReminderMinutesBefore,
                IsRecurring = false,
                IsException = false
            });
        }

        return result;
    }

    public async Task<CalendarEventDetailDto?> GetEventByIdAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"/api/v1/calendar/events/{id}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CalendarEventDetailDto>(ct);
    }

    public async Task CreateEventAsync(CalendarEventInput input, CancellationToken ct = default)
    {
        await CreateEventAsync(input, idempotencyKey: null, ct);
    }

    private async Task<HttpResponseMessage> SendCreateEventAsync(CalendarEventInput input, string? idempotencyKey, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/calendar/events")
        {
            Content = JsonContent.Create(input)
        };
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            req.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        }
        return await _http.SendAsync(req, ct);
    }

    public async Task CreateEventAsync(CalendarEventInput input, string? idempotencyKey, CancellationToken ct = default)
    {
        using var resp = await SendCreateEventAsync(input, idempotencyKey, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task UpdateEventAsync(int id, CalendarEventInput input, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/calendar/events/{id}", input, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task DeleteEventAsync(int id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/calendar/events/{id}", ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task UpdateSingleOccurrenceAsync(int id, DateOnly originalDate, CalendarOccurrenceOverrideInput input, CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/calendar/events/{id}/occurrence?originalDate={originalDate:yyyy-MM-dd}", input, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task DeleteSingleOccurrenceAsync(int id, DateOnly originalDate, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/calendar/events/{id}/occurrence?originalDate={originalDate:yyyy-MM-dd}", ct);
        resp.EnsureSuccessStatusCode();
    }

    public sealed class RejectedOfflineCalendarEvent
    {
        public string OpId { get; set; } = string.Empty;
        public CalendarEventInput Input { get; set; } = new();
        public int StatusCode { get; set; }
        public string Reason { get; set; } = string.Empty;
        public DateTimeOffset RejectedAt { get; set; }
    }

    private sealed class PendingOfflineCalendarEvent
    {
        public string OpId { get; set; } = string.Empty;
        public CalendarEventInput Input { get; set; } = new();
    }

    public async Task<List<RejectedOfflineCalendarEvent>> GetRejectedSingleEventsAsync()
    {
        return await GetCachedAsync<List<RejectedOfflineCalendarEvent>>(RejectedEventsCacheKey) ?? new();
    }

    public async Task DismissRejectedSingleEventAsync(string opId)
    {
        var rejected = await GetRejectedSingleEventsAsync();
        rejected.RemoveAll(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
        await SaveCachedAsync(RejectedEventsCacheKey, rejected);
    }

    public async Task<int> RetryRejectedSingleEventAsync(string opId, CancellationToken ct = default)
    {
        var rejected = await GetRejectedSingleEventsAsync();
        var target = rejected.FirstOrDefault(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
        if (target == null) return 0;

        rejected.RemoveAll(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
        await SaveCachedAsync(RejectedEventsCacheKey, rejected);

        var pending = await GetPendingEnvelopeAsync();
        pending.Add(new PendingOfflineCalendarEvent
        {
            OpId = $"cal_op_{Guid.NewGuid():N}",
            Input = target.Input
        });
        await SaveCachedAsync(PendingEventsCacheKey, pending);

        return await FlushPendingSingleEventsAsync(ct);
    }

    public async Task<List<CalendarEventInput>> GetPendingSingleEventsAsync()
    {
        var envelope = await GetCachedAsync<List<PendingOfflineCalendarEvent>>(PendingEventsCacheKey);
        if (envelope != null && envelope.Any(e => e.Input != null && !string.IsNullOrWhiteSpace(e.OpId)))
        {
            return envelope.Select(e => e.Input).ToList();
        }
        return await GetCachedAsync<List<CalendarEventInput>>(PendingEventsCacheKey) ?? new();
    }

    public async Task QueueOfflineSingleEventAsync(CalendarEventInput input)
    {
        var list = await GetPendingEnvelopeAsync();
        list.Add(new PendingOfflineCalendarEvent
        {
            OpId = $"cal_op_{Guid.NewGuid():N}",
            Input = input
        });
        await SaveCachedAsync(PendingEventsCacheKey, list);
        _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: list.Count);
    }

    public async Task<int> FlushPendingSingleEventsAsync(CancellationToken ct = default)
    {
        await _flushLock.WaitAsync(ct);
        try
        {
            var list = await GetPendingEnvelopeAsync();
            if (list.Count == 0)
            {
                _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: 0);
                return 0;
            }

            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: true, pendingCount: list.Count);

            var remaining = new List<PendingOfflineCalendarEvent>();
            var newlyRejected = new List<RejectedOfflineCalendarEvent>();
            int flushed = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                try
                {
                    using var resp = await SendCreateEventAsync(entry.Input, entry.OpId, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        _connectivity?.UpdateServerReachable(true);
                        _connectivity?.RecordSuccessfulSync();
                        flushed++;
                    }
                    else if ((int)resp.StatusCode >= 400 && (int)resp.StatusCode < 500 && (int)resp.StatusCode != 429)
                    {
                        // Preserve rejected payload for user recovery without blocking subsequent queued events
                        var reason = await ExtractErrorMessageAsync(resp, $"Händelsen avvisades av servern (HTTP {(int)resp.StatusCode}).", ct);
                        newlyRejected.Add(new RejectedOfflineCalendarEvent
                        {
                            OpId = entry.OpId,
                            Input = entry.Input,
                            StatusCode = (int)resp.StatusCode,
                            Reason = reason,
                            RejectedAt = DateTimeOffset.UtcNow
                        });
                    }
                    else
                    {
                        remaining.AddRange(list.Skip(i));
                        break;
                    }
                }
                catch (HttpRequestException)
                {
                    _connectivity?.UpdateServerReachable(false);
                    remaining.AddRange(list.Skip(i));
                    break;
                }
                catch
                {
                    remaining.AddRange(list.Skip(i));
                    break;
                }
            }

            await SaveCachedAsync(PendingEventsCacheKey, remaining);
            if (newlyRejected.Count > 0)
            {
                var existingRejected = await GetRejectedSingleEventsAsync();
                foreach (var item in newlyRejected)
                {
                    if (!existingRejected.Any(e => string.Equals(e.OpId, item.OpId, StringComparison.Ordinal)))
                    {
                        existingRejected.Add(item);
                    }
                }
                await SaveCachedAsync(RejectedEventsCacheKey, existingRejected);
            }

            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: remaining.Count);
            return flushed;
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private static async Task<string> ExtractErrorMessageAsync(HttpResponseMessage resp, string fallback, CancellationToken ct)
    {
        try
        {
            var payload = await resp.Content.ReadFromJsonAsync<ApiErrorPayload>(ct);
            if (!string.IsNullOrWhiteSpace(payload?.Error)) return payload.Error.Trim();
            if (!string.IsNullOrWhiteSpace(payload?.Message)) return payload.Message.Trim();
        }
        catch { }
        return fallback;
    }

    private sealed class ApiErrorPayload
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
    }

    private async Task<List<PendingOfflineCalendarEvent>> GetPendingEnvelopeAsync()
    {
        var envelope = await GetCachedAsync<List<PendingOfflineCalendarEvent>>(PendingEventsCacheKey);
        if (envelope != null && envelope.All(e => !string.IsNullOrWhiteSpace(e.OpId) && e.Input != null))
        {
            return envelope;
        }

        var legacy = await GetCachedAsync<List<CalendarEventInput>>(PendingEventsCacheKey);
        if (legacy == null || legacy.Count == 0) return new();

        return legacy.Select(item => new PendingOfflineCalendarEvent
        {
            OpId = $"cal_op_{Guid.NewGuid():N}",
            Input = item
        }).ToList();
    }

    public async Task<(WeeklyMenuDto? Data, bool FromCache)> GetWeeklyMenuAsync(DateOnly weekDate, CancellationToken ct = default)
    {
        var week = CalendarWeek.FromDate(weekDate);
        var cacheKey = $"weekly_menu_{week.WeekStartDate:yyyy-MM-dd}";
        try
        {
            var data = await _http.GetFromJsonAsync<WeeklyMenuDto>(
                $"/api/v1/weekly-menu/week?weekDate={week.WeekStartDate:yyyy-MM-dd}", ct);
            if (data != null)
            {
                _connectivity?.UpdateServerReachable(true);
                _connectivity?.RecordSuccessfulSync();
                await SaveCachedAsync(cacheKey, data);
                return (data, false);
            }
        }
        catch
        {
        }

        var cached = await GetCachedAsync<WeeklyMenuDto>(cacheKey);
        return (cached, true);
    }

    public async Task<WeeklyMenuDto?> SaveWeeklyMenuAsync(SaveWeeklyMenuRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/weekly-menu/save", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<WeeklyMenuDto>(ct);
    }

    public async Task<WeeklyMenuDto?> ClearWeeklyMenuAsync(DateOnly weekDate, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/weekly-menu/clear?weekDate={weekDate:yyyy-MM-dd}", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<WeeklyMenuDto>(ct);
    }

    public async Task<WeeklyMenuDto?> GenerateWeeklyMenuAsync(GenerateWeeklyMenuRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/weekly-menu/generate", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<WeeklyMenuDto>(ct);
    }

    public async Task<WeeklyMenuDto?> RerollWeeklyMenuDayAsync(RerollWeeklyMenuDayRequest request, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/weekly-menu/reroll-day", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<WeeklyMenuDto>(ct);
    }

    public async Task<List<string>> GetKnownIngredientsAsync(CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<string>>("/api/v1/weekly-menu/known-ingredients", ct) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private Task<T?> GetCachedAsync<T>(string key) =>
        Tier2SnapshotHelper.GetSnapshotAsync<T>(_jsRuntime, key);

    private Task SaveCachedAsync<T>(string key, T data) =>
        Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, key, data);
}
