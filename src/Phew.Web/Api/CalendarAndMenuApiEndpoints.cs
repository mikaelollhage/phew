using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;

namespace Phew.Web.Api;

public static class CalendarAndMenuApiEndpoints
{
    public static void MapCalendarAndMenuApiEndpoints(this WebApplication app)
    {
        var cal = app.MapGroup("/api/v1/calendar");

        cal.MapPost("/schedules/rules/{action}", async (string action, ScheduleRuleRequest request,
            ScheduleReminderService reminders, Phew.Infrastructure.Push.PushSubscriptionService push,
            HttpContext context, CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(context.Response);
            try
            {
                if (string.IsNullOrWhiteSpace(await push.GetPublicVapidKeyAsync(ct)))
                    return Results.BadRequest("Pushnotiser är inte aktiverade.");
                return Results.Ok(await reminders.RulesAsync(action, request, ct));
            }
            catch (ArgumentException ex) { return Results.BadRequest(ex.Message); }
        }).RequireSameOrigin();

        cal.MapPost("/schedules/upcoming-reminders", async (UpcomingScheduleRequest request,
            ScheduleReminderService reminders, Phew.Infrastructure.Push.PushSubscriptionService push, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(await push.GetPublicVapidKeyAsync(ct)))
                return Results.Ok(Array.Empty<UpcomingScheduleReminder>());
            return Results.Ok(await reminders.UpcomingAsync(request, ct));
        }).RequireSameOrigin();

