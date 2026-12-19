using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Phew.Core.Models;
using Phew.Infrastructure.Push;
using Phew.Infrastructure.Services;
using Phew.Tests.Infrastructure;

namespace Phew.Tests.Push;

public class PushSubscriptionServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly FakeTimeProvider _timeProvider;
    private readonly string _tempDir;
    private readonly VapidKeyProvider _vapidKeyProvider;

    public PushSubscriptionServiceTests()
    {
        _dbFactory = new TestDbContextFactory();
        _timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero));
        _tempDir = Path.Combine(Path.GetTempPath(), $"rb-push-sub-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _vapidKeyProvider = new VapidKeyProvider(
            Options.Create(new VapidOptions
            {
                KeysFilePath = Path.Combine(_tempDir, "vapid.json"),
                Subject = "mailto:test@phew.local"
            }),
            NullLogger<VapidKeyProvider>.Instance);
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Theory]
    [InlineData(1, 14)]
    [InlineData(14, 1)]
    public async Task SendTestNotificationAsync_ShouldEnforce15SecondCooldownPerEndpoint(
        int elapsedSeconds,
        int expectedRemainingSeconds)
    {
        var client = new StubWebPushClient((_, _) => new WebPushSendResult(true, 201, null, false, false));
        var service = CreateService(client);

        const string endpoint1 = "https://fcm.googleapis.com/fcm/send/cooldown-1";
        const string endpoint2 = "https://fcm.googleapis.com/fcm/send/cooldown-2";
        await SubscribeValidAsync(service, endpoint1);
        await SubscribeValidAsync(service, endpoint2);

        // First call succeeds
        var first = await service.SendTestNotificationAsync(endpoint1);
        first.Success.Should().BeTrue();
        client.CallCount.Should().Be(1);

        // Second call within 15s is blocked without calling WebPushClient
        _timeProvider.Advance(TimeSpan.FromSeconds(elapsedSeconds));
        var blocked = await service.SendTestNotificationAsync(endpoint1);
        blocked.Success.Should().BeFalse();
        blocked.Message.Should().Contain($"Vänta {expectedRemainingSeconds} sekunder");
        client.CallCount.Should().Be(1);

        // Different endpoint is not blocked by endpoint1's cooldown
        var otherEndpoint = await service.SendTestNotificationAsync(endpoint2);
        otherEndpoint.Success.Should().BeTrue();
        client.CallCount.Should().Be(2);

        // Advancing past full 15s from first call allows endpoint1 again
        _timeProvider.Advance(TimeSpan.FromSeconds(15 - elapsedSeconds));
        var afterCooldown = await service.SendTestNotificationAsync(endpoint1);
        afterCooldown.Success.Should().BeTrue();
        client.CallCount.Should().Be(3);

        using var db = _dbFactory.CreateDbContext();
        var sub1 = await db.PushSubscriptions.SingleAsync(s => s.Endpoint == endpoint1);
        sub1.ConsecutiveFailures.Should().Be(0);
        sub1.LastSuccessAt.Should().Be(_timeProvider.GetUtcNow());
    }

    [Fact]
    public async Task SendTestNotificationAsync_WhenEndpointReturnsHttp410_ShouldDeactivateSubscription()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Gone));
        using var httpClient = new HttpClient(handler);
        var realClient = new WebPushClient(
            httpClient,
            _vapidKeyProvider,
            NullLogger<WebPushClient>.Instance,
            _timeProvider);

        var service = CreateService(realClient);
        const string endpoint = "https://fcm.googleapis.com/fcm/send/expired-410";
        await SubscribeValidAsync(service, endpoint);

        var result = await service.SendTestNotificationAsync(endpoint);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("avaktiverades");

        using var db = _dbFactory.CreateDbContext();
        var sub = await db.PushSubscriptions.SingleAsync(s => s.Endpoint == endpoint);
        sub.IsActive.Should().BeFalse();
        sub.ConsecutiveFailures.Should().Be(1);
        sub.LastFailureAt.Should().Be(_timeProvider.GetUtcNow());

        var status = await service.GetStatusAsync(endpoint);
        status.IsSubscribed.Should().BeFalse();
        status.ActiveDeviceCount.Should().Be(0);
    }

    [Fact]
    public async Task SubscribeOrUpdateAsync_WhenEndpointWasInactive_ReactivatesWithoutDuplicating()
    {
        var client = new StubWebPushClient((_, _) => new WebPushSendResult(true, 201, null, false, false));
        var service = CreateService(client);
        const string endpoint = "https://fcm.googleapis.com/fcm/send/reactivate-1";

        await SubscribeValidAsync(service, endpoint);
        await service.UnsubscribeAsync(endpoint);

        using (var db = _dbFactory.CreateDbContext())
        {
            var inactive = await db.PushSubscriptions.SingleAsync(s => s.Endpoint == endpoint);
            inactive.IsActive.Should().BeFalse();
        }

        await SubscribeValidAsync(service, endpoint);

        using (var db = _dbFactory.CreateDbContext())
        {
            var all = await db.PushSubscriptions.Where(s => s.Endpoint == endpoint).ToListAsync();
            all.Should().ContainSingle();
            all[0].IsActive.Should().BeTrue();
            all[0].ConsecutiveFailures.Should().Be(0);
        }
    }

    [Fact]
    public async Task SendTestNotificationAsync_WhenTransientNetworkFailureOccurs_DoesNotDeactivateSubscription()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Transient network error"));
        using var httpClient = new HttpClient(handler);
        var realClient = new WebPushClient(
            httpClient,
            _vapidKeyProvider,
            NullLogger<WebPushClient>.Instance,
            _timeProvider);

        var service = CreateService(realClient);
        const string endpoint = "https://fcm.googleapis.com/fcm/send/transient-net-1";
        await SubscribeValidAsync(service, endpoint);

        var result = await service.SendTestNotificationAsync(endpoint);

        result.Success.Should().BeFalse();

        using var db = _dbFactory.CreateDbContext();
        var sub = await db.PushSubscriptions.SingleAsync(s => s.Endpoint == endpoint);
        sub.IsActive.Should().BeTrue();
        sub.ConsecutiveFailures.Should().Be(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduleReminderUsesEncryptedWebPushWithShortTtl(bool recurring)
    {
        const string endpoint = "https://fcm.googleapis.com/fcm/send/school-test";
        var sends = 0;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            sends++;
            request.RequestUri!.AbsoluteUri.Should().Be(endpoint);
            request.Method.Should().Be(HttpMethod.Post);
            request.Headers.GetValues("TTL").Single().Should().Be("35");
            request.Headers.Authorization!.Scheme.Should().Be("vapid");
            request.Content!.Headers.ContentEncoding.Should().Contain("aes128gcm");
            return new(HttpStatusCode.Created);
        }));
        var client = new WebPushClient(http, _vapidKeyProvider, NullLogger<WebPushClient>.Instance, _timeProvider);
        await SubscribeValidAsync(CreateService(client), endpoint);
        await using var db = _dbFactory.CreateDbContext();
        var device = await db.PushSubscriptions.SingleAsync();
        var lesson = new ExternalCalendarEvent
        {
            CalendarSource = new() { Provider = CalendarSourceProvider.IcsSubscription,
                SubscriptionType = CalendarSubscriptionType.Schedule, OwnershipScope = CalendarOwnershipScope.Personal,
                OwnerFamilyMember = new() { Name = "Elev" }, DisplayName = "Skola" },
            ExternalEventId = "lesson", Title = recurring ? "Bild (7C/BL)\nBL" : "Bild", StartUtc = _timeProvider.GetUtcNow().AddMinutes(1),
            EndUtc = _timeProvider.GetUtcNow().AddHours(1)
        };
        db.ExternalCalendarEvents.Add(lesson);
        await db.SaveChangesAsync();
        var reminders = new ScheduleReminderService(_dbFactory, _timeProvider);
        if (recurring)
        {
            var input = new ScheduleRuleRequest(endpoint, device.Auth, SourceId: lesson.CalendarSourceId,
                OwnerId: lesson.CalendarSource.OwnerFamilyMemberId!.Value, ExternalEventId: "lesson");
            await reminders.RulesAsync("create", input);
            var subscriptions = CreateService(client);
            await subscriptions.UnsubscribeAsync(endpoint);
            await Assert.ThrowsAsync<ArgumentException>(() => reminders.RulesAsync("list", input));
            await subscriptions.SubscribeOrUpdateAsync(new(endpoint, device.P256dh, device.Auth, "Samma enhet"));
            (await reminders.RulesAsync("list", input)).Rules.Should().ContainSingle();
        }
        else
            await reminders.ExecuteAsync("create", null, new(lesson.CalendarSourceId, "lesson",
                lesson.CalendarSource.OwnerFamilyMemberId!.Value, endpoint, device.Auth, ScheduleReminderTiming.Start));
        _timeProvider.Advance(TimeSpan.FromSeconds(70));
        var scheduler = new CalendarReminderScheduler(_dbFactory, client, NullLogger<CalendarReminderScheduler>.Instance, _timeProvider);
        await scheduler.RunOnceAsync();
        await scheduler.RunOnceAsync();
        sends.Should().Be(1);
        (await db.CalendarReminderDeliveries.SingleAsync()).Status.Should().Be(CalendarReminderDeliveryStatus.Sent);
        if (recurring)
        {
            await SubscribeValidAsync(CreateService(client), endpoint);
            (await db.ScheduleReminderRules.AnyAsync()).Should().BeFalse();
        }
    }

    private PushSubscriptionService CreateService(IWebPushClient client) =>
        new(_dbFactory, _vapidKeyProvider, client, NullLogger<PushSubscriptionService>.Instance, _timeProvider);

    private static async Task SubscribeValidAsync(PushSubscriptionService service, string endpoint)
    {
        using var uaEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaParams = uaEcdh.ExportParameters(false);
        var uaPub = new byte[65];
        uaPub[0] = 0x04;
        Buffer.BlockCopy(uaParams.Q.X!, 0, uaPub, 1, 32);
        Buffer.BlockCopy(uaParams.Q.Y!, 0, uaPub, 33, 32);

        var result = await service.SubscribeOrUpdateAsync(new PushSubscriptionInput(
            Endpoint: endpoint,
            P256dh: Base64Url.EncodeToString(uaPub),
            Auth: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
            DeviceLabel: "Test-enhet"));
        result.Success.Should().BeTrue();
    }

    private sealed class StubWebPushClient(Func<PushSubscriptionEntity, string, WebPushSendResult> responder) : IWebPushClient
    {
        public int CallCount { get; private set; }

        public Task<WebPushSendResult> SendAsync(
            PushSubscriptionEntity subscription,
            string payloadJson,
            int ttlSeconds = 900,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(responder(subscription, payloadJson));
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FakeTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}
