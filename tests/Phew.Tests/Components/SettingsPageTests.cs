using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;
using Phew.Web.Components.Calendar;
using Phew.Web.Components.Layout;
using Phew.Web.Components.Pages;
using Phew.Web.Services;

namespace Phew.Tests.Components;

public class SettingsPageTests : TestContext
{
    private sealed class StubVapidKeyProvider : IVapidKeyProvider
    {
        public Task<VapidKeyPair> GetOrCreateKeysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VapidKeyPair("BTestVapidPublicKey", "TestPrivateKey", VapidOptions.DefaultSubject));
    }

    private sealed class StubWebPushClient : IWebPushClient
    {
        public Task<WebPushSendResult> SendAsync(
            PushSubscriptionEntity subscription,
            string payloadJson,
            int ttlSeconds = 900,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WebPushSendResult(true, 201, null, false, false));
    }

    private sealed class StubLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly GetLocalToday() => today;
        public void SetClientLocalDate(DateOnly date) { }
    }

    private (TestDbContextFactory DbFactory, FamilyMemberNotifier Notifier, FamilyMemberService Service) SetupServices()
    {
        var dbFactory = new TestDbContextFactory();
        var notifier = new FamilyMemberNotifier();
        var service = new FamilyMemberService(dbFactory, notifier);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton(notifier);
        Services.AddSingleton(service);
        Services.AddSingleton<IVapidKeyProvider>(new StubVapidKeyProvider());
        Services.AddSingleton<IWebPushClient>(new StubWebPushClient());
        Services.AddSingleton<PushSubscriptionService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        return (dbFactory, notifier, service);
    }

    [Fact]
    public void NavMenu_ShouldContainInstallningarLinkNearBackup()
    {
        Services.AddFluentUIComponents();
        JSInterop.Mode = JSRuntimeMode.Loose;

        var cut = RenderComponent<NavMenu>();

        var settingsLink = cut.FindAll("a.nav-link-custom")
            .FirstOrDefault(a => a.GetAttribute("href") == "installningar");
        settingsLink.Should().NotBeNull();
        settingsLink!.TextContent.Should().Contain("Inställningar");
    }

    [Fact]
    public void SettingsPage_ShouldRenderPushSettingsCardWithDeviceExplanation()
    {
        var (dbFactory, _, _) = SetupServices();
        using var _ = dbFactory;

        JSInterop.Setup<CalendarPushSettingsCard.PushEnvironmentState>("phewPush.getEnvironmentState")
            .SetResult(new CalendarPushSettingsCard.PushEnvironmentState
            {
                IsSupported = true,
                IsIos = false,
                IsStandalone = false,
                Permission = "default"
            });

        var cut = RenderComponent<SettingsPage>();

        cut.WaitForAssertion(() =>
        {
            cut.FindComponent<CalendarPushSettingsCard>().Should().NotBeNull();
            cut.Markup.Should().Contain("den här enheten och webbläsaren");
            cut.Markup.Should().Contain("Familjemedlemmar");
        });
    }

    [Fact]
    public async Task SettingsPage_ShouldDisplayActiveMembersAlphabetically_WithoutReorderOrInactiveSection()
    {
        var (dbFactory, _, service) = SetupServices();
        using var _ = dbFactory;

        await service.CreateAsync("Örjan");
        await service.CreateAsync("Erik");
        await service.CreateAsync("Anna");
        await service.CreateAsync("Åsa");
        var inactive = await service.CreateAsync("InaktivPerson");
        await service.DeactivateAsync(inactive.Id);

        var cut = RenderComponent<SettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".settings-member-row .settings-member-name")
                .Select(el => el.TextContent.Trim())
                .ToList();
            names.Should().Equal("Anna", "Erik", "Åsa", "Örjan");
        });

        cut.FindAll(".settings-member-move-btn").Should().BeEmpty();
        cut.FindAll(".settings-inactive-section").Should().BeEmpty();
        cut.Markup.Should().NotContain("InaktivPerson");
    }

    [Fact]
    public async Task SettingsPage_AddRenameAndPermanentDelete_ShouldUseCompactControlsAndConfirmationDialog()
    {
        var (dbFactory, _, service) = SetupServices();
        using var _ = dbFactory;

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.Find("#settings-new-member-input").Should().NotBeNull());

        // Add button has accessible Swedish label/tooltip and is disabled when input is blank
        var addButton = cut.Find("#settings-add-member-btn");
        addButton.GetAttribute("aria-label").Should().Be("Lägg till familjemedlem");
        addButton.GetAttribute("title").Should().Be("Lägg till familjemedlem");
        addButton.HasAttribute("disabled").Should().BeTrue();

        cut.Find("#settings-new-member-input").Input("   ");
        cut.Find("#settings-add-member-btn").HasAttribute("disabled").Should().BeTrue();

        // Add members
        cut.Find("#settings-new-member-input").Input("Erik");
        cut.Find("#settings-add-member-btn").HasAttribute("disabled").Should().BeFalse();
        cut.Find(".settings-add-member-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-member-row").Should().ContainSingle();
            cut.Find(".settings-member-row .settings-member-name").TextContent.Should().Be("Erik");
        });

        // Duplicate case-insensitive error stays inline next to input, not floating
        cut.Find("#settings-new-member-input").Input("erik");
        cut.Find(".settings-add-member-form").Submit();

        cut.WaitForAssertion(() =>
        {
            var inlineError = cut.Find(".settings-family-feedback");
            inlineError.TextContent.Should().Contain("finns redan");
            inlineError.ClassList.Should().NotContain("rb-feedback-floating");
        });

        // Compact row actions: edit and delete icon buttons with accessible labels/tooltips
        var editBtn = cut.Find(".settings-member-edit-btn");
        editBtn.GetAttribute("aria-label").Should().Contain("Erik");
        editBtn.GetAttribute("title").Should().Be("Byt namn");

        var deleteBtn = cut.Find(".settings-member-delete-btn");
        deleteBtn.GetAttribute("aria-label").Should().Contain("Erik");
        deleteBtn.GetAttribute("title").Should().Be("Ta bort");

        // Inline rename validation error stays inline in edit form, then valid rename succeeds
        editBtn.Click();
        await service.CreateAsync("Anna");
        cut.Find(".settings-member-edit-input").Input("anna");
        cut.Find(".settings-member-edit-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.Find(".settings-inline-error").TextContent.Should().Contain("Anna");
        });

        cut.Find(".settings-member-edit-input").Input("Beatrice");
        cut.Find(".settings-member-edit-form").Submit();

        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".settings-member-row .settings-member-name")
                .Select(el => el.TextContent.Trim())
                .ToList();
            names.Should().Equal("Anna", "Beatrice");
        });

        // Permanent delete confirmation dialog: cancel preserves member, confirm deletes permanently
        cut.FindAll(".settings-member-delete-btn").Last().Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom").Should().NotBeNull());

        var dialogText = cut.Find(".modal-dialog-custom").TextContent;
        dialogText.Should().Contain("permanent");
        dialogText.Should().Contain("kalenderhändelser");
        dialogText.Should().Contain("receptbetyg");
        dialogText.Should().Contain("finns kvar");
        dialogText.Should().Contain("säkerhetskopia");

        // Cancel keeps Beatrice
        cut.Find(".modal-dialog-custom button.btn-secondary-custom").Click();
        cut.WaitForAssertion(() => cut.FindAll(".modal-dialog-custom").Should().BeEmpty());
        (await service.GetAllAsync(includeInactive: true)).Should().HaveCount(2);

        // Confirm permanently removes Beatrice
        cut.FindAll(".settings-member-delete-btn").Last().Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom button.btn-danger-custom").Should().NotBeNull());
        cut.Find(".modal-dialog-custom button.btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".settings-member-row .settings-member-name")
                .Select(el => el.TextContent.Trim())
                .ToList();
            names.Should().Equal("Anna");
        });

        var remaining = await service.GetAllAsync(includeInactive: true);
        remaining.Should().ContainSingle(m => m.Name == "Anna");
    }

    [Fact]
    public void SettingsPage_SuccessFeedback_ShouldRenderAsFloatingToast_AndDismissManually()
    {
        var (dbFactory, _, _) = SetupServices();
        using var _ = dbFactory;

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.Find("#settings-new-member-input").Should().NotBeNull());

        cut.Find("#settings-new-member-input").Input("Ebba");
        cut.Find(".settings-add-member-form").Submit();

        cut.WaitForAssertion(() =>
        {
            var toast = cut.Find(".settings-success-toast");
            toast.ClassList.Should().Contain("rb-feedback-floating");
            toast.ClassList.Should().Contain("rb-feedback-success");
            toast.GetAttribute("role").Should().Be("status");
            toast.GetAttribute("aria-live").Should().Be("polite");
            toast.TextContent.Should().Contain("Ebba");
            // Toast must not be inside the family card's normal flow
            cut.FindAll(".settings-family-card .settings-success-toast").Should().BeEmpty();
        });

        cut.Find(".settings-success-toast .rb-feedback-close").Click();
        cut.WaitForAssertion(() => cut.FindAll(".settings-success-toast").Should().BeEmpty());
    }

    [Fact]
    public async Task SettingsPage_WhenExternalClientChangesMembers_ShouldRefreshAutomatically()
    {
        var (dbFactory, notifier, _) = SetupServices();
        using var _ = dbFactory;

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.Find("#settings-new-member-input").Should().NotBeNull());

        var otherClientService = new FamilyMemberService(dbFactory, notifier);
        await otherClientService.CreateAsync("FrånAnnanKlient");

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("FrånAnnanKlient");
        });
    }

    [Fact]
    public void CalendarPage_ShouldNotRenderNotificationsButtonOrPushModal()
    {
        var dbFactory = new TestDbContextFactory();
        using var _ = dbFactory;

        var calendarNotifier = new CalendarNotifier();
        var calendarService = new CalendarService(dbFactory, calendarNotifier, NullLogger<CalendarService>.Instance);
        var pantryMatcher = new PantryIngredientMatcher();
        var generator = new WeeklyMenuGenerator(new SystemRandomProvider(), pantryMatcher);
        var weeklyMenuService = new WeeklyMenuService(dbFactory, generator, pantryMatcher, NullLogger<WeeklyMenuService>.Instance);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton<ILocalDateProvider>(new StubLocalDateProvider(new DateOnly(2026, 11, 18)));
        Services.AddSingleton(calendarNotifier);
        Services.AddSingleton(calendarService);
        Services.AddSingleton(new FamilyMemberService(dbFactory, new FamilyMemberNotifier(), calendarNotifier: calendarNotifier));
        Services.AddSingleton(weeklyMenuService);
        JSInterop.Mode = JSRuntimeMode.Loose;

        var cut = RenderComponent<CalendarPage>();

        cut.WaitForAssertion(() => cut.Find(".calendar-new-event-btn").Should().NotBeNull());
        cut.FindAll(".calendar-notifications-btn").Should().BeEmpty();
        cut.FindAll(".calendar-push-dialog").Should().BeEmpty();
    }

    [Fact]
    public void SettingsPage_AppearanceSection_ShouldDefaultToSystem_AndSupportImmediateLightDarkAndSystemSelection()
    {
        var (dbFactory, _, _) = SetupServices();
        using var _ = dbFactory;

        JSInterop.Setup<AppThemeService.ThemeStateJsDto>("phew.getThemeState")
            .SetResult(new AppThemeService.ThemeStateJsDto { Preference = "system", Resolved = "dark" });
        JSInterop.Setup<AppThemeService.ThemeStateJsDto>("phew.setThemePreference", "light")
            .SetResult(new AppThemeService.ThemeStateJsDto { Preference = "light", Resolved = "light" });
        JSInterop.Setup<AppThemeService.ThemeStateJsDto>("phew.setThemePreference", "dark")
            .SetResult(new AppThemeService.ThemeStateJsDto { Preference = "dark", Resolved = "dark" });
        JSInterop.Setup<AppThemeService.ThemeStateJsDto>("phew.setThemePreference", "system")
            .SetResult(new AppThemeService.ThemeStateJsDto { Preference = "system", Resolved = "light" });

        var themeService = Services.GetRequiredService<AppThemeService>();
        var cut = RenderComponent<SettingsPage>();

        cut.WaitForAssertion(() =>
        {
            var appearanceCard = cut.Find(".settings-appearance-card");
            appearanceCard.TextContent.Should().Contain("Utseende");
            appearanceCard.TextContent.Should().Contain("Välj hur PHEW! ska se ut på den här enheten.");

            var radioGroup = appearanceCard.QuerySelector("[role='radiogroup']");
            radioGroup.Should().NotBeNull();

            var lightBtn = cut.Find("#settings-theme-light-btn");
            var darkBtn = cut.Find("#settings-theme-dark-btn");
            var systemBtn = cut.Find("#settings-theme-system-btn");

            lightBtn.TextContent.Should().Contain("Ljust");
            darkBtn.TextContent.Should().Contain("Mörkt");
            systemBtn.TextContent.Should().Contain("System");

            // Default is System
            systemBtn.GetAttribute("aria-checked").Should().Be("true");
            systemBtn.ClassList.Should().Contain("is-selected");
            lightBtn.GetAttribute("aria-checked").Should().Be("false");
            darkBtn.GetAttribute("aria-checked").Should().Be("false");

            // B11: Each theme option renders a miniature application window preview (header, card, text lines, primary green action)
            foreach (var btn in new[] { lightBtn, darkBtn, systemBtn })
            {
                btn.QuerySelector(".settings-theme-preview-header").Should().NotBeNull();
                btn.QuerySelector(".settings-theme-preview-card").Should().NotBeNull();
                btn.QuerySelectorAll(".settings-theme-preview-line").Should().HaveCount(2);
                btn.QuerySelector(".settings-theme-preview-action").Should().NotBeNull();
            }

            // B12: Understated "Om PHEW!" section at the bottom of Settings
            var aboutCard = cut.Find(".settings-about-card");
            aboutCard.TextContent.Should().Contain("Om PHEW!");
            aboutCard.TextContent.Should().Contain("Family life, sorted.");
            var aboutLogo = aboutCard.QuerySelector("img.settings-about-logo");
            aboutLogo.Should().NotBeNull();
            aboutLogo!.GetAttribute("src").Should().Be("/phew-logo.webp");
        });

        // 1. Select Light ("Ljust")
        cut.Find("#settings-theme-light-btn").Click();
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Light);
            themeService.ResolvedTheme.Should().Be("light");
            themeService.FluentMode.Should().Be(DesignThemeModes.Light);

            cut.Find("#settings-theme-light-btn").GetAttribute("aria-checked").Should().Be("true");
            cut.Find("#settings-theme-light-btn").ClassList.Should().Contain("is-selected");
            cut.Find("#settings-theme-system-btn").GetAttribute("aria-checked").Should().Be("false");
        });

        // 2. Select Dark ("Mörkt")
        cut.Find("#settings-theme-dark-btn").Click();
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Dark);
            themeService.ResolvedTheme.Should().Be("dark");
            themeService.FluentMode.Should().Be(DesignThemeModes.Dark);

            cut.Find("#settings-theme-dark-btn").GetAttribute("aria-checked").Should().Be("true");
            cut.Find("#settings-theme-dark-btn").ClassList.Should().Contain("is-selected");
            cut.Find("#settings-theme-light-btn").GetAttribute("aria-checked").Should().Be("false");
        });

        // 3. Select System ("System")
        cut.Find("#settings-theme-system-btn").Click();
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.System);
            themeService.ResolvedTheme.Should().Be("light");
            themeService.FluentMode.Should().Be(DesignThemeModes.Light);

            cut.Find("#settings-theme-system-btn").GetAttribute("aria-checked").Should().Be("true");
            cut.Find("#settings-theme-system-btn").ClassList.Should().Contain("is-selected");
            cut.Find("#settings-theme-dark-btn").GetAttribute("aria-checked").Should().Be("false");
        });
    }

    [Fact]
    public void SettingsPage_AppearanceSection_ShouldSupportKeyboardArrowAndHomeEndNavigation()
    {
        var (dbFactory, _, _) = SetupServices();
        using var _ = dbFactory;

        var themeService = Services.GetRequiredService<AppThemeService>();
        var cut = RenderComponent<SettingsPage>();

        // Start on System (default) -> ArrowRight wraps to Light
        cut.Find("#settings-theme-system-btn").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Light);
            cut.Find("#settings-theme-light-btn").GetAttribute("aria-checked").Should().Be("true");
            cut.Find("#settings-theme-light-btn").GetAttribute("tabindex").Should().Be("0");
            cut.Find("#settings-theme-system-btn").GetAttribute("tabindex").Should().Be("-1");
        });

        // ArrowRight from Light -> Dark
        cut.Find("#settings-theme-light-btn").KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Dark);
            cut.Find("#settings-theme-dark-btn").GetAttribute("aria-checked").Should().Be("true");
        });

        // ArrowLeft from Dark -> Light
        cut.Find("#settings-theme-dark-btn").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Light);
            cut.Find("#settings-theme-light-btn").GetAttribute("aria-checked").Should().Be("true");
        });

        // End -> System
        cut.Find("#settings-theme-light-btn").KeyDown(new KeyboardEventArgs { Key = "End" });
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.System);
            cut.Find("#settings-theme-system-btn").GetAttribute("aria-checked").Should().Be("true");
        });

        // Home -> Light
        cut.Find("#settings-theme-system-btn").KeyDown(new KeyboardEventArgs { Key = "Home" });
        cut.WaitForAssertion(() =>
        {
            themeService.Preference.Should().Be(ThemePreference.Light);
            cut.Find("#settings-theme-light-btn").GetAttribute("aria-checked").Should().Be("true");
        });
    }

    [Theory]
    [InlineData(null, "dark", ThemePreference.System, "dark", DesignThemeModes.Dark)]
    [InlineData("", "light", ThemePreference.System, "light", DesignThemeModes.Light)]
    [InlineData("invalid-value", "light", ThemePreference.System, "light", DesignThemeModes.Light)]
    [InlineData("LIGHT", "dark", ThemePreference.Light, "light", DesignThemeModes.Light)]
    [InlineData("dark", "light", ThemePreference.Dark, "dark", DesignThemeModes.Dark)]
    [InlineData("system", "light", ThemePreference.System, "light", DesignThemeModes.Light)]
    [InlineData("system", "dark", ThemePreference.System, "dark", DesignThemeModes.Dark)]
    public void AppThemeService_ShouldNormalizeMissingInvalidAndExplicitPreferences_AndRespectLiveOsChanges(
        string? rawPreference,
        string? rawResolved,
        ThemePreference expectedPreference,
        string expectedResolved,
        DesignThemeModes expectedFluentMode)
    {
        var service = new AppThemeService();
        service.UpdateFromClient(rawPreference, rawResolved);

        service.Preference.Should().Be(expectedPreference);
        service.ResolvedTheme.Should().Be(expectedResolved);
        service.FluentMode.Should().Be(expectedFluentMode);
        service.SystemBarColor.Should().Be(expectedResolved == "light" ? "#FFFFFF" : "#000000");

        // When explicit Light or Dark is selected, an OS preference mismatch never overrides the explicit choice
        if (expectedPreference == ThemePreference.Light)
        {
            service.UpdateFromClient("light", "dark");
            service.ResolvedTheme.Should().Be("light");
            service.FluentMode.Should().Be(DesignThemeModes.Light);
            service.SystemBarColor.Should().Be("#FFFFFF");
        }
        else if (expectedPreference == ThemePreference.Dark)
        {
            service.UpdateFromClient("dark", "light");
            service.ResolvedTheme.Should().Be("dark");
            service.FluentMode.Should().Be(DesignThemeModes.Dark);
            service.SystemBarColor.Should().Be("#000000");
        }
    }

    private sealed class ControllableColorFamilyMemberService : FamilyMemberService
    {
        private readonly TaskCompletionSource<bool>? _gate;

        public bool ShouldFailColorUpdate { get; set; }
        public int UpdateColorCallCount { get; private set; }

        public ControllableColorFamilyMemberService(
            IDbContextFactory<AppDbContext> dbFactory,
            FamilyMemberNotifier notifier,
            TaskCompletionSource<bool>? gate = null)
            : base(dbFactory, notifier)
        {
            _gate = gate;
        }

        public override async Task<FamilyMember> UpdateColorAsync(
            int id,
            string colorKey,
            CancellationToken cancellationToken = default)
        {
            UpdateColorCallCount++;
            if (_gate != null)
            {
                await _gate.Task;
            }

            if (ShouldFailColorUpdate)
            {
                throw new InvalidOperationException("Simulated database failure");
            }

            return await base.UpdateColorAsync(id, colorKey, cancellationToken);
        }
    }

    [Fact]
    public async Task SettingsPage_ColorPicker_ShouldExpandInline_OnlyOneAtATime_PersistAndCollapse_AndHandleEscapeAndUnchanged()
    {
        var (dbFactory, notifier, service) = SetupServices();
        using var _ = dbFactory;

        var anna = await service.CreateAsync("Anna");
        var erik = await service.CreateAsync("Erik");

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(2));

        // Instruction text and member color dots
        cut.Markup.Should().Contain("Tryck på en färg för att ändra den.");
        var rows = cut.FindAll(".settings-member-row").ToList();
        rows[0].QuerySelector(".family-member-color-dot")!.GetAttribute("data-color-key").Should().Be("sage");
        rows[1].QuerySelector(".family-member-color-dot")!.GetAttribute("data-color-key").Should().Be("lavender");

        // Open Anna's picker
        var annaToggle = cut.Find($"#settings-member-color-btn-{anna.Id}");
        annaToggle.GetAttribute("aria-label").Should().Be("Ändra färg för Anna");
        annaToggle.GetAttribute("aria-expanded").Should().Be("false");
        annaToggle.Click();

        cut.WaitForAssertion(() =>
        {
            cut.Find($"#settings-member-color-btn-{anna.Id}").GetAttribute("aria-expanded").Should().Be("true");
            var picker = cut.Find($"#settings-member-color-picker-{anna.Id}");
            picker.TextContent.Should().Contain("Välj färg för Anna");
            picker.TextContent.Should().Contain("Ditt färgval sparas direkt.");
            picker.QuerySelectorAll(".settings-color-option").Should().HaveCount(12);
            picker.QuerySelector(".settings-color-option[data-color-option='sage']")!
                .GetAttribute("aria-pressed").Should().Be("true");
        });

        // Opening Erik's picker closes Anna's picker
        cut.Find($"#settings-member-color-btn-{erik.Id}").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll($"#settings-member-color-picker-{anna.Id}").Should().BeEmpty();
            cut.Find($"#settings-member-color-picker-{erik.Id}").Should().NotBeNull();
            cut.Find($"#settings-member-color-btn-{anna.Id}").GetAttribute("aria-expanded").Should().Be("false");
            cut.Find($"#settings-member-color-btn-{erik.Id}").GetAttribute("aria-expanded").Should().Be("true");
        });

        // Pressing Escape closes Erik's picker without changing saved color
        cut.Find($"#settings-member-color-picker-{erik.Id}").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-color-picker").Should().BeEmpty();
            cut.Find($"#settings-member-color-btn-{erik.Id}").GetAttribute("aria-expanded").Should().Be("false");
        });
        (await service.GetAllAsync()).Single(m => m.Id == erik.Id).ColorKey.Should().Be("lavender");

        // Re-open Anna's picker and click already-selected color -> collapses without write/notification
        var versionBefore = notifier.Version;
        cut.Find($"#settings-member-color-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-color-picker-{anna.Id} .settings-color-option[data-color-option='sage']").Click();
        cut.WaitForAssertion(() => cut.FindAll(".settings-color-picker").Should().BeEmpty());
        notifier.Version.Should().Be(versionBefore);

        // Open Anna's picker and select Turquoise -> persists and collapses
        cut.Find($"#settings-member-color-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-color-picker-{anna.Id} .settings-color-option[data-color-option='turquoise']").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-color-picker").Should().BeEmpty();
            var updatedAnnaDot = cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .family-member-color-dot");
            updatedAnnaDot.GetAttribute("data-color-key").Should().Be("turquoise");
        });
        (await service.GetAllAsync()).Single(m => m.Id == anna.Id).ColorKey.Should().Be("turquoise");
    }

    [Fact]
    public async Task SettingsPage_ColorPicker_WhenSaveFails_ShouldPreserveColorKeepPickerOpenAndAllowRetry()
    {
        var dbFactory = new TestDbContextFactory();
        using var _ = dbFactory;
        var notifier = new FamilyMemberNotifier();
        var controllableService = new ControllableColorFamilyMemberService(dbFactory, notifier)
        {
            ShouldFailColorUpdate = true
        };

        Services.AddFluentUIComponents();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton(notifier);
        Services.AddSingleton<FamilyMemberService>(controllableService);
        Services.AddSingleton<IVapidKeyProvider>(new StubVapidKeyProvider());
        Services.AddSingleton<IWebPushClient>(new StubWebPushClient());
        Services.AddSingleton<PushSubscriptionService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        var anna = await controllableService.CreateAsync("Anna");
        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(1));

        cut.Find($"#settings-member-color-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-color-picker-{anna.Id} .settings-color-option[data-color-option='rose']").Click();

        cut.WaitForAssertion(() =>
        {
            var picker = cut.Find($"#settings-member-color-picker-{anna.Id}");
            var alert = picker.QuerySelector(".settings-color-picker-error[role='alert']");
            alert.Should().NotBeNull();
            alert!.TextContent.Should().Contain("Färgen kunde inte sparas. Försök igen.");
            alert.TextContent.Should().NotContain("Simulated database failure");
        });

        // Color remains unchanged
        cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .family-member-color-dot")
            .GetAttribute("data-color-key").Should().Be("sage");

        // Retry succeeds when backend recovers
        controllableService.ShouldFailColorUpdate = false;
        cut.Find($"#settings-member-color-picker-{anna.Id} .settings-color-option[data-color-option='rose']").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-color-picker").Should().BeEmpty();
            cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .family-member-color-dot")
                .GetAttribute("data-color-key").Should().Be("rose");
        });
    }

    [Fact]
    public async Task SettingsPage_ColorPicker_RapidRepeatedTaps_ShouldNotSubmitDuplicateWrites()
    {
        var dbFactory = new TestDbContextFactory();
        using var _ = dbFactory;
        var notifier = new FamilyMemberNotifier();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controllableService = new ControllableColorFamilyMemberService(dbFactory, notifier, gate);

        Services.AddFluentUIComponents();
        Services.AddScoped<AppThemeService>();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(dbFactory);
        Services.AddSingleton(notifier);
        Services.AddSingleton<FamilyMemberService>(controllableService);
        Services.AddSingleton<IVapidKeyProvider>(new StubVapidKeyProvider());
        Services.AddSingleton<IWebPushClient>(new StubWebPushClient());
        Services.AddSingleton<PushSubscriptionService>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        var anna = await controllableService.CreateAsync("Anna");
        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(1));

        cut.Find($"#settings-member-color-btn-{anna.Id}").Click();
        var firstOption = cut.Find($"#settings-member-color-picker-{anna.Id} .settings-color-option[data-color-option='ochre']");
        var firstTask = cut.InvokeAsync(() => firstOption.Click());
        var secondTask = cut.InvokeAsync(() => firstOption.Click());

        gate.SetResult(true);
        await Task.WhenAll(firstTask, secondTask);

        controllableService.UpdateColorCallCount.Should().Be(1);
        cut.WaitForAssertion(() => cut.FindAll(".settings-color-picker").Should().BeEmpty());
    }
}
