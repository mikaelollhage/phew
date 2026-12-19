using System.Net.Http.Json;
using Microsoft.JSInterop;
using Phew.Core.Models;
using Phew.Core.Services;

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
    private readonly SemaphoreSlim _pendingStoreLock = new(1, 1);

    public static string CreateOperationId() => $"cal_op_{Guid.NewGuid():N}";

    public CalendarAndMenuClient(HttpClient http, IJSRuntime jsRuntime, ConnectivityService? connectivity = null)
    {
        _http = http;
        _jsRuntime = jsRuntime;
        _connectivity = connectivity;
    }

    public async Task<List<UpcomingScheduleReminder>> GetUpcomingRemindersAsync(UpcomingScheduleRequest request, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("/api/v1/calendar/schedules/upcoming-reminders", request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<UpcomingScheduleReminder>>(ct) ?? [];
    }

    public async Task<ScheduleRuleResult> ScheduleRulesAsync(string action, ScheduleRuleRequest request,
        CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync($"/api/v1/calendar/schedules/rules/{action}", request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new ArgumentException(await response.Content.ReadFromJsonAsync<string>(ct));
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ScheduleRuleResult>(ct) ?? throw new HttpRequestException();
    }

    public async Task<ScheduleReminderList> ScheduleRemindersAsync(string action, long? id, ScheduleReminderRequest request)
    {
        var url = $"/api/v1/calendar/schedules/reminders/{action}" + (id.HasValue ? $"?id={id}" : "");
        using var response = await _http.PostAsJsonAsync(url, request);
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new ArgumentException(await response.Content.ReadFromJsonAsync<string>());
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ScheduleReminderList>() ?? throw new HttpRequestException();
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

    public Task<CalendarWeekResponseDto?> GetCachedCalendarWeekAsync(DateOnly weekDate)
    {
        var week = CalendarWeek.FromDate(weekDate);
        var cacheKey = $"calendar_week_{week.WeekStartDate:yyyy-MM-dd}";
        return GetCachedAsync<CalendarWeekResponseDto>(cacheKey);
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
        var rejected = await GetRejectedSingleEventsAsync();
        _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: pending.Count, unresolvedConflictCount: rejected.Count);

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
                IsException = false,
                PendingOpId = entry.OpId,
                CanMutateLocally = entry.EverSubmitted == false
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
        public bool? EverSubmitted { get; set; }
    }

    public async Task<List<RejectedOfflineCalendarEvent>> GetRejectedSingleEventsAsync()
    {
        return await GetCachedAsync<List<RejectedOfflineCalendarEvent>>(RejectedEventsCacheKey) ?? new();
    }

    public Task DismissRejectedSingleEventAsync(string opId) =>
        WithPendingLockAsync(async () =>
        {
            var rejected = await GetRejectedSingleEventsAsync();
            rejected.RemoveAll(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
            await SaveCachedStrictAsync(RejectedEventsCacheKey, rejected);
            var pending = await GetPendingEnvelopeUnlockedAsync();
            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: pending.Count, unresolvedConflictCount: rejected.Count);
        });

    public async Task<int> RetryRejectedSingleEventAsync(string opId, CancellationToken ct = default)
    {
        var moved = await WithPendingLockAsync(async () =>
        {
            var rejected = await GetRejectedSingleEventsAsync();
            var target = rejected.FirstOrDefault(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
            if (target == null) return false;

            rejected.RemoveAll(r => string.Equals(r.OpId, opId, StringComparison.Ordinal));
            await SaveCachedStrictAsync(RejectedEventsCacheKey, rejected);

            var pending = await GetPendingEnvelopeUnlockedAsync();
            pending.Add(new PendingOfflineCalendarEvent
            {
                OpId = CreateOperationId(),
                Input = target.Input,
                EverSubmitted = false
            });
            await SaveCachedStrictAsync(PendingEventsCacheKey, pending);
            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: pending.Count);
            return true;
        }, ct);

        return moved ? await FlushPendingSingleEventsAsync(ct) : 0;
    }

    public async Task<List<CalendarEventInput>> GetPendingSingleEventsAsync()
    {
        var envelope = await GetPendingEnvelopeAsync();
        return envelope.Select(e => e.Input).ToList();
    }

    public Task<(CalendarEventInput? Input, bool CanMutateLocally)> GetPendingEventForEditAsync(string opId)
    {
        if (string.IsNullOrWhiteSpace(opId))
            return Task.FromResult<(CalendarEventInput?, bool)>((null, false));

        return WithPendingLockAsync(async () =>
        {
            var list = await GetPendingEnvelopeUnlockedAsync();
            var entry = list.FirstOrDefault(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
            return entry?.Input == null
                ? ((CalendarEventInput?)null, false)
                : (entry.Input, entry.EverSubmitted == false);
        });
    }

    public Task QueueOfflineSingleEventAsync(CalendarEventInput input, string? existingOpId = null, bool everSubmitted = false) =>
        WithPendingLockAsync(async () =>
        {
            var list = await GetPendingEnvelopeUnlockedAsync();
            list.Add(new PendingOfflineCalendarEvent
            {
                OpId = string.IsNullOrWhiteSpace(existingOpId) ? CreateOperationId() : existingOpId.Trim(),
                Input = input,
                EverSubmitted = everSubmitted
            });
            await SaveCachedStrictAsync(PendingEventsCacheKey, list);
            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: list.Count);
        });

    public Task<bool> UpdatePendingSingleEventAsync(string opId, CalendarEventInput updatedInput)
    {
        if (string.IsNullOrWhiteSpace(opId)) return Task.FromResult(false);
        return WithPendingLockAsync(async () =>
        {
            var list = await GetPendingEnvelopeUnlockedAsync();
            var entry = list.FirstOrDefault(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
            if (entry == null || entry.EverSubmitted != false) return false;

            entry.OpId = CreateOperationId();
            entry.Input = updatedInput;
            entry.EverSubmitted = false;
            await SaveCachedStrictAsync(PendingEventsCacheKey, list);
            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: list.Count);
            return true;
        });
    }

    public Task<bool> DeletePendingSingleEventAsync(string opId)
    {
        if (string.IsNullOrWhiteSpace(opId)) return Task.FromResult(false);
        return WithPendingLockAsync(async () =>
        {
            var list = await GetPendingEnvelopeUnlockedAsync();
            var entry = list.FirstOrDefault(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
            if (entry == null || entry.EverSubmitted != false) return false;

            list.Remove(entry);
            await SaveCachedStrictAsync(PendingEventsCacheKey, list);
            _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: list.Count);
            return true;
        });
    }

    public async Task<int> FlushPendingSingleEventsAsync(CancellationToken ct = default)
    {
        await _flushLock.WaitAsync(ct);
        try
        {
            var opIdsToFlush = await WithPendingLockAsync(async () =>
            {
                var initialList = await GetPendingEnvelopeUnlockedAsync();
                if (initialList.Count == 0)
                {
                    _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: 0);
                    return new List<string>();
                }
                _connectivity?.UpdateModuleSyncState("calendar", isSyncing: true, pendingCount: initialList.Count);
                return initialList.Select(e => e.OpId).ToList();
            }, ct);

            if (opIdsToFlush.Count == 0) return 0;

            int flushed = 0;
            foreach (var opId in opIdsToFlush)
            {
                // 1. Durably mark EverSubmitted = true BEFORE dispatching HTTP POST
                var inputToSend = await WithPendingLockAsync(async () =>
                {
                    var currentList = await GetPendingEnvelopeUnlockedAsync();
                    var entry = currentList.FirstOrDefault(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
                    if (entry == null) return null;
                    if (entry.EverSubmitted != true)
                    {
                        entry.EverSubmitted = true;
                        await SaveCachedStrictAsync(PendingEventsCacheKey, currentList);
                    }
                    return entry.Input;
                }, ct);

                if (inputToSend == null) continue;

                // 2. Dispatch HTTP POST outside _pendingStoreLock so local adds/edits/deletes are not blocked
                try
                {
                    using var resp = await SendCreateEventAsync(inputToSend, opId, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        _connectivity?.UpdateServerReachable(true);
                        _connectivity?.RecordSuccessfulSync();
                        flushed++;

                        await WithPendingLockAsync(async () =>
                        {
                            var currentList = await GetPendingEnvelopeUnlockedAsync();
                            currentList.RemoveAll(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
                            await SaveCachedStrictAsync(PendingEventsCacheKey, currentList);
                        }, ct);
                    }
                    else if ((int)resp.StatusCode >= 400 && (int)resp.StatusCode < 500 && (int)resp.StatusCode != 429)
                    {
                        // Preserve rejected payload for user recovery without blocking subsequent queued events
                        var reason = await ExtractErrorMessageAsync(resp, $"Händelsen avvisades av servern (HTTP {(int)resp.StatusCode}).", ct);
                        var rejectedItem = new RejectedOfflineCalendarEvent
                        {
                            OpId = opId,
                            Input = inputToSend,
                            StatusCode = (int)resp.StatusCode,
                            Reason = reason,
                            RejectedAt = DateTimeOffset.UtcNow
                        };

                        await WithPendingLockAsync(async () =>
                        {
                            var currentList = await GetPendingEnvelopeUnlockedAsync();
                            currentList.RemoveAll(e => string.Equals(e.OpId, opId, StringComparison.Ordinal));
                            await SaveCachedStrictAsync(PendingEventsCacheKey, currentList);

                            var existingRejected = await GetRejectedSingleEventsAsync();
                            if (!existingRejected.Any(e => string.Equals(e.OpId, rejectedItem.OpId, StringComparison.Ordinal)))
                            {
                                existingRejected.Add(rejectedItem);
                                await SaveCachedStrictAsync(RejectedEventsCacheKey, existingRejected);
                            }
                        }, ct);
                    }
                    else
                    {
                        break;
                    }
                }
                catch (HttpRequestException)
                {
                    _connectivity?.UpdateServerReachable(false);
                    break;
                }
                catch
                {
                    break;
                }
            }

            await WithPendingLockAsync(async () =>
            {
                var finalList = await GetPendingEnvelopeUnlockedAsync();
                var rejectedList = await GetRejectedSingleEventsAsync();
                _connectivity?.UpdateModuleSyncState(
                    "calendar",
                    isSyncing: false,
                    pendingCount: finalList.Count,
                    unresolvedConflictCount: rejectedList.Count);
            }, ct);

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

    private async Task WithPendingLockAsync(Func<Task> action, CancellationToken ct = default)
    {
        await _pendingStoreLock.WaitAsync(ct);
        try
        {
            await action();
        }
        finally
        {
            _pendingStoreLock.Release();
        }
    }

    private async Task<T> WithPendingLockAsync<T>(Func<Task<T>> action, CancellationToken ct = default)
    {
        await _pendingStoreLock.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            _pendingStoreLock.Release();
        }
    }

    private Task<List<PendingOfflineCalendarEvent>> GetPendingEnvelopeAsync() =>
        WithPendingLockAsync(GetPendingEnvelopeUnlockedAsync);

    private async Task<List<PendingOfflineCalendarEvent>> GetPendingEnvelopeUnlockedAsync()
    {
        var envelope = await GetCachedAsync<List<PendingOfflineCalendarEvent>>(PendingEventsCacheKey);
        if (envelope != null && envelope.All(e => !string.IsNullOrWhiteSpace(e.OpId) && e.Input != null))
        {
            return envelope;
        }

        var legacy = await GetCachedAsync<List<CalendarEventInput>>(PendingEventsCacheKey);
        if (legacy == null || legacy.Count == 0) return new();

        // Persist legacy migration immediately with EverSubmitted = true (conservatively immutable)
        var migrated = legacy.Select(item => new PendingOfflineCalendarEvent
        {
            OpId = CreateOperationId(),
            Input = item,
            EverSubmitted = true
        }).ToList();
        await SaveCachedStrictAsync(PendingEventsCacheKey, migrated);
        return migrated;
    }

    private Task SaveCachedStrictAsync<T>(string key, T data) =>
        Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, key, data, throwOnError: true);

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

    /// <summary>
    /// Online-only unified timeline query backed by GET /api/v1/calendar/timeline.
    /// Returns null gracefully when offline or unavailable so the existing weekly offline flow remains intact.
    /// </summary>
    public async Task<CalendarTimelineResponseDto?> GetCalendarTimelineAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        CalendarFilterCriteria? criteria = null,
        CancellationToken ct = default)
    {
        var c = criteria ?? CalendarFilterCriteria.All();
        var query = new List<string>
        {
            $"startDate={rangeStart:yyyy-MM-dd}",
            $"endDate={rangeEnd:yyyy-MM-dd}"
        };

        if (c.ActiveFamilyMemberId.HasValue)
            query.Add($"activeFamilyMemberId={c.ActiveFamilyMemberId.Value}");
        if (!c.IncludeMyEvents)
            query.Add("includeMyEvents=false");
        if (!c.IncludeOtherMembersEvents)
            query.Add("includeOtherMembersEvents=false");
        if (!c.IncludeSharedFamilyEvents)
            query.Add("includeSharedFamilyEvents=false");
        if (!c.IncludeParticipatingEvents)
            query.Add("includeParticipatingEvents=false");
        if (!c.IncludeNativeEvents)
            query.Add("includeNativeEvents=false");
        if (!c.IncludeExternalEvents)
            query.Add("includeExternalEvents=false");
        if (c.IncludeDisabledSources)
            query.Add("includeDisabledSources=true");
        if (c.IncludedCalendarSourceIds is { Count: > 0 })
            query.Add($"includedSourceIds={string.Join(",", c.IncludedCalendarSourceIds.OrderBy(id => id))}");
        if (c.ExcludedCalendarSourceIds is { Count: > 0 })
            query.Add($"excludedSourceIds={string.Join(",", c.ExcludedCalendarSourceIds.OrderBy(id => id))}");
        if (c.IncludedFamilyMemberIds is { Count: > 0 })
            query.Add($"includedMemberIds={string.Join(",", c.IncludedFamilyMemberIds.OrderBy(id => id))}");

        try
        {
            using var resp = await _http.GetAsync($"/api/v1/calendar/timeline?{string.Join("&", query)}", ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            return await resp.Content.ReadFromJsonAsync<CalendarTimelineResponseDto>(ct);
        }
        catch
        {
            return null;
        }
    }

    public sealed record CalendarRangeResult(
        IReadOnlyList<CalendarOccurrenceDto> Occurrences,
        IReadOnlyList<CalendarSourceDto> Sources,
        IReadOnlyList<FamilyMemberSummaryDto> FamilyMembers,
        bool FromCache,
        bool HasAnyCachedData);

    /// <summary>
    /// Loads occurrences for an arbitrary date range (Month, Day, Agenda) using /api/v1/calendar/timeline
    /// when online, and gracefully falling back to cached weekly snapshots + pending local events when offline.
    /// </summary>
    public async Task<CalendarRangeResult> GetCalendarRangeAsync(
        DateOnly rangeStart,
        DateOnly rangeEnd,
        int? activeFamilyMemberId = null,
        CancellationToken ct = default)
    {
        var timeline = await GetCalendarTimelineAsync(
            rangeStart,
            rangeEnd,
            CalendarFilterCriteria.All(activeFamilyMemberId),
            ct);

        var pending = await GetPendingEnvelopeAsync();
        var rejected = await GetRejectedSingleEventsAsync();
        _connectivity?.UpdateModuleSyncState("calendar", isSyncing: false, pendingCount: pending.Count, unresolvedConflictCount: rejected.Count);

        if (timeline != null)
        {
            _connectivity?.UpdateServerReachable(true);
            _connectivity?.RecordSuccessfulSync();

            var members = timeline.FamilyMembers;
            if (members.Count > 0)
            {
                await SaveCachedAsync(FamilyMembersCacheKey, members);
            }

            var memberLookup = members.ToDictionary(m => m.Id, m => m.Name);
            var sourceLookup = timeline.Sources.ToDictionary(s => s.Id);

            var occurrences = timeline.Items
                .Select(item => MapTimelineItemToOccurrence(item, memberLookup, sourceLookup))
                .ToList();

            var pendingInRange = ProjectPendingOccurrences(pending, rangeStart, rangeEnd, members);
            if (pendingInRange.Count > 0)
            {
                occurrences.AddRange(pendingInRange);
            }

            return new CalendarRangeResult(
                Occurrences: occurrences,
                Sources: timeline.Sources,
                FamilyMembers: members,
                FromCache: false,
                HasAnyCachedData: true);
        }

        // Offline / fallback: assemble from cached weekly snapshots covering [rangeStart, rangeEnd]
        var cachedMembers = await GetCachedAsync<List<FamilyMemberSummaryDto>>(FamilyMembersCacheKey) ?? new List<FamilyMemberSummaryDto>();
        var collected = new List<CalendarOccurrenceDto>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var hasAnyWeekCache = false;

        var firstWeek = CalendarWeek.FromDate(rangeStart);
        var lastWeek = CalendarWeek.FromDate(rangeEnd);
        for (var ws = firstWeek.WeekStartDate; ws <= lastWeek.WeekStartDate; ws = ws.AddDays(7))
        {
            var weekCache = await GetCachedAsync<CalendarWeekResponseDto>($"calendar_week_{ws:yyyy-MM-dd}");
            if (weekCache == null)
                continue;

            hasAnyWeekCache = true;
            if (cachedMembers.Count == 0 && weekCache.FamilyMembers.Count > 0)
            {
                cachedMembers = weekCache.FamilyMembers;
            }

            foreach (var occ in weekCache.Occurrences)
            {
                if (occ.Date < rangeStart || occ.Date > rangeEnd)
                    continue;

                var key = $"{occ.CalendarEventId}:{occ.OriginalDate:yyyy-MM-dd}:{occ.Date:yyyy-MM-dd}";
                if (seenKeys.Add(key))
                {
                    collected.Add(occ);
                }
            }
        }

        var pendingOffline = ProjectPendingOccurrences(pending, rangeStart, rangeEnd, cachedMembers);
        if (pendingOffline.Count > 0)
        {
            collected.AddRange(pendingOffline);
        }

        return new CalendarRangeResult(
            Occurrences: collected,
            Sources: Array.Empty<CalendarSourceDto>(),
            FamilyMembers: cachedMembers,
            FromCache: true,
            HasAnyCachedData: hasAnyWeekCache || pendingOffline.Count > 0);
    }

    internal static CalendarOccurrenceDto MapTimelineItemToOccurrence(
        CalendarTimelineItem item,
        IReadOnlyDictionary<int, string> memberNamesById,
        IReadOnlyDictionary<int, CalendarSourceDto> sourcesById)
    {
        var names = new List<string>();
        foreach (var id in item.ParticipantMemberIds)
        {
            if (memberNamesById.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        if (names.Count == 0 && item.LegacyFamilyMemberNames.Count > 0)
        {
            names.AddRange(item.LegacyFamilyMemberNames);
        }

        CalendarSourceDto? source = null;
        if (item.CalendarSourceId.HasValue)
        {
            sourcesById.TryGetValue(item.CalendarSourceId.Value, out source);
        }

        return new CalendarOccurrenceDto
        {
            CalendarEventId = item.Origin == CalendarEventOrigin.Native
                ? (item.NativeCalendarEventId ?? 0)
                : -(item.ExternalCalendarEventId ?? 1) - 100000,
            Date = item.Date,
            OriginalDate = item.OriginalDate ?? item.Date,
            ReminderMinutesBefore = item.ReminderMinutesBefore,
            IsRecurring = false,
            IsException = false,
            IsMoved = false,
            Title = item.Title,
            IsAllDay = item.IsAllDay,
            StartTime = item.StartTime,
            EndTime = item.EndTime,
            Location = item.Location,
            Notes = item.Notes,
            FamilyMembers = names,
            ParticipantMemberIds = item.ParticipantMemberIds,
            CalendarSourceId = item.CalendarSourceId,
            OwnerFamilyMemberId = item.OwnerFamilyMemberId,
            Visibility = item.EffectiveVisibility,
            IsExternal = item.Origin == CalendarEventOrigin.External,
            SourceDisplayName = item.SourceDisplayName ?? source?.DisplayName,
            SourceColorKey = item.ColorKey ?? source?.EffectiveColorKey
        };
    }

    public async Task<CalendarSourcesResponseDto?> GetCalendarSourcesAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("/api/v1/calendar/sources", ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            return await resp.Content.ReadFromJsonAsync<CalendarSourcesResponseDto>(ct);
        }
        catch
        {
            return null;
        }
    }

    public async Task<CalendarSourceDto> EnsurePersonalNativeSourceAsync(int familyMemberId, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/calendar/sources/personal/{familyMemberId}", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CalendarSourceDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<CalendarSourceDto> UpdateCalendarSourceAsync(
        int sourceId,
        UpdateCalendarSourceRequest request,
        CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/calendar/sources/{sourceId}", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CalendarSourceDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<CalendarSourceDto> SetCalendarSourceEnabledAsync(
        int sourceId,
        bool isEnabled,
        CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync(
            $"/api/v1/calendar/sources/{sourceId}/enabled",
            new SetCalendarSourceEnabledRequest { IsEnabled = isEnabled },
            ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CalendarSourceDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<CalendarSourceDeletePreviewDto?> GetCalendarSourceDeletePreviewAsync(
        int sourceId,
        CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"/api/v1/calendar/sources/{sourceId}/delete-preview", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;

        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<CalendarSourceDeletePreviewDto>(ct);
    }

    public async Task<CalendarSourceDeleteResultDto> DeletePersonalCalendarSourceAsync(
        int sourceId,
        int? moveEventsToSourceId = null,
        CancellationToken ct = default)
    {
        var url = moveEventsToSourceId.HasValue
            ? $"/api/v1/calendar/sources/{sourceId}?moveEventsToSourceId={moveEventsToSourceId.Value}"
            : $"/api/v1/calendar/sources/{sourceId}";

        using var resp = await _http.DeleteAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte ta bort kalendern.");
            throw new InvalidOperationException(err);
        }

        return await resp.Content.ReadFromJsonAsync<CalendarSourceDeleteResultDto>(ct)
            ?? new CalendarSourceDeleteResultDto { Deleted = true, DeletedSourceId = sourceId };
    }

    public async Task<CreateIcsSubscriptionResponseDto> CreateIcsSubscriptionAsync(
        CreateIcsSubscriptionRequest request,
        CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync("/api/v1/calendar/ics-subscriptions", request, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte lägga till ICS-prenumerationen.");
            throw new InvalidOperationException(err);
        }

        return await resp.Content.ReadFromJsonAsync<CreateIcsSubscriptionResponseDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<IcsSubscriptionDto> UpdateIcsSubscriptionAsync(
        int accountId,
        UpdateIcsSubscriptionRequest request,
        CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync($"/api/v1/calendar/ics-subscriptions/{accountId}", request, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte uppdatera ICS-prenumerationen.");
            throw new InvalidOperationException(err);
        }

        return await resp.Content.ReadFromJsonAsync<IcsSubscriptionDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<IcsSubscriptionDto> SetIcsSubscriptionEnabledAsync(
        int accountId,
        bool isEnabled,
        CancellationToken ct = default)
    {
        using var resp = await _http.PutAsJsonAsync(
            $"/api/v1/calendar/ics-subscriptions/{accountId}/enabled",
            new SetIcsSubscriptionEnabledRequest { IsEnabled = isEnabled },
            ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte ändra synkroniseringsstatus.");
            throw new InvalidOperationException(err);
        }

        return await resp.Content.ReadFromJsonAsync<IcsSubscriptionDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa svaret från servern.");
    }

    public async Task<IcsSyncResultDto> SyncIcsSubscriptionAsync(
        int accountId,
        CancellationToken ct = default)
    {
        using var resp = await _http.PostAsync($"/api/v1/calendar/ics-subscriptions/{accountId}/sync", null, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte synkronisera ICS-prenumerationen.");
            throw new InvalidOperationException(err);
        }

        return await resp.Content.ReadFromJsonAsync<IcsSyncResultDto>(ct)
            ?? throw new InvalidOperationException("Kunde inte läsa synkroniseringssvaret.");
    }

    public async Task DeleteIcsSubscriptionAsync(int accountId, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"/api/v1/calendar/ics-subscriptions/{accountId}", ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadApiErrorAsync(resp, "Kunde inte ta bort ICS-prenumerationen.");
            throw new InvalidOperationException(err);
        }
    }

    public async Task<ScheduleRangeResponseDto?> GetScheduleRangeAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? familyMemberId = null,
        bool includeCancelled = true,
        CancellationToken ct = default)
    {
        var query = $"/api/v1/calendar/schedules?startDate={startDate:yyyy-MM-dd}&endDate={endDate:yyyy-MM-dd}&includeCancelled={(includeCancelled ? "true" : "false")}";
        if (familyMemberId.HasValue)
        {
            query += $"&familyMemberId={familyMemberId.Value}";
        }

        using var resp = await _http.GetAsync(query, ct);
        if (!resp.IsSuccessStatusCode)
            return null;

        return await resp.Content.ReadFromJsonAsync<ScheduleRangeResponseDto>(ct);
    }

    private static async Task<string> ReadApiErrorAsync(HttpResponseMessage resp, string fallback)
    {
        try
        {
            var body = await resp.Content.ReadFromJsonAsync<ApiErrorPayload>();
            if (!string.IsNullOrWhiteSpace(body?.Error))
                return body.Error;
        }
        catch
        {
        }

        return fallback;
    }

    private Task<T?> GetCachedAsync<T>(string key) =>
        Tier2SnapshotHelper.GetSnapshotAsync<T>(_jsRuntime, key);

    private Task SaveCachedAsync<T>(string key, T data) =>
        Tier2SnapshotHelper.SaveSnapshotAsync(_jsRuntime, key, data);
}
