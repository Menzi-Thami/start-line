using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StartLine.Application.Features.Notifications;
using StartLine.Infrastructure.Push;

namespace StartLine.Integration.Tests;

/// <summary>Real encryption/HTTP adapter, fake transport. No test calls any provider.</summary>
public sealed class WebPushSenderTests
{
    private const string Endpoint = "https://web.push.apple.com/synthetic-private-endpoint";

    [Theory]
    [InlineData(201, true)]
    [InlineData(404, false)]
    [InlineData(410, false)]
    public async Task Acceptance_and_expiry_are_distinct_and_logs_contain_only_the_provider(int status, bool accepted)
    {
        using var transport = new Transport(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using var http = new HttpClient(transport);
        var log = new CaptureLog();
        var (options, address) = Keys();
        var sender = new WebPushSender(http, Options.Create(options), log);
        (await sender.SendAsync(address, Message, CancellationToken.None)).ShouldBe(accepted);
        transport.Calls.ShouldBe(1);
        string.Join(" ", log.Messages).ShouldContain("web.push.apple.com");
        string.Join(" ", log.Messages).ShouldNotContain("synthetic-private-endpoint");
        string.Join(" ", log.Messages).ShouldNotContain(address.Auth);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task Rejection_is_redacted_and_never_automatically_retried(int status)
    {
        using var transport = new Transport(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using var http = new HttpClient(transport);
        var (options, address) = Keys();
        var sender = new WebPushSender(http, Options.Create(options), new CaptureLog());
        var error = await Should.ThrowAsync<PushUnavailableException>(() => sender.SendAsync(address, Message, CancellationToken.None));
        error.ToString().ShouldNotContain("synthetic-private-endpoint");
        error.InnerException.ShouldBeNull();
        transport.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task An_uncertain_network_failure_does_not_leak_the_endpoint_or_retry()
    {
        using var transport = new Transport(_ => throw new HttpRequestException($"Cannot reach {Endpoint}"));
        using var http = new HttpClient(transport);
        var (options, address) = Keys();
        var sender = new WebPushSender(http, Options.Create(options), new CaptureLog());
        var error = await Should.ThrowAsync<PushUnavailableException>(() => sender.SendAsync(address, Message, CancellationToken.None));
        error.ToString().ShouldNotContain("synthetic-private-endpoint");
        transport.Calls.ShouldBe(1);
    }

    private static readonly PushMessage Message = new("Test", "Synthetic payload", "/?view=account&settings=notifications", "device-test");

    private static (PushOptions Options, PushAddress Address) Keys()
    {
        using var vapid = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var recipient = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pair = vapid.ExportParameters(true);
        var device = recipient.ExportParameters(false);
        return (new PushOptions
        {
            PublicKey = Base64Url.EncodeToString([0x04, .. pair.Q.X!, .. pair.Q.Y!]),
            PrivateKey = Base64Url.EncodeToString(pair.D!),
            Subject = "mailto:push@example.test",
        }, new(Endpoint, Base64Url.EncodeToString([0x04, .. device.Q.X!, .. device.Q.Y!]), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))));
    }

    private sealed class Transport(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return send(request);
        }
    }

    private sealed class CaptureLog : ILogger<WebPushSender>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
