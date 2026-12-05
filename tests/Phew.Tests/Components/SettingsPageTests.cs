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

        // Collapsed row exposes a single edit button; separate color and delete buttons are absent
        cut.FindAll(".settings-member-color-btn").Should().BeEmpty();
        cut.FindAll(".settings-member-delete-btn").Should().BeEmpty();
        cut.Markup.Should().NotContain("Tryck på en färg för att ändra den.");

        var editBtn = cut.Find(".settings-member-edit-btn");
        editBtn.GetAttribute("aria-label").Should().Be("Redigera Erik");
        editBtn.GetAttribute("title").Should().Be("Redigera Erik");
        editBtn.GetAttribute("aria-expanded").Should().Be("false");

        // Open unified inline editor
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
            cut.FindAll(".settings-member-editor").Should().BeEmpty();
        });

        // Permanent delete confirmation dialog is inside the expanded editor
        var beatriceRow = cut.FindAll(".settings-member-row").Last();
        beatriceRow.QuerySelector(".settings-member-edit-btn")!.Click();
        cut.WaitForAssertion(() => cut.Find(".settings-editor-delete-btn").Should().NotBeNull());
        cut.Find(".settings-editor-delete-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom").Should().NotBeNull());

        var dialogText = cut.Find(".modal-dialog-custom").TextContent;
        dialogText.Should().Contain("permanent");
        dialogText.Should().Contain("kalenderhändelser");
        dialogText.Should().Contain("receptbetyg");
        dialogText.Should().Contain("finns kvar");
        dialogText.Should().Contain("säkerhetskopia");

        // Cancel keeps Beatrice and keeps the editor open
        cut.Find(".modal-dialog-custom button.btn-secondary-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".modal-dialog-custom").Should().BeEmpty();
            cut.FindAll(".settings-member-editor").Should().ContainSingle();
        });
        (await service.GetAllAsync(includeInactive: true)).Should().HaveCount(2);

        // Confirm permanently removes Beatrice and closes editor
        cut.Find(".settings-editor-delete-btn").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom button.btn-danger-custom").Should().NotBeNull());
        cut.Find(".modal-dialog-custom button.btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            var names = cut.FindAll(".settings-member-row .settings-member-name")
                .Select(el => el.TextContent.Trim())
                .ToList();
            names.Should().Equal("Anna");
            cut.FindAll(".settings-member-editor").Should().BeEmpty();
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

    private sealed class ControllableMemberService : FamilyMemberService
    {
        private readonly TaskCompletionSource<bool>? _gate;

        public bool ShouldFailUpdate { get; set; }
        public int UpdateCallCount { get; private set; }

        public ControllableMemberService(
            IDbContextFactory<AppDbContext> dbFactory,
            FamilyMemberNotifier notifier,
            TaskCompletionSource<bool>? gate = null)
            : base(dbFactory, notifier)
        {
            _gate = gate;
        }

        public override async Task<FamilyMember> UpdateAsync(
            int id,
            string name,
            string colorKey,
            string? expectedOriginalName = null,
            string? expectedOriginalColorKey = null,
            CancellationToken cancellationToken = default)
        {
            UpdateCallCount++;
            if (_gate != null)
            {
                await _gate.Task;
            }

            if (ShouldFailUpdate)
            {
                throw new TimeoutException("Simulated database failure");
            }

            return await base.UpdateAsync(
                id,
                name,
                colorKey,
                expectedOriginalName,
                expectedOriginalColorKey,
                cancellationToken);
        }
    }

    [Fact]
    public async Task SettingsPage_UnifiedEditor_ShouldDraftChangesWithoutSaving_ClearDirtyOnRevert_AndSaveOrCancel()
    {
        var (dbFactory, notifier, service) = SetupServices();
        using var _ = dbFactory;

        var anna = await service.CreateAsync("Anna");
        var erik = await service.CreateAsync("Erik");

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(2));

        // Open Anna's editor
        var annaToggle = cut.Find($"#settings-member-edit-btn-{anna.Id}");
        annaToggle.Click();

        cut.WaitForAssertion(() =>
        {
            var editor = cut.Find($"#settings-member-editor-{anna.Id}");
            editor.TextContent.Should().Contain("Namn");
            editor.TextContent.Should().Contain("Personlig färg");
            editor.TextContent.Should().Contain("Avbryt");
            editor.TextContent.Should().Contain("Spara");
            editor.TextContent.Should().Contain("Ta bort familjemedlem");
            editor.TextContent.Should().NotContain("Ditt färgval sparas direkt.");
            cut.Find($"#settings-member-name-input-{anna.Id}").GetAttribute("value").Should().Be("Anna");
            editor.QuerySelector(".settings-color-option[data-color-option='sage']")!
                .GetAttribute("aria-pressed").Should().Be("true");
            cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeTrue();
        });

        // Selecting a draft color does NOT persist, notify, or close editor
        var versionBefore = notifier.Version;
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='turquoise']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find($"#settings-member-editor-{anna.Id}").Should().NotBeNull();
            cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='turquoise']")
                .GetAttribute("aria-pressed").Should().Be("true");
            cut.Find(".settings-family-card").GetAttribute("data-phew-unsaved").Should().Be("true");
            cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeFalse();
            cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .family-member-color-dot")
                .GetAttribute("data-color-key").Should().Be("sage");
        });
        notifier.Version.Should().Be(versionBefore);

        // Returning to original color clears dirty state and disables Save
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='sage']").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find(".settings-family-card").HasAttribute("data-phew-unsaved").Should().BeFalse();
            cut.Find(".settings-editor-save-btn").HasAttribute("disabled").Should().BeTrue();
        });

        // Clean switch to Erik works immediately without confirmation
        cut.Find($"#settings-member-edit-btn-{erik.Id}").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll($"#settings-member-editor-{anna.Id}").Should().BeEmpty();
            cut.Find($"#settings-member-editor-{erik.Id}").Should().NotBeNull();
        });

        // Escape on clean editor closes immediately
        cut.Find($"#settings-member-editor-{erik.Id}").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-editor").Should().BeEmpty());

        // Edit Anna: change both name and color, then Cancel -> discards without confirmation
        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-name-input-{anna.Id}").Input("Anna-Temp");
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='rose']").Click();
        cut.Find($"#settings-member-editor-{anna.Id} .settings-editor-cancel-btn").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-member-editor").Should().BeEmpty();
            cut.FindAll(".modal-dialog-custom").Should().BeEmpty();
        });
        var reloadedAnna = (await service.GetAllAsync()).Single(m => m.Id == anna.Id);
        reloadedAnna.Name.Should().Be("Anna");
        reloadedAnna.ColorKey.Should().Be("sage");

        // Edit Anna again: change both name and color, then Save -> atomic update & collapses
        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-name-input-{anna.Id}").Input("Anneli");
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='turquoise']").Click();
        cut.Find($"#settings-member-editor-{anna.Id} .settings-member-edit-form").Submit();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-member-editor").Should().BeEmpty();
            var row = cut.Find($".settings-member-row[data-member-id='{anna.Id}']");
            row.QuerySelector(".settings-member-name")!.TextContent.Should().Be("Anneli");
            row.QuerySelector(".family-member-color-dot")!.GetAttribute("data-color-key").Should().Be("turquoise");
        });
    }

    [Fact]
    public async Task SettingsPage_UnifiedEditor_DirtySwitchProtection_AndExternalRefreshPreservesDraft()
    {
        var (dbFactory, _, service) = SetupServices();
        using var _ = dbFactory;

        var anna = await service.CreateAsync("Anna");
        var erik = await service.CreateAsync("Erik");

        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(2));

        // Open Anna and make dirty
        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-name-input-{anna.Id}").Input("Anna-Utkast");
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='ochre']").Click();

        // External refresh (e.g. another session) must NOT overwrite Anna's active local draft
        await service.CreateAsync("Lisa");
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(3));
        cut.Find($"#settings-member-name-input-{anna.Id}").GetAttribute("value").Should().Be("Anna-Utkast");
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='ochre']")
            .GetAttribute("aria-pressed").Should().Be("true");

        // Attempting to switch to Erik prompts dirty-draft confirmation
        cut.Find($"#settings-member-edit-btn-{erik.Id}").Click();
        cut.WaitForAssertion(() =>
        {
            var dialog = cut.Find(".modal-dialog-custom");
            dialog.TextContent.Should().Contain("Vill du lämna redigeringen?");
            dialog.TextContent.Should().Contain("Dina osparade ändringar försvinner.");
        });

        // "Fortsätt redigera" keeps Anna's draft
        cut.Find(".modal-dialog-custom button.btn-secondary-custom").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".modal-dialog-custom").Should().BeEmpty();
            cut.Find($"#settings-member-editor-{anna.Id}").Should().NotBeNull();
            cut.Find($"#settings-member-name-input-{anna.Id}").GetAttribute("value").Should().Be("Anna-Utkast");
        });

        // Try switching again and choose "Lämna utan att spara" -> opens Erik's editor
        cut.Find($"#settings-member-edit-btn-{erik.Id}").Click();
        cut.WaitForAssertion(() => cut.Find(".modal-dialog-custom button.btn-danger-custom").Should().NotBeNull());
        cut.Find(".modal-dialog-custom button.btn-danger-custom").Click();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll($"#settings-member-editor-{anna.Id}").Should().BeEmpty();
            cut.Find($"#settings-member-editor-{erik.Id}").Should().NotBeNull();
        });
    }

    [Fact]
    public async Task SettingsPage_UnifiedEditor_WhenSaveFails_ShouldPreserveDraftAndAllowRetry_AndPreventConcurrentSaves()
    {
        var dbFactory = new TestDbContextFactory();
        using var _ = dbFactory;
        var notifier = new FamilyMemberNotifier();
        var controllableService = new ControllableMemberService(dbFactory, notifier)
        {
            ShouldFailUpdate = true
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

        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-name-input-{anna.Id}").Input("Anna-Ny");
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='rose']").Click();
        cut.Find($"#settings-member-editor-{anna.Id} .settings-member-edit-form").Submit();

        cut.WaitForAssertion(() =>
        {
            var err = cut.Find($"#settings-member-editor-{anna.Id} .settings-inline-error");
            err.TextContent.Should().Contain("Familjemedlemmen kunde inte sparas. Försök igen.");
            err.TextContent.Should().NotContain("Simulated database failure");
            cut.Find($"#settings-member-name-input-{anna.Id}").GetAttribute("value").Should().Be("Anna-Ny");
            cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='rose']")
                .GetAttribute("aria-pressed").Should().Be("true");
            cut.Find(".settings-family-card").GetAttribute("data-phew-unsaved").Should().Be("true");
        });

        // Retry succeeds
        controllableService.ShouldFailUpdate = false;
        cut.Find($"#settings-member-editor-{anna.Id} .settings-member-edit-form").Submit();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll(".settings-member-editor").Should().BeEmpty();
            cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .settings-member-name")
                .TextContent.Should().Be("Anna-Ny");
            cut.Find($".settings-member-row[data-member-id='{anna.Id}'] .family-member-color-dot")
                .GetAttribute("data-color-key").Should().Be("rose");
        });
    }

    [Fact]
    public async Task SettingsPage_UnifiedEditor_RapidRepeatedSubmit_ShouldNotDuplicateWrites()
    {
        var dbFactory = new TestDbContextFactory();
        using var _ = dbFactory;
        var notifier = new FamilyMemberNotifier();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controllableService = new ControllableMemberService(dbFactory, notifier, gate);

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

        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.Find($"#settings-member-editor-{anna.Id} .settings-color-option[data-color-option='ochre']").Click();

        var form = cut.Find($"#settings-member-editor-{anna.Id} .settings-member-edit-form");
        var t1 = cut.InvokeAsync(() => form.Submit());
        var t2 = cut.InvokeAsync(() => form.Submit());

        gate.SetResult(true);
        await Task.WhenAll(t1, t2);

        controllableService.UpdateCallCount.Should().Be(1);
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-editor").Should().BeEmpty());
    }

    [Fact]
    public async Task SettingsPage_UnifiedEditor_ExpandingAndCollapsing_ShouldKeepHeaderStructureAndStableCssPadding()
    {
        var (dbFactory, _, service) = SetupServices();
        using var _ = dbFactory;

        var anna = await service.CreateAsync("Anna");
        var cut = RenderComponent<SettingsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".settings-member-row").Should().HaveCount(1));

        // Verify app.css does not override .settings-member-row padding when .is-editing is applied
        var appCssPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Phew.Web", "wwwroot", "app.css"));
        var css = await File.ReadAllTextAsync(appCssPath);
        css.Should().NotContain(".settings-member-row.is-editing");

        // Header row remains the first child before and after expansion
        var row = cut.Find($".settings-member-row[data-member-id='{anna.Id}']");
        row.FirstElementChild!.ClassList.Should().Contain("settings-member-row-main");

        cut.Find($"#settings-member-edit-btn-{anna.Id}").Click();
        cut.WaitForAssertion(() =>
        {
            var expandedRow = cut.Find($".settings-member-row[data-member-id='{anna.Id}']");
            expandedRow.FirstElementChild!.ClassList.Should().Contain("settings-member-row-main");
            expandedRow.Children.Should().HaveCount(2);
            expandedRow.Children[1].ClassList.Should().Contain("settings-member-editor");
        });
    }
}