        cal.MapPost("/schedules/reminders/{action}", async (string action, long? id,
            ScheduleReminderRequest request, ScheduleReminderService reminders,
            Phew.Infrastructure.Push.PushSubscriptionService push, CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(await push.GetPublicVapidKeyAsync(ct)))
                    return Results.Ok(new ScheduleReminderList(false, "", []));
                return Results.Ok(await reminders.ExecuteAsync(action, id, request, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        }).RequireSameOrigin();

        cal.MapGet("/week", async (
            DateOnly? weekDate,
            HttpContext httpContext,
            CalendarService calendarService,
            FamilyMemberService familyService,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var week = CalendarWeek.FromDate(weekDate ?? localDateProvider.GetLocalToday());
            var occurrences = await calendarService.GetOccurrencesAsync(week.WeekStartDate, week.WeekEndDate, ct);
            var members = await familyService.GetAllAsync(includeInactive: false, ct);

            return Results.Ok(new CalendarWeekResponseDto
            {
                WeekStartDate = week.WeekStartDate,
                WeekEndDate = week.WeekEndDate,
                Occurrences = occurrences.ToList(),
                FamilyMembers = members.Select(m => new FamilyMemberSummaryDto
                {
                    Id = m.Id,
                    Name = m.Name,
                    ColorKey = m.ColorKey,
                    IsActive = m.IsActive,
                    SortOrder = m.SortOrder
                }).ToList()
            });
        });

        cal.MapGet("/events/{id:int}", async (
            int id,
            HttpContext httpContext,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var ev = await calendarService.GetEventByIdAsync(id, ct);
            if (ev == null) return Results.NotFound();

            return Results.Ok(new CalendarEventDetailDto
            {
                Id = ev.Id,
                Title = ev.Title,
                Date = ev.StartDate,
                IsAllDay = ev.IsAllDay,
                StartTime = ev.StartTime,
                EndTime = ev.EndTime,
                Location = ev.Location,
                Notes = ev.Notes,
                ReminderMinutesBefore = ev.ReminderMinutesBefore,
                IsRecurring = ev.RecurrenceIntervalWeeks > 0,
                RecurrenceIntervalWeeks = ev.RecurrenceIntervalWeeks,
                RecurrenceDaysOfWeekMask = (IsoWeekdayMask)ev.RecurrenceDaysOfWeekMask,
                RecurrenceEndDate = ev.RecurrenceEndDate,
                ParticipantMemberIds = ev.Participants.Select(p => p.FamilyMemberId).ToList(),
                LegacyFamilyMembersCsv = ev.FamilyMembersCsv
            });
        });

        cal.MapPost("/events", async (
            HttpRequest httpRequest,
            CalendarEventInput input,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            try
            {
                var idempotencyKey = httpRequest.Headers.TryGetValue("X-Idempotency-Key", out var headerVal)
                    ? headerVal.ToString().Trim()
                    : null;

                var created = await calendarService.CreateEventAsync(input, ct, idempotencyKey);
                return Results.Ok(new { id = created.Id });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPut("/events/{id:int}", async (
            int id,
            CalendarEventInput input,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await calendarService.UpdateEventAsync(id, input, ct);
                return Results.Ok(new { id = updated.Id });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapDelete("/events/{id:int}", async (
            int id,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            var deleted = await calendarService.DeleteEventAsync(id, ct);
            return deleted ? Results.Ok(new { deleted = true }) : Results.NotFound();
        }).RequireSameOrigin();

        cal.MapPut("/events/{id:int}/occurrence", async (
            int id,
            DateOnly originalDate,
            CalendarOccurrenceOverrideInput input,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            try
            {
                await calendarService.UpdateSingleOccurrenceAsync(id, originalDate, input, ct);
                return Results.Ok(new { updated = true });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapDelete("/events/{id:int}/occurrence", async (
            int id,
            DateOnly originalDate,
            CalendarService calendarService,
            CancellationToken ct) =>
        {
            try
            {
                await calendarService.DeleteSingleOccurrenceAsync(id, originalDate, ct);
                return Results.Ok(new { deleted = true });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapGet("/timeline", async (
            DateOnly? startDate,
            DateOnly? endDate,
            int? activeFamilyMemberId,
            bool? includeMyEvents,
            bool? includeOtherMembersEvents,
            bool? includeSharedFamilyEvents,
            bool? includeParticipatingEvents,
            bool? includeNativeEvents,
            bool? includeExternalEvents,
            bool? includeDisabledSources,
            string? includedSourceIds,
            string? excludedSourceIds,
            string? includedMemberIds,
            HttpContext httpContext,
            CalendarQueryService queryService,
            CalendarSourceService sourceService,
            FamilyMemberService familyService,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

            var defaultWeek = CalendarWeek.FromDate(localDateProvider.GetLocalToday());
            var rangeStart = startDate ?? defaultWeek.WeekStartDate;
            var rangeEnd = endDate ?? (startDate.HasValue ? startDate.Value.AddDays(6) : defaultWeek.WeekEndDate);

            if (rangeEnd < rangeStart)
            {
                return Results.BadRequest(new { error = "Slutdatum måste vara samma som eller senare än startdatum." });
            }

            if (rangeEnd.DayNumber - rangeStart.DayNumber > 366)
            {
                return Results.BadRequest(new { error = "Datumintervallet får inte överstiga 366 dagar." });
            }

            if (activeFamilyMemberId is <= 0)
            {
                return Results.BadRequest(new { error = "Ogiltigt familjemedlems-ID för aktiv profil." });
            }

            if (!TryParsePositiveIdSet(includedSourceIds, out var parsedIncludedSourceIds, out var sourceIncludeError))
            {
                return Results.BadRequest(new { error = sourceIncludeError });
            }

            if (!TryParsePositiveIdSet(excludedSourceIds, out var parsedExcludedSourceIds, out var sourceExcludeError))
            {
                return Results.BadRequest(new { error = sourceExcludeError });
            }

            if (!TryParsePositiveIdSet(includedMemberIds, out var parsedIncludedMemberIds, out var memberIncludeError))
            {
                return Results.BadRequest(new { error = memberIncludeError });
            }

            var criteria = new CalendarFilterCriteria
            {
                ActiveFamilyMemberId = activeFamilyMemberId,
                IncludeMyEvents = includeMyEvents ?? true,
                IncludeOtherMembersEvents = includeOtherMembersEvents ?? true,
                IncludeSharedFamilyEvents = includeSharedFamilyEvents ?? true,
                IncludeParticipatingEvents = includeParticipatingEvents ?? true,
                IncludeNativeEvents = includeNativeEvents ?? true,
                IncludeExternalEvents = includeExternalEvents ?? true,
                IncludeDisabledSources = includeDisabledSources ?? false,
                IncludedCalendarSourceIds = parsedIncludedSourceIds,
                ExcludedCalendarSourceIds = parsedExcludedSourceIds,
                IncludedFamilyMemberIds = parsedIncludedMemberIds,
                ApplyVisibilityRules = true
            };

            var items = await queryService.GetTimelineItemsAsync(rangeStart, rangeEnd, criteria, ct);
            var sources = (await sourceService.GetAllAsync(includeDisabled: true, ct))
                .Where(s => s.SubscriptionType != CalendarSubscriptionType.Schedule)
                .ToList();
            var members = await familyService.GetAllAsync(includeInactive: false, ct);

            return Results.Ok(new CalendarTimelineResponseDto
            {
                RangeStart = rangeStart,
                RangeEnd = rangeEnd,
                ActiveFamilyMemberId = activeFamilyMemberId,
                Items = items.ToList(),
                Sources = sources.Select(s => MapCalendarSource(s)).ToList(),
                FamilyMembers = members.Select(MapFamilyMemberSummary).ToList()
            });
        });

        cal.MapGet("/sources", async (
            HttpContext httpContext,
            CalendarSourceService sourceService,
            IExternalCalendarAccountService externalAccountService,
            IcsSubscriptionService icsSubscriptionService,
            FamilyMemberService familyService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var sources = await sourceService.GetAllAsync(includeDisabled: true, ct);
            var eventCounts = await sourceService.GetNativeEventCountsBySourceAsync(ct);
            var members = await familyService.GetAllAsync(includeInactive: false, ct);
            var externalAccounts = await externalAccountService.GetAccountsAsync(includeDisconnected: false, ct);
            var icsSubscriptions = await icsSubscriptionService.GetAllAsync(ct);

            return Results.Ok(new CalendarSourcesResponseDto
            {
                Sources = sources.Select(s => MapCalendarSource(s, eventCounts.GetValueOrDefault(s.Id))).ToList(),
                FamilyMembers = members.Select(MapFamilyMemberSummary).ToList(),
                ExternalProviders = CalendarProviderCatalog.All
                    .Where(p => p.IsExternal && p.Provider != CalendarSourceProvider.IcsSubscription)
                    .Select(p => new CalendarProviderSummaryDto
                    {
                        Provider = p.Provider,
                        DisplayName = p.DisplayName,
                        IsExternal = p.IsExternal,
                        SupportsIncrementalSync = p.SupportsIncrementalSync,
                        RequiresServerSideCredentials = p.RequiresServerSideCredentials
                    })
                    .ToList(),
                ExternalAccounts = externalAccounts
                    .Where(a => a.Provider != CalendarSourceProvider.IcsSubscription)
                    .Select(MapExternalAccount)
                    .ToList(),
                IcsSubscriptions = icsSubscriptions
            });
        });

        cal.MapGet("/ics-subscriptions", async (
            HttpContext httpContext,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var subscriptions = await icsService.GetAllAsync(ct);
            return Results.Ok(subscriptions);
        });

        cal.MapPost("/ics-subscriptions", async (
            CreateIcsSubscriptionRequest request,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            try
            {
                var created = await icsService.CreateAsync(request, syncImmediately: true, ct);
                return Results.Ok(created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPut("/ics-subscriptions/{accountId:int}", async (
            int accountId,
            UpdateIcsSubscriptionRequest request,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await icsService.UpdateAsync(accountId, request, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPut("/ics-subscriptions/{accountId:int}/enabled", async (
            int accountId,
            SetIcsSubscriptionEnabledRequest request,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await icsService.SetEnabledAsync(accountId, request.IsEnabled, ct);
                return Results.Ok(updated);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPost("/ics-subscriptions/{accountId:int}/sync", async (
            int accountId,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            var result = await icsService.SyncNowAsync(accountId, ct);
            return result.ErrorCode == ExternalCalendarErrorCode.AccountNotFound
                ? Results.NotFound(new { error = result.ErrorMessage ?? "ICS-prenumeration hittades inte." })
                : Results.Ok(result);
        }).RequireSameOrigin();

        cal.MapDelete("/ics-subscriptions/{accountId:int}", async (
            int accountId,
            IcsSubscriptionService icsService,
            CancellationToken ct) =>
        {
            var deleted = await icsService.DeleteAsync(accountId, ct);
            return deleted
                ? Results.Ok(new { deleted = true })
                : Results.NotFound(new { error = $"ICS-prenumeration med ID {accountId} hittades inte." });
        }).RequireSameOrigin();

        cal.MapGet("/schedules", async (
            DateOnly? startDate,
            DateOnly? endDate,
            int? familyMemberId,
            bool? includeCancelled,
            bool? includeDisabledSources,
            HttpContext httpContext,
            ScheduleQueryService scheduleQueryService,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);

            var defaultWeek = CalendarWeek.FromDate(localDateProvider.GetLocalToday());
            var rangeStart = startDate ?? defaultWeek.WeekStartDate;
            var rangeEnd = endDate ?? (startDate.HasValue ? startDate.Value.AddDays(6) : defaultWeek.WeekEndDate);

            if (rangeEnd < rangeStart)
            {
                return Results.BadRequest(new { error = "Slutdatum måste vara samma som eller senare än startdatum." });
            }

            if (rangeEnd.DayNumber - rangeStart.DayNumber > 366)
            {
                return Results.BadRequest(new { error = "Datumintervallet får inte överstiga 366 dagar." });
            }

            if (familyMemberId is <= 0)
            {
                return Results.BadRequest(new { error = "Ogiltigt familjemedlems-ID." });
            }

            var response = await scheduleQueryService.GetScheduleRangeAsync(
                rangeStart,
                rangeEnd,
                familyMemberId,
                includeCancelled ?? true,
                includeDisabledSources ?? false,
                ct);

            return Results.Ok(response);
        });

        cal.MapGet("/external-accounts", async (
            HttpContext httpContext,
            IExternalCalendarAccountService externalAccountService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var accounts = await externalAccountService.GetAccountsAsync(includeDisconnected: false, ct);
            return Results.Ok(accounts.Select(MapExternalAccount).ToList());
        });

        cal.MapDelete("/external-accounts/{id:int}", async (
            int id,
            IExternalCalendarAccountService externalAccountService,
            CancellationToken ct) =>
        {
            var disconnected = await externalAccountService.DisconnectAccountAsync(id, ct);
            return disconnected
                ? Results.Ok(new { disconnected = true })
                : Results.NotFound(new { error = $"Externt kalenderkonto med ID {id} hittades inte." });
        }).RequireSameOrigin();

        cal.MapGet("/sources/{id:int}/delete-preview", async (
            int id,
            HttpContext httpContext,
            CalendarSourceService sourceService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var preview = await sourceService.GetDeletePreviewAsync(id, ct);
            return preview == null
                ? Results.NotFound(new { error = $"Kalenderkälla med ID {id} hittades inte." })
                : Results.Ok(preview);
        });

        cal.MapDelete("/sources/{id:int}", async (
            int id,
            int? moveEventsToSourceId,
            CalendarSourceService sourceService,
            CancellationToken ct) =>
        {
            try
            {
                var result = await sourceService.DeletePersonalNativeSourceSafelyAsync(id, moveEventsToSourceId, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPost("/sources/personal/{familyMemberId:int}", async (
            int familyMemberId,
            CalendarSourceService sourceService,
            CancellationToken ct) =>
        {
            try
            {
                var source = await sourceService.EnsurePersonalNativeSourceAsync(familyMemberId, ct);
                return Results.Ok(MapCalendarSource(source));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPut("/sources/{id:int}", async (
            int id,
            UpdateCalendarSourceRequest request,
            CalendarSourceService sourceService,
            CancellationToken ct) =>
        {
            try
            {
                var existing = await sourceService.GetByIdAsync(id, ct);
                if (existing == null)
                    return Results.NotFound(new { error = $"Kalenderkälla med ID {id} hittades inte." });

                var updated = await sourceService.UpdateSourceAsync(id, new CalendarSourceInput
                {
                    Provider = existing.Provider,
                    SubscriptionType = existing.SubscriptionType,
                    OwnershipScope = existing.OwnershipScope,
                    OwnerFamilyMemberId = existing.OwnerFamilyMemberId,
                    ExternalCalendarAccountId = existing.ExternalCalendarAccountId,
                    ExternalCalendarId = existing.ExternalCalendarId,
                    DisplayName = request.DisplayName,
                    ColorKey = request.ColorKey,
                    IsEnabled = request.IsEnabled,
                    DefaultVisibility = request.DefaultVisibility,
                    RemindersEnabled = request.RemindersEnabled,
                    AllowDuplicateReminders = request.AllowDuplicateReminders,
                    SyncMetadataJson = existing.SyncMetadataJson,
                    ProviderAccountHint = existing.ProviderAccountHint
                }, ct);

                var reloaded = await sourceService.GetByIdAsync(updated.Id, ct) ?? updated;
                return Results.Ok(MapCalendarSource(reloaded));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        cal.MapPut("/sources/{id:int}/enabled", async (
            int id,
            SetCalendarSourceEnabledRequest request,
            CalendarSourceService sourceService,
            CancellationToken ct) =>
        {
            try
            {
                var updated = await sourceService.SetEnabledAsync(id, request.IsEnabled, ct);
                var reloaded = await sourceService.GetByIdAsync(updated.Id, ct) ?? updated;
                return Results.Ok(MapCalendarSource(reloaded));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        var menu = app.MapGroup("/api/v1/weekly-menu");

        menu.MapGet("/week", async (
            DateOnly? weekDate,
            HttpContext httpContext,
            WeeklyMenuService weeklyMenuService,
            ILocalDateProvider localDateProvider,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var targetDate = weekDate ?? localDateProvider.GetLocalToday();
            var saved = await weeklyMenuService.GetSavedMenuForWeekAsync(targetDate, ct);
            var model = saved ?? await weeklyMenuService.GetOrCreateWeekMenuAsync(targetDate, ct);
            return Results.Ok(MapMenu(model, hasSavedMenu: saved != null));
        });

        menu.MapPost("/save", async (
            SaveWeeklyMenuRequest request,
            WeeklyMenuService weeklyMenuService,
            CancellationToken ct) =>
        {
            try
            {
                var menuModel = BuildMenuModel(request.DateInWeek, request.Days, request.PantryItems);
                var saved = await weeklyMenuService.SaveMenuAsync(menuModel, request.Status, ct);
                return Results.Ok(MapMenu(saved, hasSavedMenu: true));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }).RequireSameOrigin();

        menu.MapPost("/clear", async (
            DateOnly weekDate,
            WeeklyMenuService weeklyMenuService,
            CancellationToken ct) =>
        {
            var cleared = await weeklyMenuService.ClearMenuAsync(weekDate, ct);
            return Results.Ok(MapMenu(cleared, hasSavedMenu: false));
        }).RequireSameOrigin();

        menu.MapPost("/generate", async (
            GenerateWeeklyMenuRequest request,
            WeeklyMenuService weeklyMenuService,
            CancellationToken ct) =>
        {
            var menuModel = BuildMenuModel(request.DateInWeek, request.Days, request.PantryItems);
            await weeklyMenuService.GenerateWeekProposalAsync(menuModel, ct);
            return Results.Ok(MapMenu(menuModel, hasSavedMenu: false));
        }).RequireSameOrigin();

        menu.MapGet("/known-ingredients", async (
            HttpContext httpContext,
            WeeklyMenuService weeklyMenuService,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var list = await weeklyMenuService.GetKnownIngredientSuggestionsAsync(ct);
            return Results.Ok(list);
        });

        menu.MapPost("/reroll-day", async (
            RerollWeeklyMenuDayRequest request,
            WeeklyMenuService weeklyMenuService,
            CancellationToken ct) =>
        {
            var menuModel = BuildMenuModel(request.DateInWeek, request.Days, request.PantryItems);
            await weeklyMenuService.RerollDayProposalAsync(menuModel, request.DayIndex, ct);
            return Results.Ok(MapMenu(menuModel, hasSavedMenu: false));
        }).RequireSameOrigin();
    }

    private static WeeklyMenu BuildMenuModel(
        DateOnly dateInWeek,
        List<SaveWeeklyMenuDayDto> days,
        List<string> pantryItems)
    {
        var week = CalendarWeek.FromDate(dateInWeek);
        var menu = new WeeklyMenu
        {
            WeekStartDate = week.WeekStartDate,
            IsoYear = week.IsoYear,
            IsoWeek = week.IsoWeek,
            PantryItems = pantryItems
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => new WeeklyMenuPantryItem { IngredientName = p.Trim() })
                .ToList()
        };

        for (int i = 0; i < 7; i++)
        {
            var src = days.FirstOrDefault(d => d.DayIndex == i);
            menu.Days.Add(new WeeklyMenuDay
            {
                DayIndex = i,
                RecipeId = src?.RecipeId,
                Servings = src?.PlannedServings > 0 ? src.PlannedServings : 4,
                SelectedCategories = (src?.SelectedCategoryIds ?? [])
                    .Distinct()
                    .Select(cid => new WeeklyMenuDayCategory { CategoryId = cid })
                    .ToList()
            });
        }

        return menu;
    }

    private static WeeklyMenuDto MapMenu(WeeklyMenu menu, bool hasSavedMenu)
    {
        var week = CalendarWeek.FromDate(menu.WeekStartDate);
        return new WeeklyMenuDto
        {
            Id = menu.Id,
            WeekStartDate = week.WeekStartDate,
            Status = menu.Status,
            HasSavedMenu = hasSavedMenu,
            PantryItems = (menu.PantryItems ?? [])
                .Select(p => p.IngredientName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList(),
            Days = Enumerable.Range(0, 7).Select(i =>
            {
                var day = menu.Days?.FirstOrDefault(d => d.DayIndex == i);
                var date = week.WeekStartDate.AddDays(i);
                return new WeeklyMenuDayDto
                {
                    DayIndex = i,
                    Date = date,
                    DayName = CalendarWeek.GetSwedishDayName(date),
                    RecipeId = day?.RecipeId,
                    RecipeTitle = day?.Recipe?.Title,
                    RecipeImagePath = day?.Recipe?.ImagePath,
                    PlannedServings = day?.Servings > 0 ? day.Servings.Value : (day?.Recipe?.Servings ?? 4),
                    ServingsUnit = day?.Recipe?.ServingsUnit ?? "port",
                    StatusMessage = day?.StatusMessage,
                    SelectedCategoryIds = (day?.SelectedCategories ?? []).Select(c => c.CategoryId).ToList()
                };
            }).ToList()
        };
    }

    private static FamilyMemberSummaryDto MapFamilyMemberSummary(FamilyMember m) => new()
    {
        Id = m.Id,
        Name = m.Name,
        ColorKey = m.ColorKey,
        IsActive = m.IsActive,
        SortOrder = m.SortOrder
    };

    private static CalendarSourceDto MapCalendarSource(CalendarSource s) =>
        MapCalendarSource(s, eventCount: 0);

    private static CalendarSourceDto MapCalendarSource(CalendarSource s, int eventCount) => new()
    {
        Id = s.Id,
        Provider = s.Provider,
        SubscriptionType = s.SubscriptionType,
        OwnershipScope = s.OwnershipScope,
        OwnerFamilyMemberId = s.OwnerFamilyMemberId,
        OwnerName = s.OwnerFamilyMember?.Name,
        ExternalCalendarAccountId = s.ExternalCalendarAccountId,
        DisplayName = s.DisplayName,
        ColorKey = s.ColorKey,
        EffectiveColorKey = s.ColorKey ?? s.OwnerFamilyMember?.ColorKey ?? FamilyMemberColorPalette.DefaultKey,
        IsEnabled = s.IsEnabled,
        DefaultVisibility = s.DefaultVisibility,
        RemindersEnabled = s.RemindersEnabled,
        AllowDuplicateReminders = s.AllowDuplicateReminders,
        SyncStatus = s.SyncStatus,
        LastSyncedAtUtc = s.LastSyncedAtUtc,
        ProviderAccountHint = s.ProviderAccountHint,
        IsExternal = s.IsExternalProvider,
        EventCount = eventCount,
        CanDelete = CalendarSourceService.CanDeletePersonalSource(s)
    };

    private static ExternalCalendarAccountDto MapExternalAccount(ExternalCalendarAccount a) => new()
    {
        Id = a.Id,
        Provider = a.Provider,
        DisplayName = a.DisplayName,
        AccountHint = a.AccountHint,
        OwnershipScope = a.OwnershipScope,
        OwnerFamilyMemberId = a.OwnerFamilyMemberId,
        OwnerName = a.OwnerFamilyMember?.Name,
        ConnectionStatus = a.ConnectionStatus,
        LastSuccessfulSyncAt = a.LastSuccessfulSyncAt,
        LastErrorCode = a.LastErrorCode,
        LastErrorMessage = a.LastErrorMessage,
        Calendars = a.Calendars
            .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id)
            .Select(c => new ExternalCalendarSummaryDto
            {
                Id = c.Id,
                ExternalCalendarAccountId = c.ExternalCalendarAccountId,
                CalendarSourceId = c.CalendarSourceId,
                DisplayName = c.DisplayName,
                Description = c.Description,
                ProviderColorHex = c.ProviderColorHex,
                IsReadOnly = c.IsReadOnly,
                LastSuccessfulSyncAt = c.LastSuccessfulSyncAt,
                LastSyncErrorCode = c.LastSyncErrorCode
            })
            .ToList()
    };

    private static bool TryParsePositiveIdSet(
        string? rawCsv,
        out IReadOnlySet<int>? result,
        out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawCsv))
            return true;

        var set = new HashSet<int>();
        foreach (var part in rawCsv.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part.Trim(), out var id) || id <= 0)
            {
                error = $"Ogiltigt ID i filterparameter: \"{part.Trim()}\".";
                return false;
            }
            set.Add(id);
        }

        if (set.Count > 0)
        {
            result = set;
        }

        return true;
    }
}
