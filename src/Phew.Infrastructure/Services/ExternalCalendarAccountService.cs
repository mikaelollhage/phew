using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Manages <see cref="ExternalCalendarAccount"/> connections, encrypted token persistence,
/// discovered <see cref="ExternalCalendar"/> records, and safe account disconnection.
/// </summary>
public sealed class ExternalCalendarAccountService : IExternalCalendarAccountService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IExternalCalendarTokenProtector _tokenProtector;
    private readonly CalendarNotifier _notifier;
    private readonly ILogger<ExternalCalendarAccountService> _logger;
    private readonly TimeProvider _timeProvider;

    public ExternalCalendarAccountService(
        IDbContextFactory<AppDbContext> dbFactory,
        IExternalCalendarTokenProtector tokenProtector,
        CalendarNotifier notifier,
        ILogger<ExternalCalendarAccountService> logger,
        TimeProvider? timeProvider = null)
    {
        _dbFactory = dbFactory;
        _tokenProtector = tokenProtector;
        _notifier = notifier;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<ExternalCalendarAccount>> GetAccountsAsync(
        bool includeDisconnected = false,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        IQueryable<ExternalCalendarAccount> query = db.ExternalCalendarAccounts
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.OwnerFamilyMember)
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource);

        if (!includeDisconnected)
        {
            query = query.Where(a => a.ConnectionStatus != ExternalAccountConnectionStatus.Disconnected);
        }

        var accounts = await query.ToListAsync(cancellationToken);

        return accounts
            .OrderByDescending(a => a.IsHouseholdAccount)
            .ThenBy(a => a.OwnerFamilyMember?.SortOrder ?? int.MaxValue)
            .ThenBy(a => a.Provider)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id)
            .ToList();
    }

    public async Task<ExternalCalendarAccount?> GetAccountByIdAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);

        return await db.ExternalCalendarAccounts
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.OwnerFamilyMember)
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
    }

    public async Task<ExternalCalendarAccount> CreateOrUpdateAccountAsync(
        ExternalCalendarAccountInput input,
        ExternalCalendarTokenInput? tokens = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateAccountInput(input);

        // Fail closed before touching the database if tokens are supplied and encryption is unavailable.
        var protectedTokens = tokens != null ? ProtectTokenPairOrThrow(tokens) : null;

        var displayName = input.DisplayName.Trim();
        var externalIdentifier = input.ExternalAccountIdentifier.Trim();
        var accountHint = TrimOrNull(input.AccountHint, ExternalCalendarAccount.MaxAccountHintLength, "Kontoetikett");
        var ownerId = input.IsHouseholdAccount ? null : input.OwnerFamilyMemberId;
        var now = _timeProvider.GetUtcNow();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        if (!input.IsHouseholdAccount)
        {
            var ownerExists = await db.FamilyMembers
                .AsNoTracking()
                .AnyAsync(m => m.Id == ownerId!.Value, cancellationToken);

            if (!ownerExists)
            {
                throw new ArgumentException($"Familjemedlem med ID {ownerId!.Value} hittades inte.", nameof(input));
            }
        }

        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Token)
            .FirstOrDefaultAsync(a =>
                a.Provider == input.Provider &&
                a.IsHouseholdAccount == input.IsHouseholdAccount &&
                a.OwnerFamilyMemberId == ownerId &&
                a.ExternalAccountIdentifier == externalIdentifier,
                cancellationToken);

        if (account == null)
        {
            account = new ExternalCalendarAccount
            {
                Provider = input.Provider,
                ExternalAccountIdentifier = externalIdentifier,
                OwnerFamilyMemberId = ownerId,
                IsHouseholdAccount = input.IsHouseholdAccount,
                CreatedAt = now
            };
            db.ExternalCalendarAccounts.Add(account);
        }

        account.DisplayName = displayName;
        account.AccountHint = accountHint;
        account.ConnectionStatus = input.ConnectionStatus;
        account.UpdatedAt = now;
        if (input.ConnectionStatus == ExternalAccountConnectionStatus.Connected)
        {
            account.LastErrorCode = null;
            account.LastErrorMessage = null;
        }

        if (protectedTokens != null)
        {
            ApplyProtectedTokens(account, protectedTokens, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation(
            "Sparade externt kalenderkonto {AccountId} ({Provider}, Hushåll={IsHousehold}).",
            account.Id, account.Provider, account.IsHouseholdAccount);

        return account;
    }

    public async Task StoreAccountTokensAsync(
        int accountId,
        ExternalCalendarTokenInput tokens,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var protectedTokens = ProtectTokenPairOrThrow(tokens);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Token)
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken)
            ?? throw new KeyNotFoundException($"Externt kalenderkonto med ID {accountId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        ApplyProtectedTokens(account, protectedTokens, now);
        account.UpdatedAt = now;

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<DecryptedExternalAccountTokens> GetDecryptedTokensForBackendAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Token)
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);

        if (account == null)
        {
            return new DecryptedExternalAccountTokens(
                Succeeded: false,
                AccessToken: null,
                RefreshToken: null,
                AccessTokenExpiresAtUtc: null,
                GrantedScopes: null,
                ErrorCode: ExternalCalendarErrorCode.AccountNotFound,
                SafeDiagnostic: "Kontot hittades inte.");
        }

        if (account.Token == null)
        {
            return new DecryptedExternalAccountTokens(
                Succeeded: false,
                AccessToken: null,
                RefreshToken: null,
                AccessTokenExpiresAtUtc: null,
                GrantedScopes: null,
                ErrorCode: ExternalCalendarErrorCode.ConfigurationMissing,
                SafeDiagnostic: "Lagrade autentiseringsuppgifter saknas.");
        }

        string? accessToken = null;
        if (!string.IsNullOrEmpty(account.Token.EncryptedAccessToken))
        {
            var accessResult = _tokenProtector.Unprotect(account.Token.EncryptedAccessToken, account.Token.EncryptionVersion);
            if (!accessResult.Succeeded)
            {
                await MarkDecryptionAttentionNeededAsync(db, account, accessResult.SafeDiagnostic, cancellationToken);
                return new DecryptedExternalAccountTokens(
                    Succeeded: false,
                    AccessToken: null,
                    RefreshToken: null,
                    AccessTokenExpiresAtUtc: account.Token.AccessTokenExpiresAtUtc,
                    GrantedScopes: account.Token.GrantedScopes,
                    ErrorCode: ExternalCalendarErrorCode.TokenDecryptionFailed,
                    SafeDiagnostic: accessResult.SafeDiagnostic);
            }
            accessToken = accessResult.PlaintextToken;
        }

        string? refreshToken = null;
        if (!string.IsNullOrEmpty(account.Token.EncryptedRefreshToken))
        {
            var refreshResult = _tokenProtector.Unprotect(account.Token.EncryptedRefreshToken, account.Token.EncryptionVersion);
            if (!refreshResult.Succeeded)
            {
                await MarkDecryptionAttentionNeededAsync(db, account, refreshResult.SafeDiagnostic, cancellationToken);
                return new DecryptedExternalAccountTokens(
                    Succeeded: false,
                    AccessToken: null,
                    RefreshToken: null,
                    AccessTokenExpiresAtUtc: account.Token.AccessTokenExpiresAtUtc,
                    GrantedScopes: account.Token.GrantedScopes,
                    ErrorCode: ExternalCalendarErrorCode.TokenDecryptionFailed,
                    SafeDiagnostic: refreshResult.SafeDiagnostic);
            }
            refreshToken = refreshResult.PlaintextToken;
        }

        return new DecryptedExternalAccountTokens(
            Succeeded: true,
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            AccessTokenExpiresAtUtc: account.Token.AccessTokenExpiresAtUtc,
            GrantedScopes: account.Token.GrantedScopes);
    }

    public async Task<List<ExternalCalendar>> RegisterDiscoveredCalendarsAsync(
        int accountId,
        IReadOnlyList<DiscoveredExternalCalendarInput> discoveredCalendars,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(discoveredCalendars);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var account = await db.ExternalCalendarAccounts
            .Include(a => a.Calendars)
                .ThenInclude(c => c.CalendarSource)
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken)
            ?? throw new KeyNotFoundException($"Externt kalenderkonto med ID {accountId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        var result = new List<ExternalCalendar>();

        foreach (var item in discoveredCalendars)
        {
            var providerCalId = (item.ProviderCalendarIdentifier ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(providerCalId))
                throw new ArgumentException("Leverantörens kalender-ID krävs.", nameof(discoveredCalendars));

            if (providerCalId.Length > ExternalCalendar.MaxProviderCalendarIdentifierLength)
                throw new ArgumentException($"Kalender-ID får vara högst {ExternalCalendar.MaxProviderCalendarIdentifierLength} tecken.", nameof(discoveredCalendars));

            var displayName = (item.DisplayName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("Kalenderns visningsnamn krävs.", nameof(discoveredCalendars));

            if (displayName.Length > ExternalCalendar.MaxDisplayNameLength)
                displayName = displayName[..ExternalCalendar.MaxDisplayNameLength];

            string? colorKey = null;
            if (!string.IsNullOrWhiteSpace(item.ColorKey) &&
                FamilyMemberColorPalette.TryNormalizeKey(item.ColorKey, out var parsedColorKey))
            {
                colorKey = parsedColorKey;
            }

            var existing = account.Calendars
                .FirstOrDefault(c => string.Equals(c.ProviderCalendarIdentifier, providerCalId, StringComparison.Ordinal));

            if (existing == null)
            {
                var source = new CalendarSource
                {
                    Provider = account.Provider,
                    SubscriptionType = item.SubscriptionType,
                    OwnershipScope = account.OwnershipScope,
                    OwnerFamilyMemberId = account.OwnerFamilyMemberId,
                    ExternalCalendarAccountId = account.Id,
                    ExternalCalendarId = providerCalId,
                    DisplayName = displayName,
                    ColorKey = colorKey,
                    IsEnabled = item.IsEnabled,
                    DefaultVisibility = item.DefaultVisibility,
                    RemindersEnabled = item.DefaultReminderEnabled,
                    AllowDuplicateReminders = item.AllowDuplicateReminders,
                    SyncStatus = item.IsEnabled ? CalendarSyncStatus.Pending : CalendarSyncStatus.Disabled,
                    ProviderAccountHint = account.AccountHint,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                var externalCalendar = new ExternalCalendar
                {
                    ExternalCalendarAccountId = account.Id,
                    CalendarSource = source,
                    ProviderCalendarIdentifier = providerCalId,
                    DisplayName = displayName,
                    Description = TrimOrNull(item.Description, ExternalCalendar.MaxDescriptionLength, "Beskrivning"),
                    ProviderColorHex = TrimOrNull(item.ProviderColorHex, ExternalCalendar.MaxColorHexLength, "Färgkod"),
                    IsReadOnly = item.IsReadOnly,
                    SyncIntervalMinutes = item.SyncIntervalMinutes,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                db.CalendarSources.Add(source);
                db.ExternalCalendars.Add(externalCalendar);
                account.Calendars.Add(externalCalendar);
                result.Add(externalCalendar);
            }
            else
            {
                existing.DisplayName = displayName;
                existing.Description = TrimOrNull(item.Description, ExternalCalendar.MaxDescriptionLength, "Beskrivning");
                existing.ProviderColorHex = TrimOrNull(item.ProviderColorHex, ExternalCalendar.MaxColorHexLength, "Färgkod");
                existing.IsReadOnly = item.IsReadOnly;
                existing.UpdatedAt = now;
                if (existing.CalendarSource != null)
                {
                    existing.CalendarSource.ProviderAccountHint = account.AccountHint;
                    existing.CalendarSource.UpdatedAt = now;
                }
                result.Add(existing);
            }
        }

        account.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        return result;
    }

    public async Task<ExternalCalendarAccount> UpdateConnectionStatusAsync(
        int accountId,
        ExternalAccountConnectionStatus status,
        ExternalCalendarErrorCode? errorCode = null,
        string? safeErrorMessage = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        var account = await db.ExternalCalendarAccounts
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken)
            ?? throw new KeyNotFoundException($"Externt kalenderkonto med ID {accountId} hittades inte.");

        var now = _timeProvider.GetUtcNow();
        account.ConnectionStatus = status;
        account.UpdatedAt = now;

        if (errorCode.HasValue && errorCode.Value != ExternalCalendarErrorCode.None)
        {
            account.LastErrorAt = now;
            account.LastErrorCode = errorCode.Value;
            account.LastErrorMessage = TrimOrNull(safeErrorMessage, ExternalCalendarAccount.MaxLastErrorMessageLength, "Felmeddelande");
        }
        else if (status == ExternalAccountConnectionStatus.Connected)
        {
            account.LastErrorCode = null;
            account.LastErrorMessage = null;
        }

        await db.SaveChangesAsync(cancellationToken);
        _notifier.NotifyChanged();
        return account;
    }

    public async Task<bool> DisconnectAccountAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var account = await db.ExternalCalendarAccounts
            .FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);

        if (account == null)
            return false;

        var sourceIds = await db.CalendarSources
            .Where(s => s.ExternalCalendarAccountId == accountId)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        if (sourceIds.Count > 0)
        {
            await db.CalendarEvents
                .Where(e => e.CalendarSourceId != null && sourceIds.Contains(e.CalendarSourceId.Value))
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(e => e.CalendarSourceId, (int?)null),
                    cancellationToken);

            await db.ExternalCalendarEvents
                .Where(e => sourceIds.Contains(e.CalendarSourceId))
                .ExecuteDeleteAsync(cancellationToken);

            await db.CalendarSources
                .Where(s => s.ExternalCalendarAccountId == accountId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        db.ExternalCalendarAccounts.Remove(account);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _notifier.NotifyChanged();
        _logger.LogInformation("Kopplade bort externt kalenderkonto {AccountId} ({Provider}).", accountId, account.Provider);
        return true;
    }

    private async Task MarkDecryptionAttentionNeededAsync(
        AppDbContext db,
        ExternalCalendarAccount account,
        string? safeDiagnostic,
        CancellationToken cancellationToken)
    {
        // Preserve encrypted tokens for recovery investigation while flagging the account.
        var now = _timeProvider.GetUtcNow();
        account.ConnectionStatus = ExternalAccountConnectionStatus.NeedsAttention;
        account.LastErrorAt = now;
        account.LastErrorCode = ExternalCalendarErrorCode.TokenDecryptionFailed;
        account.LastErrorMessage = TrimOrNull(
            safeDiagnostic ?? "Lagrad token kunde inte dekrypteras.",
            ExternalCalendarAccount.MaxLastErrorMessageLength,
            "Felmeddelande");
        account.UpdatedAt = now;

        await db.SaveChangesAsync(cancellationToken);
        _notifier.NotifyChanged();
    }

    private ProtectedTokenPair ProtectTokenPairOrThrow(ExternalCalendarTokenInput tokens)
    {
        string? encryptedAccess = null;
        int encryptionVersion = ExternalCalendarAccountToken.CurrentEncryptionVersion;

        if (!string.IsNullOrWhiteSpace(tokens.AccessToken))
        {
            var res = _tokenProtector.Protect(tokens.AccessToken);
            if (!res.Succeeded || string.IsNullOrEmpty(res.ProtectedToken))
            {
                throw new InvalidOperationException(res.SafeDiagnostic ?? "Kunde inte kryptera åtkomsttoken.");
            }
            encryptedAccess = res.ProtectedToken;
            encryptionVersion = res.EncryptionVersion;
        }

        string? encryptedRefresh = null;
        if (!string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            var res = _tokenProtector.Protect(tokens.RefreshToken);
            if (!res.Succeeded || string.IsNullOrEmpty(res.ProtectedToken))
            {
                throw new InvalidOperationException(res.SafeDiagnostic ?? "Kunde inte kryptera uppdateringstoken.");
            }
            encryptedRefresh = res.ProtectedToken;
            encryptionVersion = res.EncryptionVersion;
        }

        var grantedScopes = TrimOrNull(tokens.GrantedScopes, ExternalCalendarAccountToken.MaxGrantedScopesLength, "Behörigheter");

        return new ProtectedTokenPair(
            encryptedAccess,
            encryptedRefresh,
            tokens.AccessTokenExpiresAtUtc,
            grantedScopes,
            encryptionVersion);
    }

    private static void ApplyProtectedTokens(
        ExternalCalendarAccount account,
        ProtectedTokenPair protectedTokens,
        DateTimeOffset now)
    {
        if (account.Token == null)
        {
            account.Token = new ExternalCalendarAccountToken
            {
                ExternalCalendarAccount = account
            };
        }

        account.Token.EncryptedAccessToken = protectedTokens.EncryptedAccessToken;
        account.Token.EncryptedRefreshToken = protectedTokens.EncryptedRefreshToken;
        account.Token.AccessTokenExpiresAtUtc = protectedTokens.AccessTokenExpiresAtUtc;
        account.Token.GrantedScopes = protectedTokens.GrantedScopes;
        account.Token.EncryptionVersion = protectedTokens.EncryptionVersion;
        account.Token.UpdatedAt = now;
    }

    private static void ValidateAccountInput(ExternalCalendarAccountInput input)
    {
        if (!Enum.IsDefined(input.Provider) || !CalendarProviderCatalog.IsExternal(input.Provider))
            throw new ArgumentException("Endast externa kalenderleverantörer kan kopplas som externa konton.", nameof(input));

        if (!Enum.IsDefined(input.ConnectionStatus))
            throw new ArgumentOutOfRangeException(nameof(input), "Ogiltig anslutningsstatus.");

        var displayName = (input.DisplayName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Visningsnamn för externt konto krävs.", nameof(input));

        if (displayName.Length > ExternalCalendarAccount.MaxDisplayNameLength)
            throw new ArgumentException($"Visningsnamnet får vara högst {ExternalCalendarAccount.MaxDisplayNameLength} tecken.", nameof(input));

        var externalId = (input.ExternalAccountIdentifier ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(externalId))
            throw new ArgumentException("Stabilt externt konto-ID krävs.", nameof(input));

        if (externalId.Length > ExternalCalendarAccount.MaxExternalAccountIdentifierLength)
            throw new ArgumentException($"Externt konto-ID får vara högst {ExternalCalendarAccount.MaxExternalAccountIdentifierLength} tecken.", nameof(input));

        if (input.IsHouseholdAccount && input.OwnerFamilyMemberId.HasValue)
            throw new ArgumentException("Ett hushållskonto får inte ha en individuell familjemedlem som ägare.", nameof(input));

        if (!input.IsHouseholdAccount && input.OwnerFamilyMemberId is not > 0)
            throw new ArgumentException("Ett personligt externt konto måste vara kopplat till en familjemedlem.", nameof(input));
    }

    private static string? TrimOrNull(string? value, int maxLength, string fieldLabel)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{fieldLabel} får vara högst {maxLength} tecken.");

        return trimmed;
    }

    private sealed record ProtectedTokenPair(
        string? EncryptedAccessToken,
        string? EncryptedRefreshToken,
        DateTimeOffset? AccessTokenExpiresAtUtc,
        string? GrantedScopes,
        int EncryptionVersion);
}
