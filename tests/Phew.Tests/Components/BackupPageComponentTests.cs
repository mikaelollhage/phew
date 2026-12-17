using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Models;

namespace Phew.Tests.Components;

public sealed class BackupPageComponentTests : TestContext
{
    private readonly TestHttpHandler _handler = new();

    public BackupPageComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();

        var httpClient = new HttpClient(_handler) { BaseAddress = new Uri("http://localhost/") };
        Services.AddSingleton(httpClient);
        Services.AddSingleton<ConnectivityService>();
        Services.AddSingleton<AdminClient>();
    }

    private static BackupOverviewDto CreateSampleOverview(RestoreJobStatusDto? activeRestore = null) => new()
    {
        LocalDestination = new DestinationStatusDto
        {
            DestinationId = "local",
            DisplayName = BackupStorageLabels.Local,
            IsConfigured = true,
            IsAvailable = true,
            VerifiedBackupCount = 4,
            StatusMessage = "Tillgänglig"
        },
        ExternalDestination = new DestinationStatusDto
        {
            DestinationId = "external",
            DisplayName = BackupStorageLabels.External,
            IsConfigured = true,
            IsAvailable = true,
            VerifiedBackupCount = 3,
            StatusMessage = "Tillgänglig"
        },
        Schedule = new BackupScheduleInfoDto
        {
            Enabled = true,
            ScheduleTime = "03:00",
            TimeZone = "Europe/Stockholm",
            NextRunUtc = new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero),
            LastBackupUtc = new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero),
            LastBackupSucceeded = true
        },
        RestorePoints =
        [
            new BackupRestorePointDto
            {
                BackupId = "20261217-020000-daily1",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero),
                SizeBytes = 42L * 1024 * 1024,
                Generation = BackupGeneration.Daily,
                Generations = [BackupGeneration.Daily],
                IsVerified = true,
                StorageLocation = BackupStorageLocation.Both,
                StorageLabel = BackupStorageLabels.Both
            },
            new BackupRestorePointDto
            {
                BackupId = "20261216-020000-daily2",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 16, 2, 0, 0, TimeSpan.Zero),
                SizeBytes = 41L * 1024 * 1024,
                Generation = BackupGeneration.Daily,
                Generations = [BackupGeneration.Daily],
                IsSafetyBackup = true,
                IsVerified = true,
                StorageLocation = BackupStorageLocation.Local,
                StorageLabel = BackupStorageLabels.Local
            },
            new BackupRestorePointDto
            {
                BackupId = "20261215-020000-corrupt",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 15, 2, 0, 0, TimeSpan.Zero),
                SizeBytes = 12L * 1024 * 1024,
                Generation = BackupGeneration.Daily,
                Generations = [BackupGeneration.Daily],
                IsVerified = false,
                VerificationError = "Kontrollsumman för 'database/phew.db' stämmer inte.",
                StorageLocation = BackupStorageLocation.Local,
                StorageLabel = BackupStorageLabels.Local
            },
            new BackupRestorePointDto
            {
                BackupId = "20261213-020000-weekly1",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 13, 2, 0, 0, TimeSpan.Zero),
                SizeBytes = 118L * 1024 * 1024,
                Generation = BackupGeneration.Weekly,
                Generations = [BackupGeneration.Daily, BackupGeneration.Weekly],
                IsVerified = true,
                StorageLocation = BackupStorageLocation.External,
                StorageLabel = BackupStorageLabels.External
            },
            new BackupRestorePointDto
            {
                BackupId = "20261201-020000-monthly1",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 2, 0, 0, TimeSpan.Zero),
                SizeBytes = 526L * 1024 * 1024,
                Generation = BackupGeneration.Monthly,
                Generations = [BackupGeneration.Daily, BackupGeneration.Monthly],
                IsVerified = true,
                StorageLocation = BackupStorageLocation.Both,
                StorageLabel = BackupStorageLabels.Both
            }
        ],
        ActiveRestore = activeRestore
    };

    [Fact]
    public void RendersGroupedRestorePoints_WithCorrectStorageLabels_Counters_AndNoRedundantCategoryBadges()
    {
        _handler.MapGet("/api/v1/backups", () => CreateSampleOverview());

        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() => cut.Find("[data-testid='verified-count-pill']").TextContent.Should().Contain("4 tillgängliga"));

        var markup = cut.Markup;
        markup.Should().Contain("Dagliga säkerhetskopior");
        markup.Should().Contain("Veckovisa säkerhetskopior");
        markup.Should().Contain("Månatliga säkerhetskopior");
        markup.Should().Contain("Lokal lagring");
        markup.Should().Contain("Extern lagring");
        markup.Should().Contain("Lokal + extern");
        markup.Should().NotContain("Båda");

        // Never expose vendor/protocol names in user-facing UI
        markup.Should().NotContainEquivalentOf("Synology");
        markup.Should().NotContainEquivalentOf("QNAP");
        markup.Should().NotContainEquivalentOf("SMB");

        // Counters reflect actual retained category membership (including overlaps):
        // 4 verified backups all belong to Daily; 1 belongs to Weekly; 1 belongs to Monthly.
        cut.Find("[data-testid='retention-counter-Dagliga säkerhetskopior']").TextContent.Trim().Should().Be("4 av 7");
        cut.Find("[data-testid='retention-counter-Veckovisa säkerhetskopior']").TextContent.Trim().Should().Be("1 av 4");
        cut.Find("[data-testid='retention-counter-Månatliga säkerhetskopior']").TextContent.Trim().Should().Be("1 av 6");

        // Each unique restore point card is displayed only once (under longest applicable category)
        cut.FindAll("[data-backup-id='20261213-020000-weekly1']").Should().HaveCount(1);
        cut.FindAll("[data-backup-id='20261201-020000-monthly1']").Should().HaveCount(1);

        // Redundant category badges are removed from cards, while safety-backup label is preserved
        var cards = cut.FindAll(".backup-point-card");
        cards.Should().OnlyContain(c => !c.TextContent.Contains("Daglig") && !c.TextContent.Contains("Veckovis") && !c.TextContent.Contains("Månatlig"));
        cut.Find("[data-backup-id='20261216-020000-daily2']").TextContent.Should().Contain("Före återställning");

        // Unverified/damaged backup is clearly marked and disabled (not selectable)
        var damagedCard = cut.Find("[data-backup-id='20261215-020000-corrupt']");
        damagedCard.HasAttribute("disabled").Should().BeTrue();
        damagedCard.TextContent.Should().Contain("Ej verifierad");
    }

    [Fact]
    public void AlwaysDisplaysAllThreeSectionHeadings_WithSwedishEmptyStates_WhenNoBackupsExist()
    {
        var emptyOverview = CreateSampleOverview();
        emptyOverview.RestorePoints.Clear();
        emptyOverview.Schedule.DailyRetentionCount = 7;
        emptyOverview.Schedule.WeeklyRetentionCount = 4;
        emptyOverview.Schedule.MonthlyRetentionCount = 6;
        _handler.MapGet("/api/v1/backups", () => emptyOverview);

        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() => cut.Find("[data-testid='verified-count-pill']").TextContent.Should().Contain("0 tillgängliga"));

        var groupTitles = cut.FindAll(".backup-group")
            .Select(e => e.GetAttribute("data-group-title"))
            .ToList();
        groupTitles.Should().Equal(
            "Dagliga säkerhetskopior",
            "Veckovisa säkerhetskopior",
            "Månatliga säkerhetskopior");

        cut.Markup.Should().Contain("Inga dagliga säkerhetskopior ännu.");
        cut.Markup.Should().Contain("Inga veckovisa säkerhetskopior ännu.");
        cut.Markup.Should().Contain("Inga månatliga säkerhetskopior ännu.");
        cut.Find("[data-testid='retention-counter-Dagliga säkerhetskopior']").TextContent.Trim().Should().Be("0 av 7");
        cut.Find("[data-testid='retention-counter-Veckovisa säkerhetskopior']").TextContent.Trim().Should().Be("0 av 4");
        cut.Find("[data-testid='retention-counter-Månatliga säkerhetskopior']").TextContent.Trim().Should().Be("0 av 6");
    }

    [Fact]
    public void ManualBackupAtBothDestinations_ShowsUpdatedSwedishSuccessMessage()
    {
        _handler.MapGet("/api/v1/backups", () => CreateSampleOverview());
        _handler.MapPost("/api/v1/backups/run", () => new BackupRunResultDto
        {
            Success = true,
            BackupId = "20261217-220000-manual",
            StoredAt = BackupStorageLocation.Both,
            StorageLabel = BackupStorageLabels.Both
        });

        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() => cut.Find("[data-testid='manual-backup-btn']").Should().NotBeNull());

        cut.Find("[data-testid='manual-backup-btn']").Click();
        cut.WaitForAssertion(() =>
            cut.Markup.Should().Contain("Säkerhetskopian har skapats och verifierats både lokalt och externt."));
    }

    [Fact]
    public void SelectingBackup_OpensConfirmationDialog_AndStartsRestoreOnlyAfterExplicitConfirm()
    {
        var restoreStarted = false;
        _handler.MapGet("/api/v1/backups", () => CreateSampleOverview());
        _handler.MapPost("/api/v1/backups/20261217-020000-daily1/restore", () =>
        {
            restoreStarted = true;
            return new RestoreJobStatusDto
            {
                OperationId = "op-1",
                BackupId = "20261217-020000-daily1",
                BackupCreatedAtUtc = new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero),
                BackupStorageLabel = BackupStorageLabels.Both,
                State = RestoreOperationState.Succeeded,
                CompletedStages = 6,
                TotalStages = 6,
                CurrentStageTitle = "Återställning slutförd",
                RecoveryStatusMessage = "PHEW! har återställts och verifierats.",
                Stages =
                [
                    new() { Order = 1, Key = "verify_backup", Title = "Verifierar säkerhetskopian", State = RestoreStageState.Completed },
                    new() { Order = 2, Key = "safety_backup", Title = "Skapar säkerhetskopia av nuvarande data", State = RestoreStageState.Completed },
                    new() { Order = 3, Key = "stage_files", Title = "Förbereder databas och filer", State = RestoreStageState.Completed },
                    new() { Order = 4, Key = "restore_data", Title = "Återställer databas och filer", State = RestoreStageState.Completed },
                    new() { Order = 5, Key = "verify_restored", Title = "Kontrollerar återställd data", State = RestoreStageState.Completed },
                    new() { Order = 6, Key = "reinitialize", Title = "Slutför och laddar om PHEW!", State = RestoreStageState.Completed }
                ]
            };
        });

        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() => cut.Find("[data-backup-id='20261217-020000-daily1']").Should().NotBeNull());

        // Selecting a backup must NOT start restoration
        cut.Find("[data-backup-id='20261217-020000-daily1']").Click();
        restoreStarted.Should().BeFalse();
        cut.FindAll("[data-testid='restore-confirm-dialog']").Should().BeEmpty();

        // Clicking "Återställ vald" opens the confirmation dialog
        cut.Find("[data-testid='open-restore-confirm-btn']").Click();
        var dialog = cut.Find("[data-testid='restore-confirm-dialog']");
        dialog.TextContent.Should().Contain("Återställ säkerhetskopia?");
        dialog.TextContent.Should().Contain("Verifierad");
        dialog.TextContent.Should().Contain("Lokal + extern");
        dialog.TextContent.Should().Contain("Data som tillkommit eller ändrats efter denna tidpunkt kommer att ersättas.");
        dialog.TextContent.Should().Contain("extra säkerhetskopia av nuvarande data");
        restoreStarted.Should().BeFalse();

        // Explicit confirmation starts restoration and shows completion state
        cut.Find("[data-testid='confirm-restore-btn']").Click();
        cut.WaitForAssertion(() =>
        {
            restoreStarted.Should().BeTrue();
            cut.Find("[data-testid='restore-progress-view']").Should().NotBeNull();
            cut.Find("[data-testid='restore-stage-counter']").TextContent.Should().Contain("6 av 6 steg");
            cut.Find("[data-testid='restore-success-banner']").TextContent.Should().Contain("Återställningen lyckades");
        });
    }

    [Fact]
    public void ReconnectingToRunningRestore_DisplaysStageProgressWithoutFabricatedPercentages()
    {
        var runningJob = new RestoreJobStatusDto
        {
            OperationId = "op-live",
            BackupId = "20261217-020000-daily1",
            BackupCreatedAtUtc = new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero),
            BackupStorageLabel = BackupStorageLabels.Both,
            State = RestoreOperationState.Running,
            CompletedStages = 2,
            TotalStages = 6,
            CurrentStageTitle = "Förbereder databas och filer",
            Stages =
            [
                new() { Order = 1, Key = "verify_backup", Title = "Verifierar säkerhetskopian", State = RestoreStageState.Completed },
                new() { Order = 2, Key = "safety_backup", Title = "Skapar säkerhetskopia av nuvarande data", State = RestoreStageState.Completed },
                new() { Order = 3, Key = "stage_files", Title = "Förbereder databas och filer", State = RestoreStageState.InProgress },
                new() { Order = 4, Key = "restore_data", Title = "Återställer databas och filer", State = RestoreStageState.Pending },
                new() { Order = 5, Key = "verify_restored", Title = "Kontrollerar återställd data", State = RestoreStageState.Pending },
                new() { Order = 6, Key = "reinitialize", Title = "Slutför och laddar om PHEW!", State = RestoreStageState.Pending }
            ]
        };

        _handler.MapGet("/api/v1/backups", () => CreateSampleOverview(activeRestore: runningJob));
        _handler.MapGet("/api/v1/backups/restore/status", () => runningJob);

        var cut = RenderComponent<BackupPage>();
        cut.WaitForAssertion(() =>
        {
            var view = cut.Find("[data-testid='restore-progress-view']");
            view.TextContent.Should().Contain("Återställer PHEW!");
            view.TextContent.Should().Contain("Pågår");
            view.TextContent.Should().Contain("2 av 6 steg");
            view.TextContent.Should().Contain("Processen fortsätter även om du lämnar sidan.");
            view.TextContent.Should().NotContain("%");
        });
    }

    [Fact]
    public void CssSupportsBothLightAndDarkThemes_AndMobile320And390AndDesktop1280()
    {
        // Locate BackupPage.razor.css in repo and verify semantic theme tokens and responsive breakpoints
        var repoRoot = FindRepoRoot();
        var cssPath = Path.Combine(repoRoot, "src", "Phew.Client", "Pages", "BackupPage.razor.css");
        var css = File.ReadAllText(cssPath);

        // Must rely on PHEW!'s light/dark theme CSS custom properties rather than hardcoded light-only surfaces
        css.Should().Contain("var(--rb-bg-card)");
        css.Should().Contain("var(--rb-bg-surface)");
        css.Should().Contain("var(--rb-text-primary)");
        css.Should().Contain("var(--rb-text-secondary)");
        css.Should().Contain("var(--rb-border)");
        css.Should().Contain("var(--rb-accent)");

        // Must include responsive breakpoints covering desktop (1280px), tablet, and compact mobile (320px/390px)
        css.Should().Contain("@media (max-width: 900px)");
        css.Should().Contain("@media (max-width: 480px)");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Phew.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate Phew.sln");
    }

    private sealed class TestHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<object>> _getRoutes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Func<object>> _postRoutes = new(StringComparer.OrdinalIgnoreCase);

        public void MapGet(string path, Func<object> handler) => _getRoutes[path] = handler;
        public void MapPost(string path, Func<object> handler) => _postRoutes[path] = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            var map = request.Method == HttpMethod.Post ? _postRoutes : _getRoutes;
            if (map.TryGetValue(path, out var factory))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(factory())
                };
                return Task.FromResult(resp);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
