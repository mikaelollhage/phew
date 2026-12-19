using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client;
using Phew.Client.Services;
using Phew.Core.Interfaces;
using Phew.Core.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<WasmApp>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});

builder.Services.AddFluentUIComponents();

// Core domain services
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IRandomProvider, SystemRandomProvider>();
builder.Services.AddSingleton<ServingCalculator>();
builder.Services.AddSingleton<ShoppingListAggregator>();
builder.Services.AddSingleton<SwedishIngredientParser>();
builder.Services.AddSingleton<PantryIngredientMatcher>();
builder.Services.AddSingleton<WeeklyMenuGenerationWeights>();
builder.Services.AddSingleton<WeeklyMenuGenerator>();

// Client application services
builder.Services.AddScoped<ILocalDateProvider, SwedishLocalDateProvider>();
builder.Services.AddScoped<LocalDateSyncService>();
builder.Services.AddScoped<AppNotificationService>();
builder.Services.AddScoped<AppThemeService>();
builder.Services.AddScoped<ConnectivityService>();
builder.Services.AddScoped<RealtimeEventService>();
builder.Services.AddScoped<ShoppingListClient>();
builder.Services.AddScoped<TodoClient>();
builder.Services.AddScoped<RecipeAndHomeClient>();
builder.Services.AddScoped<CalendarAndMenuClient>();
builder.Services.AddScoped<ActiveFamilyMemberContext>();
builder.Services.AddScoped<AdminClient>();
builder.Services.AddScoped<FinanceClient>();

await builder.Build().RunAsync();
