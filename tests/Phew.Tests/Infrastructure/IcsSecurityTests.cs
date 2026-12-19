using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Interfaces;
using Phew.Core.Models;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public sealed class IcsSecurityTests
{
    [Theory]
    [InlineData("https://skola24.se/ics/abc", "https://skola24.se/ics/abc", "skola24.se")]
    [InlineData("webcal://sportadmin.se/cal/feed.ics?token=secret123", "https://sportadmin.se/cal/feed.ics?token=secret123", "sportadmin.se")]
    [InlineData("WEBCAL://CALENDAR.EXAMPLE.ORG/team.ics", "https://calendar.example.org/team.ics", "calendar.example.org")]
    [InlineData("webcals://calendar.example.org/team.ics", "https://calendar.example.org/team.ics", "calendar.example.org")]
    public void IcsUrlValidator_ValidHttpsAndWebcalUrls_ShouldNormalizeAndExtractSafeHostOnly(
        string input, string expectedNormalized, string expectedHostHint)
    {
        var result = IcsUrlValidator.ValidateAndNormalize(input);

        result.IsValid.Should().BeTrue();
        result.NormalizedUri!.AbsoluteUri.Should().Be(expectedNormalized);
        result.SafeHostHint.Should().Be(expectedHostHint);
        result.SafeHostHint.Should().NotContain("secret123");
        result.SafeHostHint.Should().NotContain("/");
    }

    [Theory]
    [InlineData("http://calendar.example.org/feed.ics", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("ftp://calendar.example.org/feed.ics", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("file:///etc/passwd", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("javascript:alert(1)", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("gopher://127.0.0.1:6379/_INFO", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("https://user:pass@calendar.example.org/feed.ics", ExternalCalendarErrorCode.InvalidUrl)]
    [InlineData("https://calendar.example.org:8443/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://calendar.example.org:22/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://localhost/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://sub.localhost/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://printer.local/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://metadata.google.internal/computeMetadata/v1/", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://metadata.azure.com/metadata/instance", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://127.0.0.1/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://10.0.0.5/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://172.16.0.1/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://192.168.1.10/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://169.254.169.254/latest/meta-data/", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://100.64.0.1/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://224.0.0.1/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://[::1]/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://[::ffff:127.0.0.1]/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://[fe80::1]/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://[fd00::1]/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    [InlineData("https://[64:ff9b::7f00:1]/feed.ics", ExternalCalendarErrorCode.SsrfBlocked)]
    public void IcsUrlValidator_UnsafeOrUnsupportedUrls_ShouldBeRejectedWithoutLeakingUrl(
        string rawUrl, ExternalCalendarErrorCode expectedError)
    {
        var result = IcsUrlValidator.ValidateAndNormalize(rawUrl);

        result.IsValid.Should().BeFalse($"URL '{rawUrl}' must be rejected");
        result.ErrorCode.Should().Be(expectedError);
        result.SafeErrorMessage.Should().NotBeNullOrWhiteSpace();
        result.SafeErrorMessage.Should().NotContain(rawUrl);
    }

    [Fact]
    public async Task ConnectCallback_DnsRebindingToLoopbackOrMetadata_ShouldBlockActualConnection()
    {
        // Simulate DNS rebinding: a public hostname resolves to a private/loopback IP at connect time
        var rebindingDns = new SequenceDnsResolver(
            [IPAddress.Parse("127.0.0.1")],
            [IPAddress.Parse("169.254.169.254")],
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.1")]); // Mixed public + private must also be blocked!

        using var handler = SecureIcsFetcher.CreateSafeSocketsHttpHandler(rebindingDns, TimeSpan.FromSeconds(5));
        using var client = new HttpClient(handler);

        // Attempt 1: resolves to 127.0.0.1 -> blocked before any socket connect
        var act1 = () => client.GetAsync("https://rebind.example.org/secret-token-111/cal.ics");
        var ex1 = await act1.Should().ThrowAsync<Exception>();
        HasInnerOrSelf<SsrfBlockedException>(ex1.Which).Should().BeTrue();

        // Attempt 2: resolves to AWS/cloud metadata 169.254.169.254 -> blocked
        var act2 = () => client.GetAsync("https://rebind.example.org/secret-token-222/cal.ics");
        var ex2 = await act2.Should().ThrowAsync<Exception>();
        HasInnerOrSelf<SsrfBlockedException>(ex2.Which).Should().BeTrue();

        // Attempt 3: resolves to mixed public + RFC 1918 private -> blocked
        var act3 = () => client.GetAsync("https://rebind.example.org/secret-token-333/cal.ics");
        var ex3 = await act3.Should().ThrowAsync<Exception>();
        HasInnerOrSelf<SsrfBlockedException>(ex3.Which).Should().BeTrue();
    }

    [Theory]
    [InlineData("https://127.0.0.1/internal.ics")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://192.168.1.1/router.ics")]
    [InlineData("http://calendar.example.org/downgraded.ics")]
    [InlineData("https://localhost/admin")]
    [InlineData("https://calendar.example.org:8080/non-standard-port.ics")]
    public async Task FetchAsync_MaliciousRedirectTarget_ShouldBeBlockedAndNeverContacted(string maliciousTarget)
    {
        var contactedUris = new List<Uri>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            contactedUris.Add(req.RequestUri!);
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri(maliciousTarget);
            return Task.FromResult(resp);
        });

        var logger = new CapturingTestLogger<SecureIcsFetcher>();
        using var fetcher = new SecureIcsFetcher(
            handler,
            new IcsSyncOptions { MaxRetries = 0, RetryBaseDelayMs = 0 },
            logger);

        const string secretUrl = "https://feeds.example.org/private-key-987654/cal.ics";
        var result = await fetcher.FetchAsync(new IcsFetchRequest(secretUrl));

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(ExternalCalendarErrorCode.SsrfBlocked);
        // Only the initial public URI was sent; the malicious redirect target was NEVER requested
        contactedUris.Should().ContainSingle();
        contactedUris[0].Host.Should().Be("feeds.example.org");

        // Secret URL must never appear in error message or logs
        result.SafeErrorMessage.Should().NotContain("private-key-987654");
        logger.Messages.Should().NotContain(m => m.Contains("private-key-987654", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FetchAsync_OversizedResponse_BothContentLengthAndChunkedStream_ShouldAbortWithResponseTooLarge()
    {
        const long maxBytes = 2048;

        // Case 1: Declared Content-Length exceeds limit
        var handler1 = new StubHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[maxBytes + 500])
            };
            return Task.FromResult(resp);
        });

        using var fetcher1 = new SecureIcsFetcher(
            handler1,
            new IcsSyncOptions { MaxResponseBytes = maxBytes, MaxRetries = 0 },
            NullLogger<SecureIcsFetcher>.Instance);

        var res1 = await fetcher1.FetchAsync(new IcsFetchRequest("https://feeds.example.org/huge.ics"));
        res1.Succeeded.Should().BeFalse();
        res1.ErrorCode.Should().Be(ExternalCalendarErrorCode.ResponseTooLarge);

        // Case 2: Stream without Content-Length header exceeding limit
        var handler2 = new StubHttpMessageHandler((_, _) =>
        {
            var oversizedPayload = new byte[maxBytes + 1024];
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new UnknownLengthStreamContent(oversizedPayload)
            };
            return Task.FromResult(resp);
        });

        using var fetcher2 = new SecureIcsFetcher(
            handler2,
            new IcsSyncOptions { MaxResponseBytes = maxBytes, MaxRetries = 0 },
            NullLogger<SecureIcsFetcher>.Instance);

        var res2 = await fetcher2.FetchAsync(new IcsFetchRequest("https://feeds.example.org/chunked-huge.ics"));
        res2.Succeeded.Should().BeFalse();
        res2.ErrorCode.Should().Be(ExternalCalendarErrorCode.ResponseTooLarge);
    }

    [Fact]
    public async Task FetchAsync_NetworkErrorWithSecretInException_ShouldNeverLeakUrlToLogsOrCaller()
    {
        const string secretUrl = "https://school.example.org/ical/super-secret-token-42/schedule.ics";
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException($"Connection failed for {secretUrl}"));

        var logger = new CapturingTestLogger<SecureIcsFetcher>();
        using var fetcher = new SecureIcsFetcher(
            handler,
            new IcsSyncOptions { MaxRetries = 0, RetryBaseDelayMs = 0 },
            logger);

        var result = await fetcher.FetchAsync(new IcsFetchRequest(secretUrl));

        result.Succeeded.Should().BeFalse();
        result.ErrorCode.Should().Be(ExternalCalendarErrorCode.NetworkError);
        result.SafeErrorMessage.Should().NotContain("super-secret-token-42");
        result.SafeErrorMessage.Should().NotContain("school.example.org");
        logger.Messages.Should().NotContain(m => m.Contains("super-secret-token-42", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasInnerOrSelf<T>(Exception ex) where T : Exception
    {
        var current = ex;
        while (current != null)
        {
            if (current is T) return true;
            current = current.InnerException;
        }
        return false;
    }

    private sealed class SequenceDnsResolver(params IPAddress[][] responses) : IDnsResolver
    {
        private int _index;

        public Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken cancellationToken)
        {
            var idx = Math.Min(Interlocked.Increment(ref _index) - 1, responses.Length - 1);
            return Task.FromResult(responses[idx]);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class UnknownLengthStreamContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    internal sealed class CapturingTestLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
