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
}
