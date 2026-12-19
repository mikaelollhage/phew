using System.Net;
using System.Net.Sockets;
using Phew.Core.Models;
using Phew.Infrastructure.Importers;

namespace Phew.Infrastructure.Services;

public sealed record IcsUrlValidationResult(
    bool IsValid,
    Uri? NormalizedUri = null,
    string? SafeHostHint = null,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? SafeErrorMessage = null);

/// <summary>
/// Strict validator and normalizer for ICS/iCalendar subscription URLs.
/// Supports only HTTPS (and webcal:// / webcals:// safely normalized to HTTPS) on port 443,
/// blocks localhost, private, link-local, cloud metadata, multicast, and reserved IP ranges,
/// and never echoes the raw URL in error messages.
/// </summary>
public static class IcsUrlValidator
{
    public const int MaxUrlLength = 2048;

    private static readonly HashSet<string> BlockedHostnames = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "localhost.localdomain",
        "ip6-localhost",
        "ip6-loopback",
        "metadata.google.internal",
        "metadata",
        "metadata.azure.com",
        "instance-data",
        "instance-data.ec2.internal"
    };

    private static readonly string[] BlockedHostSuffixes =
    [
        ".localhost",
        ".local",
        ".internal",
        ".localdomain"
    ];

    public static IcsUrlValidationResult ValidateAndNormalize(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Ange en prenumerations-URL (https:// eller webcal://).");
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.Length > MaxUrlLength)
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: $"Prenumerations-URL:en får vara högst {MaxUrlLength} tecken.");
        }

        if (trimmed.Any(char.IsControl))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Prenumerations-URL:en innehåller ogiltiga tecken.");
        }

        // Safe normalization of webcal:// and webcals:// to https://
        var normalizedInput = trimmed;
        if (normalizedInput.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            normalizedInput = "https://" + normalizedInput["webcal://".Length..];
        }
        else if (normalizedInput.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            normalizedInput = "https://" + normalizedInput["webcals://".Length..];
        }

        if (!Uri.TryCreate(normalizedInput, UriKind.Absolute, out var uri))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Ogiltig webbadress. Ange en fullständig https://- eller webcal://-adress.");
        }

        return ValidateNormalizedUri(uri);
    }

    public static IcsUrlValidationResult ValidateNormalizedUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri)
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Ogiltig webbadress. Ange en fullständig https://- eller webcal://-adress.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Endast säkra https://- eller webcal://-adresser stöds för ICS-prenumerationer.");
        }

        // Restrict allowed ports strictly to standard HTTPS (443)
        if (uri.Port != 443)
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.SsrfBlocked,
                SafeErrorMessage: "Endast standardporten för HTTPS (443) är tillåten för ICS-prenumerationer.");
        }

        // Reject embedded credentials in URL authority (userinfo) to avoid SSRF parser confusion
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.InvalidUrl,
                SafeErrorMessage: "Inbäddade inloggningsuppgifter i adressen stöds inte.");
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) || IsBlockedHostname(host))
        {
            return new IcsUrlValidationResult(
                false,
                ErrorCode: ExternalCalendarErrorCode.SsrfBlocked,
                SafeErrorMessage: "Lokala eller interna värdnamn är blockerade av säkerhetsskäl.");
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (!IsPublicIpAddress(literalIp))
            {
                return new IcsUrlValidationResult(
                    false,
                    ErrorCode: ExternalCalendarErrorCode.SsrfBlocked,
                    SafeErrorMessage: "Privata, lokala och reserverade IP-adresser är blockerade av säkerhetsskäl.");
            }
        }

        var safeHostHint = host.Length > ExternalCalendarAccount.MaxAccountHintLength
            ? host[..ExternalCalendarAccount.MaxAccountHintLength]
            : host.ToLowerInvariant();

        return new IcsUrlValidationResult(
            IsValid: true,
            NormalizedUri: uri,
            SafeHostHint: safeHostHint);
    }

    public static bool IsBlockedHostname(string host)
    {
        var normalized = host.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(normalized))
            return true;

        if (BlockedHostnames.Contains(normalized))
            return true;

        foreach (var suffix in BlockedHostSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Extends <see cref="SsrfValidator.IsPublicIpAddress"/> with additional IPv6 transition/reserved
    /// range checks (NAT64, 6to4, Teredo, discard-only) for maximum SSRF defense-in-depth.
    /// </summary>
    public static bool IsPublicIpAddress(IPAddress ip)
    {
        if (!SsrfValidator.IsPublicIpAddress(ip))
            return false;

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = ip.GetAddressBytes();

            // 64:ff9b::/96 (NAT64 Well-Known Prefix — could embed private IPv4 in last 32 bits)
            if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B &&
                bytes[4] == 0 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0 &&
                bytes[8] == 0 && bytes[9] == 0 && bytes[10] == 0 && bytes[11] == 0)
            {
                return false;
            }

            // 100::/64 (Discard-Only Address Block RFC 6666)
            if (bytes[0] == 0x01 && bytes[1] == 0x00 &&
                bytes[2] == 0 && bytes[3] == 0 && bytes[4] == 0 && bytes[5] == 0 && bytes[6] == 0 && bytes[7] == 0)
            {
                return false;
            }

            // 2001::/32 (Teredo)
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                return false;
            }

            // 2002::/16 (6to4 — embeds an IPv4 address in bytes[2..5])
            if (bytes[0] == 0x20 && bytes[1] == 0x02)
            {
                return false;
            }
        }

        return true;
    }
}
