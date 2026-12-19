using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Backup;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public sealed class ExternalCalendarFoundationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _keysDir;
    private readonly LocalTestDbContextFactory _dbFactory;
    private readonly ServiceProvider _dpServiceProvider;
    private readonly DataProtectionExternalCalendarTokenProtector _tokenProtector;
    private readonly CapturingLogger<DataProtectionExternalCalendarTokenProtector> _protectorLogger;
    private readonly CalendarNotifier _calendarNotifier;
    private readonly FamilyMemberService _familyMemberService;
    private readonly CalendarSourceService _sourceService;
    private readonly ExternalCalendarAccountService _accountService;
    private readonly ExternalCalendarEventService _externalEventService;
    private readonly CalendarQueryService _queryService;
    private readonly CalendarService _calendarService;

    public ExternalCalendarFoundationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"phew_cal240_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "phew.db");
        _keysDir = Path.Combine(_tempDir, "keys");
        Directory.CreateDirectory(_keysDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        _dbFactory = new LocalTestDbContextFactory(options);
        using (var db = _dbFactory.CreateDbContext())
        {
            db.Database.Migrate();
            db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
        }

        var dpServices = new ServiceCollection();
        dpServices.AddDataProtection()
            .SetApplicationName("Phew-Test")
            .PersistKeysToFileSystem(new DirectoryInfo(_keysDir));
        _dpServiceProvider = dpServices.BuildServiceProvider();

        _protectorLogger = new CapturingLogger<DataProtectionExternalCalendarTokenProtector>();
        _tokenProtector = new DataProtectionExternalCalendarTokenProtector(
            _dpServiceProvider.GetRequiredService<IDataProtectionProvider>(),
            _protectorLogger);

        _calendarNotifier = new CalendarNotifier();
        _familyMemberService = new FamilyMemberService(_dbFactory, new FamilyMemberNotifier(), calendarNotifier: _calendarNotifier);
        _sourceService = new CalendarSourceService(_dbFactory, _calendarNotifier, NullLogger<CalendarSourceService>.Instance);
        _accountService = new ExternalCalendarAccountService(
            _dbFactory,
            _tokenProtector,
            _calendarNotifier,
            NullLogger<ExternalCalendarAccountService>.Instance);
        _externalEventService = new ExternalCalendarEventService(_dbFactory, _calendarNotifier, NullLogger<ExternalCalendarEventService>.Instance);
        _calendarService = new CalendarService(_dbFactory, _calendarNotifier, NullLogger<CalendarService>.Instance);
        _queryService = new CalendarQueryService(_dbFactory, _calendarService, _externalEventService);
    }

    public void Dispose()
    {
        _dpServiceProvider.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task MultiAccountAndMultiCalendar_ShouldSupportFullFamilyTopologyAndQueryIntegration()
    {
        var dad = await _familyMemberService.CreateAsync("Pappa");
        var mum = await _familyMemberService.CreateAsync("Mamma");

        // Dad -> Google A (Private, Training, Holidays)
        var dadGoogleA = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Pappas Google (Privat)",
                ExternalAccountIdentifier = "google-sub-dad-a",
                AccountHint = "pappa.privat@gmail.com",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput { AccessToken = "tok-dad-a", RefreshToken = "ref-dad-a" });

        // Dad -> Microsoft B (Work)
        var dadMsB = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.MicrosoftOutlook,
                DisplayName = "Pappas Microsoft (Jobb)",
                ExternalAccountIdentifier = "ms-oid-dad-b",
                AccountHint = "pappa@company.se",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            });

        // Dad -> Google C (Shared activities) — second Google account for same family member!
        var dadGoogleC = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Pappas Google (Förening)",
                ExternalAccountIdentifier = "google-sub-dad-c",
                AccountHint = "pappa.forening@gmail.com",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            });

        // Mum -> Google D & Apple E
        var mumGoogleD = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Mammas Google",
                ExternalAccountIdentifier = "google-sub-mum-d",
                OwnerFamilyMemberId = mum.Id,
                IsHouseholdAccount = false
            });

        var mumAppleE = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.AppleICloud,
                DisplayName = "Mammas iCloud",
                ExternalAccountIdentifier = "apple-principal-mum-e",
                OwnerFamilyMemberId = mum.Id,
                IsHouseholdAccount = false
            });

        // Household -> Shared Google
        var householdGoogle = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Hushållets Google",
                ExternalAccountIdentifier = "google-sub-household",
                IsHouseholdAccount = true
            });

        // Register multiple calendars per account, including overlapping "primary" IDs across accounts!
        var dadGoogleACals = await _accountService.RegisterDiscoveredCalendarsAsync(dadGoogleA.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Privat", ColorKey = "blue", IsEnabled = true },
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "training@group", DisplayName = "Träning", ColorKey = "green", IsEnabled = true },
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "holidays@group", DisplayName = "Helgdagar", ColorKey = "amber", IsEnabled = false }
        ]);

        var dadGoogleCCals = await _accountService.RegisterDiscoveredCalendarsAsync(dadGoogleC.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Gemensamma aktiviteter", ColorKey = "purple", IsEnabled = true }
        ]);

        await _accountService.RegisterDiscoveredCalendarsAsync(dadMsB.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "work-cal", DisplayName = "Jobb", IsEnabled = true }
        ]);

        await _accountService.RegisterDiscoveredCalendarsAsync(mumGoogleD.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Mammas Privat", IsEnabled = true }
        ]);

        await _accountService.RegisterDiscoveredCalendarsAsync(mumAppleE.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "family-icloud", DisplayName = "Familj iCloud", IsEnabled = true }
        ]);

        var householdCals = await _accountService.RegisterDiscoveredCalendarsAsync(householdGoogle.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "family-shared", DisplayName = "Familjekalender (Google)", IsEnabled = true }
        ]);

        dadGoogleACals.Should().HaveCount(3);
        dadGoogleCCals.Should().HaveCount(1);
        householdCals.Should().HaveCount(1);

        var allAccounts = await _accountService.GetAccountsAsync();
        allAccounts.Should().HaveCount(6);

        // Verify unified CalendarQueryService sees enabled external calendars independently
        var trainingSourceId = dadGoogleACals[1].CalendarSourceId;
        var holidaysSourceId = dadGoogleACals[2].CalendarSourceId;
        var householdSourceId = householdCals[0].CalendarSourceId;

        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = trainingSourceId,
            ExternalEventId = "ext-run-1",
            Title = "Löppass",
            StartUtc = new DateTimeOffset(2026, 12, 20, 17, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero)
        });

        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = holidaysSourceId,
            ExternalEventId = "ext-holiday-1",
            Title = "Dold helgdag",
            StartUtc = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero)
        });

        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = householdSourceId,
            ExternalEventId = "ext-house-1",
            Title = "Hushållsmöte",
            StartUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 20, 13, 0, 0, TimeSpan.Zero)
        });

        var timeline = await _queryService.GetTimelineItemsAsync(
            new DateOnly(2026, 12, 20),
            new DateOnly(2026, 12, 20));

        timeline.Select(t => t.Title).Should().Contain(["Löppass", "Hushållsmöte"]);
        timeline.Select(t => t.Title).Should().NotContain("Dold helgdag");
        timeline.Should().OnlyContain(t => t.Origin == CalendarEventOrigin.External);
    }

    [Fact]
    public async Task DatabaseConstraints_ShouldEnforceOwnershipAndUniqueness()
    {
        var dad = await _familyMemberService.CreateAsync("Pappa");

        // Ambiguous ownership: IsHouseholdAccount = true with OwnerFamilyMemberId != null
        await Assert.ThrowsAsync<ArgumentException>(() => _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Ogiltig",
                ExternalAccountIdentifier = "sub-1",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = true
            }));

        // Ambiguous ownership: IsHouseholdAccount = false with OwnerFamilyMemberId == null
        await Assert.ThrowsAsync<ArgumentException>(() => _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Ogiltig",
                ExternalAccountIdentifier = "sub-2",
                OwnerFamilyMemberId = null,
                IsHouseholdAccount = false
            }));

        // Direct DB insert violating check constraint should also fail at SQLite level
        await using var db = await _dbFactory.CreateDbContextAsync();
        db.ExternalCalendarAccounts.Add(new ExternalCalendarAccount
        {
            Provider = CalendarSourceProvider.GoogleCalendar,
            DisplayName = "DB Invalid",
            ExternalAccountIdentifier = "sub-db-invalid",
            IsHouseholdAccount = true,
            OwnerFamilyMemberId = dad.Id
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task DisconnectAccount_ShouldDeleteExternalDataAndPreserveNativeEvents()
    {
        var dad = await _familyMemberService.CreateAsync("Pappa");
        var nativeSource = await _sourceService.EnsurePersonalNativeSourceAsync(dad.Id);
        var nativeEvent = await _calendarService.CreateEventAsync(new CalendarEventInput
        {
            Title = "Egen händelse",
            StartDate = new DateOnly(2026, 12, 21),
            IsAllDay = true,
            CalendarSourceId = nativeSource.Id
        });

        var account = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Google",
                ExternalAccountIdentifier = "sub-disconnect",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput { AccessToken = "secret-a", RefreshToken = "secret-r" });

        var cals = await _accountService.RegisterDiscoveredCalendarsAsync(account.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Min Google" }
        ]);

        await _externalEventService.UpsertExternalEventAsync(new ExternalCalendarEventInput
        {
            CalendarSourceId = cals[0].CalendarSourceId,
            ExternalEventId = "ext-1",
            Title = "Extern händelse",
            StartUtc = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero)
        });

        var disconnected = await _accountService.DisconnectAccountAsync(account.Id);
        disconnected.Should().BeTrue();

        await using var db = await _dbFactory.CreateDbContextAsync();
        (await db.ExternalCalendarAccounts.CountAsync()).Should().Be(0);
        (await db.ExternalCalendarAccountTokens.CountAsync()).Should().Be(0);
        (await db.ExternalCalendars.CountAsync()).Should().Be(0);
        (await db.ExternalCalendarEvents.CountAsync()).Should().Be(0);
        (await db.CalendarEvents.AnyAsync(e => e.Id == nativeEvent.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task TokenEncryption_ShouldEncryptAtRest_FailClosed_AndExcludeSecretsFromLogs()
    {
        const string plainAccess = "ya29.super-secret-access-token-12345";
        const string plainRefresh = "1//super-secret-refresh-token-67890";

        var dad = await _familyMemberService.CreateAsync("Pappa");
        var account = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Google Krypteringstest",
                ExternalAccountIdentifier = "sub-crypto",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput
            {
                AccessToken = plainAccess,
                RefreshToken = plainRefresh,
                AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
                GrantedScopes = "https://www.googleapis.com/auth/calendar.readonly"
            });

        // Verify raw SQLite row does NOT contain plaintext
        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            var tokenRow = await db.ExternalCalendarAccountTokens.AsNoTracking().SingleAsync(t => t.ExternalCalendarAccountId == account.Id);
            tokenRow.EncryptedAccessToken.Should().NotBeNullOrWhiteSpace();
            tokenRow.EncryptedAccessToken.Should().NotBe(plainAccess);
            tokenRow.EncryptedAccessToken.Should().NotContain(plainAccess);
            tokenRow.EncryptedRefreshToken.Should().NotBeNullOrWhiteSpace();
            tokenRow.EncryptedRefreshToken.Should().NotBe(plainRefresh);
            tokenRow.EncryptedRefreshToken.Should().NotContain(plainRefresh);
        }

        // Round-trip decryption succeeds
        var decrypted = await _accountService.GetDecryptedTokensForBackendAsync(account.Id);
        decrypted.Succeeded.Should().BeTrue();
        decrypted.AccessToken.Should().Be(plainAccess);
        decrypted.RefreshToken.Should().Be(plainRefresh);

        // Corrupt ciphertext -> fails safely, preserves encrypted data, marks NeedsAttention
        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            var tokenRow = await db.ExternalCalendarAccountTokens.SingleAsync(t => t.ExternalCalendarAccountId == account.Id);
            tokenRow.EncryptedAccessToken = "corrupted-ciphertext-not-valid";
            await db.SaveChangesAsync();
        }

        var corruptedResult = await _accountService.GetDecryptedTokensForBackendAsync(account.Id);
        corruptedResult.Succeeded.Should().BeFalse();
        corruptedResult.ErrorCode.Should().Be(ExternalCalendarErrorCode.TokenDecryptionFailed);
        corruptedResult.AccessToken.Should().BeNull();
        corruptedResult.SafeDiagnostic.Should().NotContain("corrupted-ciphertext-not-valid");

        var updatedAccount = await _accountService.GetAccountByIdAsync(account.Id);
        updatedAccount!.ConnectionStatus.Should().Be(ExternalAccountConnectionStatus.NeedsAttention);
        updatedAccount.LastErrorCode.Should().Be(ExternalCalendarErrorCode.TokenDecryptionFailed);

        // Encrypted row is still preserved in DB for recovery
        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            var preserved = await db.ExternalCalendarAccountTokens.AsNoTracking().SingleAsync(t => t.ExternalCalendarAccountId == account.Id);
            preserved.EncryptedAccessToken.Should().Be("corrupted-ciphertext-not-valid");
        }

        // Verify neither plaintext nor ciphertext appeared in protector logs
        _protectorLogger.Messages.Should().NotContain(m => m.Contains(plainAccess, StringComparison.Ordinal));
        _protectorLogger.Messages.Should().NotContain(m => m.Contains(plainRefresh, StringComparison.Ordinal));
        _protectorLogger.Messages.Should().NotContain(m => m.Contains("corrupted-ciphertext-not-valid", StringComparison.Ordinal));

        // Unavailable encryption protector fails closed before DB persistence
        var brokenProtector = new FailingTokenProtector();
        var brokenService = new ExternalCalendarAccountService(
            _dbFactory, brokenProtector, _calendarNotifier, NullLogger<ExternalCalendarAccountService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => brokenService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Should Fail Closed",
                ExternalAccountIdentifier = "sub-fail-closed",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput { AccessToken = "never-persisted-plaintext" }));

        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            (await db.ExternalCalendarAccounts.AnyAsync(a => a.ExternalAccountIdentifier == "sub-fail-closed")).Should().BeFalse();
        }
    }

    [Fact]
    public void DataProtectionKeyRotation_AndMissingKeys_ShouldBehaveSafely()
    {
        var keyManager = _dpServiceProvider.GetRequiredService<IKeyManager>();
        var now = DateTimeOffset.UtcNow;

        // Key 1 created & used to protect token
        keyManager.CreateNewKey(now.AddDays(-1), now.AddDays(90));
        var protectedResult = _tokenProtector.Protect("rotated-secret-token");
        protectedResult.Succeeded.Should().BeTrue();

        // Key 2 rotated in -> old key remains in key ring, so existing token still decrypts
        keyManager.CreateNewKey(now, now.AddDays(90));
        var afterRotation = _tokenProtector.Unprotect(protectedResult.ProtectedToken!);
        afterRotation.Succeeded.Should().BeTrue();
        afterRotation.PlaintextToken.Should().Be("rotated-secret-token");

        // Fresh key ring without Key 1 fails safely
        var emptyKeysDir = Path.Combine(_tempDir, "empty-keys");
        Directory.CreateDirectory(emptyKeysDir);
        var otherServices = new ServiceCollection();
        otherServices.AddDataProtection()
            .SetApplicationName("Phew-Test")
            .PersistKeysToFileSystem(new DirectoryInfo(emptyKeysDir));
        using var otherProvider = otherServices.BuildServiceProvider();
        var otherProtector = new DataProtectionExternalCalendarTokenProtector(
            otherProvider.GetRequiredService<IDataProtectionProvider>(),
            NullLogger<DataProtectionExternalCalendarTokenProtector>.Instance);

        var missingKeyResult = otherProtector.Unprotect(protectedResult.ProtectedToken!);
        missingKeyResult.Succeeded.Should().BeFalse();
        missingKeyResult.ErrorCode.Should().Be(ExternalCalendarErrorCode.TokenDecryptionFailed);
        missingKeyResult.PlaintextToken.Should().BeNull();
    }

    [Fact]
    public async Task ProviderRegistryAndSyncService_ShouldHandleSelectionErrorsAndTokenRefresh()
    {
        var dad = await _familyMemberService.CreateAsync("Pappa");
        var account = await _accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Fake Google",
                ExternalAccountIdentifier = "sub-sync",
                OwnerFamilyMemberId = dad.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput
            {
                AccessToken = "expired-access",
                RefreshToken = "valid-refresh",
                AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10)
            });

        var cals = await _accountService.RegisterDiscoveredCalendarsAsync(account.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Kalender" }
        ]);

        var fakeProvider = new StubExternalCalendarProvider(CalendarSourceProvider.GoogleCalendar);
        var registry = new ExternalCalendarProviderRegistry([fakeProvider]);

        registry.TryGetProvider(CalendarSourceProvider.GoogleCalendar, out var resolved).Should().BeTrue();
        resolved.Should().BeSameAs(fakeProvider);
        Assert.Throws<NotSupportedException>(() => registry.GetRequiredProvider(CalendarSourceProvider.MicrosoftOutlook));

        var syncService = new ExternalCalendarSyncService(
            _dbFactory,
            registry,
            _accountService,
            _externalEventService,
            NullLogger<ExternalCalendarSyncService>.Instance);

        // Sync triggers token refresh, fetches event, updates cursor
        var outcome = await syncService.SyncAccountAsync(
            account.Id,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7));

        outcome.Succeeded.Should().BeTrue();
        outcome.CalendarsProcessed.Should().Be(1);
        outcome.EventsUpserted.Should().Be(1);
        fakeProvider.RefreshCalled.Should().BeTrue();

        var tokensAfter = await _accountService.GetDecryptedTokensForBackendAsync(account.Id);
        tokensAfter.AccessToken.Should().Be("refreshed-access-token");

        // Revoked access error is normalized and marks account Revoked
        fakeProvider.NextFetchError = ExternalCalendarErrorCode.AccessRevoked;
        var revokedOutcome = await syncService.SyncCalendarAsync(
            cals[0].Id,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7));

        revokedOutcome.Succeeded.Should().BeFalse();
        revokedOutcome.ErrorCode.Should().Be(ExternalCalendarErrorCode.AccessRevoked);
        var updatedAccount = await _accountService.GetAccountByIdAsync(account.Id);
        updatedAccount!.ConnectionStatus.Should().Be(ExternalAccountConnectionStatus.Revoked);
    }

    [Fact]
    public async Task BackupRestore_AndApiDtos_ShouldPreserveDecryptabilityAndNeverExposeTokens()
    {
        var integrationRoot = Path.Combine(_tempDir, "web-integration");
        var dataDir = Path.Combine(integrationRoot, "data");
        var externalDir = Path.Combine(integrationRoot, "external");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(externalDir);

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Storage:DataPath", dataDir);
                builder.UseSetting("Backup:LocalPath", Path.Combine(dataDir, "local-backups"));
                builder.UseSetting("Backup:ExternalPath", externalDir);
                builder.UseSetting("Backup:RequireExternalMountPoint", "false");
                builder.UseSetting("Backup:EnableScheduledBackups", "false");
                builder.UseSetting("Security:EnableHttpsRedirection", "false");
            });

        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var familyService = scope.ServiceProvider.GetRequiredService<FamilyMemberService>();
        var accountService = scope.ServiceProvider.GetRequiredService<IExternalCalendarAccountService>();
        var backupCoordinator = scope.ServiceProvider.GetRequiredService<BackupCoordinator>();
        var restoreCoordinator = scope.ServiceProvider.GetRequiredService<RestoreCoordinator>();

        const string secretAccess = "secret-backup-access-token-xyz";
        const string secretRefresh = "secret-backup-refresh-token-xyz";

        var mum = await familyService.CreateAsync("Mamma");
        var account = await accountService.CreateOrUpdateAccountAsync(
            new ExternalCalendarAccountInput
            {
                Provider = CalendarSourceProvider.GoogleCalendar,
                DisplayName = "Mammas Backupkonto",
                ExternalAccountIdentifier = "sub-backup-test",
                AccountHint = "mamma@example.com",
                OwnerFamilyMemberId = mum.Id,
                IsHouseholdAccount = false
            },
            new ExternalCalendarTokenInput
            {
                AccessToken = secretAccess,
                RefreshToken = secretRefresh,
                GrantedScopes = "calendar.readonly"
            });

        await accountService.RegisterDiscoveredCalendarsAsync(account.Id,
        [
            new DiscoveredExternalCalendarInput { ProviderCalendarIdentifier = "primary", DisplayName = "Mammas Kalender" }
        ]);

        // Verify API endpoints never expose plaintext or encrypted tokens
        var sourcesJson = await client.GetStringAsync("/api/v1/calendar/sources");
        sourcesJson.Should().NotContain(secretAccess);
        sourcesJson.Should().NotContain(secretRefresh);
        sourcesJson.Contains("encryptedAccessToken", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        sourcesJson.Contains("encryptedRefreshToken", StringComparison.OrdinalIgnoreCase).Should().BeFalse();

        var accountsJson = await client.GetStringAsync("/api/v1/calendar/external-accounts");
        accountsJson.Should().Contain("Mammas Backupkonto");
        accountsJson.Should().NotContain(secretAccess);
        accountsJson.Should().NotContain(secretRefresh);
        accountsJson.Contains("encryptedAccessToken", StringComparison.OrdinalIgnoreCase).Should().BeFalse();

        // Create DR backup containing both phew.db and keys/
        var backupResult = await backupCoordinator.CreateBackupAsync(BackupTrigger.Manual);
        backupResult.Success.Should().BeTrue();
        backupResult.BackupId.Should().NotBeNullOrWhiteSpace();

        // Disconnect account (removes DB records)
        (await accountService.DisconnectAccountAsync(account.Id)).Should().BeTrue();
        (await accountService.GetAccountByIdAsync(account.Id)).Should().BeNull();

        // Restore DR backup
        var (started, _, err, _) = restoreCoordinator.StartRestore(backupResult.BackupId!);
        started.Should().BeTrue(err);
        await restoreCoordinator.WaitForCurrentRestoreAsync();

        var status = restoreCoordinator.GetStatus();
        status.Should().NotBeNull();
        status!.State.Should().Be(RestoreOperationState.Succeeded);

        // Verify tokens decrypt cleanly after restore!
        var restoredTokens = await accountService.GetDecryptedTokensForBackendAsync(account.Id);
        restoredTokens.Succeeded.Should().BeTrue();
        restoredTokens.AccessToken.Should().Be(secretAccess);
        restoredTokens.RefreshToken.Should().Be(secretRefresh);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class FailingTokenProtector : IExternalCalendarTokenProtector
    {
        public ExternalTokenProtectResult Protect(string plaintextToken) =>
            new(false, null, 1, ExternalCalendarErrorCode.EncryptionUnavailable, "Simulated unavailable encryption");

        public ExternalTokenUnprotectResult Unprotect(string protectedToken, int encryptionVersion = 1) =>
            new(false, null, ExternalCalendarErrorCode.EncryptionUnavailable, "Simulated unavailable encryption");
    }

    private sealed class StubExternalCalendarProvider : IExternalCalendarProvider
    {
        public StubExternalCalendarProvider(CalendarSourceProvider provider) => Provider = provider;
        public CalendarSourceProvider Provider { get; }
        public bool RefreshCalled { get; private set; }
        public ExternalCalendarErrorCode? NextFetchError { get; set; }

        public Task<ExternalAuthorizationStartResult> StartAuthorizationAsync(ExternalAuthorizationStartRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExternalAuthorizationStartResult(false, ErrorCode: ExternalCalendarErrorCode.NotImplemented));

        public Task<ExternalAuthorizationCompleteResult> CompleteAuthorizationAsync(ExternalAuthorizationCompleteRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExternalAuthorizationCompleteResult(false, ErrorCode: ExternalCalendarErrorCode.NotImplemented));

        public Task<ExternalCalendarDiscoveryResult> DiscoverCalendarsAsync(ExternalCalendarAccount account, string accessToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExternalCalendarDiscoveryResult(true, []));

        public Task<ExternalTokenRefreshResult> RefreshTokenAsync(ExternalCalendarAccount account, string refreshToken, CancellationToken cancellationToken = default)
        {
            RefreshCalled = true;
            return Task.FromResult(new ExternalTokenRefreshResult(true, new ExternalCalendarTokenInput
            {
                AccessToken = "refreshed-access-token",
                RefreshToken = refreshToken,
                AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1)
            }));
        }

        public Task<ExternalCalendarEventsFetchResult> FetchEventsAsync(ExternalCalendarAccount account, ExternalCalendar calendar, string accessToken, ExternalSyncFetchRequest request, CancellationToken cancellationToken = default)
        {
            if (NextFetchError.HasValue)
            {
                return Task.FromResult(new ExternalCalendarEventsFetchResult(false, [], [], ErrorCode: NextFetchError.Value, ErrorMessage: "Provider error"));
            }

            return Task.FromResult(new ExternalCalendarEventsFetchResult(
                true,
                [
                    new ExternalCalendarEventInput
                    {
                        CalendarSourceId = calendar.CalendarSourceId,
                        ExternalEventId = "stub-ev-1",
                        Title = "Synkad händelse",
                        StartUtc = DateTimeOffset.UtcNow,
                        EndUtc = DateTimeOffset.UtcNow.AddHours(1)
                    }
                ],
                [],
                NextSyncCursor: "cursor-v2"));
        }

        public Task<ExternalDisconnectResult> RevokeAccessAsync(ExternalCalendarAccount account, string? accessToken, string? refreshToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ExternalDisconnectResult(true));
    }

    private sealed class LocalTestDbContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
