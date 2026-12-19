using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Phew.Core.Models;

namespace Phew.Infrastructure.Services;

public interface IDnsResolver
{
    Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken);
}

public sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);
}

public sealed record IcsFetchRequest(
    string SubscriptionUrl,
    string? ETag = null,
    string? LastModified = null);

public sealed record IcsFetchResult(
    bool Succeeded,
    bool NotModified = false,
    string? Content = null,
    string? ETag = null,
    string? LastModified = null,
    ExternalCalendarErrorCode ErrorCode = ExternalCalendarErrorCode.None,
    string? SafeErrorMessage = null);

public interface ISecureIcsFetcher
{
    Task<IcsFetchResult> FetchAsync(IcsFetchRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// SSRF-hardened HTTP fetcher for ICS/iCalendar subscriptions.
/// Enforces HTTPS-only on port 443, DNS resolution + IP validation inside <see cref="SocketsHttpHandler.ConnectCallback"/>
/// (preventing DNS rebinding / TOCTOU), independent validation of every redirect target,
/// strict response size limits, timeouts, ETag/Last-Modified conditional requests, and bounded retries.
/// SECURITY: Never logs or exposes subscription URLs in logs or error messages.
/// </summary>
public sealed class SecureIcsFetcher : ISecureIcsFetcher, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly IcsSyncOptions _options;
    private readonly ILogger<SecureIcsFetcher> _logger;

    public SecureIcsFetcher(
        IDnsResolver dnsResolver,
        IOptions<IcsSyncOptions> options,
        ILogger<SecureIcsFetcher> logger)
    {
        ArgumentNullException.ThrowIfNull(dnsResolver);
        _options = options?.Value ?? new IcsSyncOptions();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var handler = CreateSafeSocketsHttpHandler(
            dnsResolver,
            TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 3, 60)));

        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan // Enforced per-attempt via CancellationTokenSource
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PHEW-Calendar-ICS/1.0");
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/calendar"));
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain", 0.8));
        _ownsHttpClient = true;
    }

    /// <summary>
    /// Internal constructor for automated testing with a custom <see cref="HttpMessageHandler"/>
    /// (while still executing all URL, redirect, size, timeout, retry, and conditional-GET logic).
    /// </summary>
    internal SecureIcsFetcher(
        HttpMessageHandler handler,
        IcsSyncOptions options,
        ILogger<SecureIcsFetcher> logger)
    {
        _options = options ?? new IcsSyncOptions();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _httpClient = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PHEW-Calendar-ICS/1.0");
        _ownsHttpClient = true;
    }

    /// <summary>
    /// Creates a <see cref="SocketsHttpHandler"/> that resolves DNS and connects directly to the
    /// validated public IP address in <see cref="SocketsHttpHandler.ConnectCallback"/>, preventing
    /// DNS rebinding attacks. TLS SNI continues to use the original hostname automatically.
    /// </summary>
    public static SocketsHttpHandler CreateSafeSocketsHttpHandler(
        IDnsResolver dnsResolver,
        TimeSpan connectTimeout)
    {
        ArgumentNullException.ThrowIfNull(dnsResolver);

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = connectTimeout,
            ResponseDrainTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            UseCookies = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host;
                var port = context.DnsEndPoint.Port;

                if (port != 443)
                {
                    throw new SsrfBlockedException("Endast HTTPS-port 443 är tillåten.");
                }

                if (IcsUrlValidator.IsBlockedHostname(host))
                {
                    throw new SsrfBlockedException("Anslutning till lokalt eller internt värdnamn blockerades.");
                }

                IPAddress[] addresses;
                if (IPAddress.TryParse(host, out var parsedIp))
                {
                    addresses = [parsedIp];
                }
                else
                {
                    addresses = await dnsResolver.GetHostAddressesAsync(host, cancellationToken);
                }

                if (addresses.Length == 0 || addresses.Any(a => !IcsUrlValidator.IsPublicIpAddress(a)))
                {
                    throw new SsrfBlockedException("Anslutning till privat, lokal eller reserverad IP-adress blockerades.");
                }

                var orderedAddresses = addresses
                    .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                    .ToArray();

                Exception? lastException = null;
                foreach (var targetIp in orderedAddresses)
                {
                    var socket = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };

                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(targetIp, port), cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        socket.Dispose();
                        lastException = ex;
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }

                throw lastException ?? new SocketException((int)SocketError.HostUnreachable);
            }
        };
    }

    public async Task<IcsFetchResult> FetchAsync(IcsFetchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var validation = IcsUrlValidator.ValidateAndNormalize(request.SubscriptionUrl);
        if (!validation.IsValid || validation.NormalizedUri == null)
        {
            return new IcsFetchResult(
                Succeeded: false,
                ErrorCode: validation.ErrorCode,
                SafeErrorMessage: validation.SafeErrorMessage ?? "Ogiltig ICS-prenumerationsadress.");
        }

        var maxRetries = Math.Clamp(_options.MaxRetries, 0, 5);
        IcsFetchResult? lastResult = null;

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lastResult = await FetchWithRedirectsAsync(
                validation.NormalizedUri,
                request.ETag,
                request.LastModified,
                cancellationToken);

            if (lastResult.Succeeded || !IsTransientError(lastResult.ErrorCode))
            {
                return lastResult;
            }

            if (attempt < maxRetries && _options.RetryBaseDelayMs > 0)
            {
                var delayMs = _options.RetryBaseDelayMs * (attempt + 1);
                await Task.Delay(delayMs, cancellationToken);
            }
        }

        return lastResult ?? new IcsFetchResult(
            Succeeded: false,
            ErrorCode: ExternalCalendarErrorCode.NetworkError,
            SafeErrorMessage: "Kunde inte hämta ICS-flödet på grund av ett nätverksfel.");
    }

    private async Task<IcsFetchResult> FetchWithRedirectsAsync(
        Uri initialUri,
        string? etag,
        string? lastModified,
        CancellationToken cancellationToken)
    {
        var currentUri = initialUri;
        var maxRedirects = Math.Clamp(_options.MaxRedirects, 0, 10);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 3, 60));

        for (var redirectCount = 0; redirectCount <= maxRedirects; redirectCount++)
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(timeout);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (redirectCount == 0)
            {
                if (!string.IsNullOrWhiteSpace(etag))
                {
                    httpRequest.Headers.TryAddWithoutValidation("If-None-Match", etag.Trim());
                }
                if (!string.IsNullOrWhiteSpace(lastModified))
                {
                    httpRequest.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified.Trim());
                }
            }

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(
                    httpRequest,
                    HttpCompletionOption.ResponseHeadersRead,
                    attemptCts.Token);
            }
            catch (SsrfBlockedException ex)
            {
                _logger.LogWarning("Blockerade ICS-hämtning via SSRF-skydd: {Reason}", ex.Message);
                return new IcsFetchResult(
                    Succeeded: false,
                    ErrorCode: ExternalCalendarErrorCode.SsrfBlocked,
                    SafeErrorMessage: ex.Message);
            }
            catch (HttpRequestException ex) when (FindInnerException<SsrfBlockedException>(ex) is { } ssrfEx)
            {
                _logger.LogWarning("Blockerade ICS-hämtning via SSRF-skydd: {Reason}", ssrfEx.Message);
                return new IcsFetchResult(
                    Succeeded: false,
                    ErrorCode: ExternalCalendarErrorCode.SsrfBlocked,
                    SafeErrorMessage: ssrfEx.Message);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("ICS-hämtning överskred tidsgränsen ({TimeoutSeconds} s).", timeout.TotalSeconds);
                return new IcsFetchResult(
                    Succeeded: false,
                    ErrorCode: ExternalCalendarErrorCode.NetworkError,
                    SafeErrorMessage: "Tidsgränsen överskreds vid hämtning av ICS-flödet.");
            }
            catch (HttpRequestException ex)
            {
                // Never log ex.Message directly if it might contain the URI; log only exception type/status.
                _logger.LogWarning(
                    "Nätverksfel vid hämtning av ICS-flöde ({ExceptionType}, HttpStatus={StatusCode}).",
                    ex.GetType().Name, ex.StatusCode);
                return new IcsFetchResult(
                    Succeeded: false,
                    ErrorCode: ExternalCalendarErrorCode.NetworkError,
                    SafeErrorMessage: "Kunde inte ansluta till ICS-leverantören. Försök igen senare.");
            }

            using (response)
            {
                if (IsRedirectStatusCode(response.StatusCode))
                {
                    if (redirectCount >= maxRedirects)
                    {
                        return new IcsFetchResult(
                            Succeeded: false,
                            ErrorCode: ExternalCalendarErrorCode.ProviderError,
                            SafeErrorMessage: "För många omdirigeringar vid hämtning av ICS-flödet.");
                    }

                    var location = response.Headers.Location;
                    if (location == null)
                    {
                        return new IcsFetchResult(
                            Succeeded: false,
                            ErrorCode: ExternalCalendarErrorCode.ProviderError,
                            SafeErrorMessage: "Leverantören returnerade en ogiltig omdirigering utan mål.");
                    }

                    var nextRaw = location.IsAbsoluteUri
                        ? location.OriginalString
                        : new Uri(currentUri, location).AbsoluteUri;

                    var redirectValidation = IcsUrlValidator.ValidateAndNormalize(nextRaw);
                    if (!redirectValidation.IsValid || redirectValidation.NormalizedUri == null)
                    {
                        _logger.LogWarning("Blockerade osäker ICS-omdirigering ({ErrorCode}).", redirectValidation.ErrorCode);
                        return new IcsFetchResult(
                            Succeeded: false,
                            ErrorCode: redirectValidation.ErrorCode == ExternalCalendarErrorCode.InvalidUrl
                                ? ExternalCalendarErrorCode.SsrfBlocked
                                : redirectValidation.ErrorCode,
                            SafeErrorMessage: "Omdirigeringen till en otillåten adress blockerades av säkerhetsskäl.");
                    }

                    currentUri = redirectValidation.NormalizedUri;
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.NotModified)
                {
                    return new IcsFetchResult(
                        Succeeded: true,
                        NotModified: true,
                        ETag: response.Headers.ETag?.ToString() ?? etag,
                        LastModified: response.Content.Headers.LastModified?.ToString("R") ?? lastModified);
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.RateLimited,
                        SafeErrorMessage: "ICS-leverantören begränsade tillfälligt antalet anrop. Synkroniseringen försöker igen senare.");
                }

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.AccessRevoked,
                        SafeErrorMessage: "Åtkomst nekades av ICS-leverantören (HTTP 401/403). Kontrollera prenumerationslänken.");
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.ProviderError,
                        SafeErrorMessage: "ICS-flödet hittades inte hos leverantören (HTTP 404).");
                }

                if ((int)response.StatusCode >= 500)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.NetworkError,
                        SafeErrorMessage: $"ICS-leverantören svarade med tillfälligt serverfel (HTTP {(int)response.StatusCode}).");
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.ProviderError,
                        SafeErrorMessage: $"ICS-leverantören returnerade ett oväntat svar (HTTP {(int)response.StatusCode}).");
                }

                var maxBytes = Math.Max(1024L, _options.MaxResponseBytes);
                if (response.Content.Headers.ContentLength.HasValue &&
                    response.Content.Headers.ContentLength.Value > maxBytes)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: ExternalCalendarErrorCode.ResponseTooLarge,
                        SafeErrorMessage: "ICS-flödet överskrider högsta tillåtna filstorlek.");
                }

                var readResult = await ReadBodyBoundedAsync(response.Content, maxBytes, attemptCts.Token);
                if (!readResult.Succeeded)
                {
                    return new IcsFetchResult(
                        Succeeded: false,
                        ErrorCode: readResult.ErrorCode,
                        SafeErrorMessage: readResult.SafeErrorMessage);
                }

                return new IcsFetchResult(
                    Succeeded: true,
                    NotModified: false,
                    Content: readResult.Content,
                    ETag: response.Headers.ETag?.ToString(),
                    LastModified: response.Content.Headers.LastModified?.ToString("R"));
            }
        }

        return new IcsFetchResult(
            Succeeded: false,
            ErrorCode: ExternalCalendarErrorCode.ProviderError,
            SafeErrorMessage: "För många omdirigeringar vid hämtning av ICS-flödet.");
    }

    private static async Task<(bool Succeeded, string? Content, ExternalCalendarErrorCode ErrorCode, string? SafeErrorMessage)>
        ReadBodyBoundedAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            long totalRead = 0;

            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0)
                    break;

                totalRead += read;
                if (totalRead > maxBytes)
                {
                    return (false, null, ExternalCalendarErrorCode.ResponseTooLarge,
                        "ICS-flödet överskrider högsta tillåtna filstorlek.");
                }

                ms.Write(buffer, 0, read);
            }

            var encoding = ResolveEncoding(content.Headers.ContentType?.CharSet);
            var text = encoding.GetString(ms.ToArray());
            return (true, text, ExternalCalendarErrorCode.None, null);
        }
        catch (OperationCanceledException)
        {
            return (false, null, ExternalCalendarErrorCode.NetworkError,
                "Tidsgränsen överskreds vid läsning av ICS-flödet.");
        }
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim().Trim('"'));
            }
            catch
            {
            }
        }

        return Encoding.UTF8;
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsTransientError(ExternalCalendarErrorCode errorCode) =>
        errorCode is ExternalCalendarErrorCode.NetworkError
            or ExternalCalendarErrorCode.RateLimited;

    private static T? FindInnerException<T>(Exception ex) where T : Exception
    {
        var current = ex.InnerException;
        while (current != null)
        {
            if (current is T match)
                return match;
            current = current.InnerException;
        }
        return null;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

public sealed class SsrfBlockedException : InvalidOperationException
{
    public SsrfBlockedException(string message) : base(message) { }
}
