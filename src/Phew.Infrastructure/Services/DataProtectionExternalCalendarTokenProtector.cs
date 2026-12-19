using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Phew.Core.Interfaces;
using Phew.Core.Models;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Encrypts and decrypts external calendar OAuth tokens at rest using ASP.NET Core Data Protection API
/// with the dedicated purpose string <see cref="IExternalCalendarTokenProtector.PurposeString"/>.
/// Fails closed if protection or unprotection cannot be completed and never logs token values.
/// </summary>
public sealed class DataProtectionExternalCalendarTokenProtector : IExternalCalendarTokenProtector
{
    private readonly IDataProtectionProvider _dataProtectionProvider;
    private readonly ILogger<DataProtectionExternalCalendarTokenProtector> _logger;

    public DataProtectionExternalCalendarTokenProtector(
        IDataProtectionProvider dataProtectionProvider,
        ILogger<DataProtectionExternalCalendarTokenProtector> logger)
    {
        _dataProtectionProvider = dataProtectionProvider ?? throw new ArgumentNullException(nameof(dataProtectionProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ExternalTokenProtectResult Protect(string plaintextToken)
    {
        if (string.IsNullOrWhiteSpace(plaintextToken))
        {
            return new ExternalTokenProtectResult(
                Succeeded: false,
                ProtectedToken: null,
                EncryptionVersion: ExternalCalendarAccountToken.CurrentEncryptionVersion,
                ErrorCode: ExternalCalendarErrorCode.InvalidState,
                SafeDiagnostic: "Tokenvärdet får inte vara tomt.");
        }

        try
        {
            var protector = _dataProtectionProvider.CreateProtector(IExternalCalendarTokenProtector.PurposeString);
            var protectedValue = protector.Protect(plaintextToken);
            if (string.IsNullOrWhiteSpace(protectedValue) || string.Equals(protectedValue, plaintextToken, StringComparison.Ordinal))
            {
                _logger.LogError("Token protection produced an invalid or unencrypted payload.");
                return new ExternalTokenProtectResult(
                    Succeeded: false,
                    ProtectedToken: null,
                    EncryptionVersion: ExternalCalendarAccountToken.CurrentEncryptionVersion,
                    ErrorCode: ExternalCalendarErrorCode.EncryptionUnavailable,
                    SafeDiagnostic: "Säker tokenkryptering kunde inte verifieras.");
            }

            return new ExternalTokenProtectResult(
                Succeeded: true,
                ProtectedToken: protectedValue,
                EncryptionVersion: ExternalCalendarAccountToken.CurrentEncryptionVersion);
        }
        catch (Exception ex)
        {
            _logger.LogError("Token protection failed ({ExceptionType}).", ex.GetType().Name);
            return new ExternalTokenProtectResult(
                Succeeded: false,
                ProtectedToken: null,
                EncryptionVersion: ExternalCalendarAccountToken.CurrentEncryptionVersion,
                ErrorCode: ExternalCalendarErrorCode.EncryptionUnavailable,
                SafeDiagnostic: "Säker tokenkryptering är inte tillgänglig.");
        }
    }

    public ExternalTokenUnprotectResult Unprotect(
        string protectedToken,
        int encryptionVersion = ExternalCalendarAccountToken.CurrentEncryptionVersion)
    {
        if (string.IsNullOrWhiteSpace(protectedToken))
        {
            return new ExternalTokenUnprotectResult(
                Succeeded: false,
                PlaintextToken: null,
                ErrorCode: ExternalCalendarErrorCode.InvalidState,
                SafeDiagnostic: "Krypterad token saknas.");
        }

        if (encryptionVersion != ExternalCalendarAccountToken.CurrentEncryptionVersion)
        {
            _logger.LogWarning("Unsupported external token encryption version {EncryptionVersion}.", encryptionVersion);
            return new ExternalTokenUnprotectResult(
                Succeeded: false,
                PlaintextToken: null,
                ErrorCode: ExternalCalendarErrorCode.TokenDecryptionFailed,
                SafeDiagnostic: $"Krypteringsversion {encryptionVersion} stöds inte.");
        }

        try
        {
            var protector = _dataProtectionProvider.CreateProtector(IExternalCalendarTokenProtector.PurposeString);
            var plaintext = protector.Unprotect(protectedToken);
            if (string.IsNullOrWhiteSpace(plaintext))
            {
                return new ExternalTokenUnprotectResult(
                    Succeeded: false,
                    PlaintextToken: null,
                    ErrorCode: ExternalCalendarErrorCode.TokenDecryptionFailed,
                    SafeDiagnostic: "Dekrypterad token var tom.");
            }

            return new ExternalTokenUnprotectResult(
                Succeeded: true,
                PlaintextToken: plaintext);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Token unprotection failed ({ExceptionType}).", ex.GetType().Name);
            return new ExternalTokenUnprotectResult(
                Succeeded: false,
                PlaintextToken: null,
                ErrorCode: ExternalCalendarErrorCode.TokenDecryptionFailed,
                SafeDiagnostic: "Lagrad token kunde inte dekrypteras med tillgängliga skyddsnycklar.");
        }
    }
}
