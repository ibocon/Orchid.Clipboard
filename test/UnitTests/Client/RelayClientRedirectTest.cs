using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orchid.Core.Sync.Relay;
using Xunit;

namespace Orchid.UnitTest.Client;

/// <summary>
/// 허브 서버가 다른 주소를 지시할 때 <see cref="SignalRClipboardRelayClient"/>가 토큰을 보내는 주소를 검증하는 단위 테스트입니다.
/// </summary>
public sealed class RelayClientRedirectTest : IAsyncLifetime
{
    private const string PairingId = "ABCDEF";
    private const string HubPath = "/hubs/clipboard";
    private const string BearerToken = "Bearer test-token";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly ConcurrentQueue<string> _targetAuthorizationHeaders = new();
    private readonly List<IAsyncDisposable> _disposables = [];

    /// <summary>
    /// 준비할 공용 상태가 없습니다.
    /// </summary>
    /// <returns>비동기 작업</returns>
    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// 클라이언트와 서버를 만든 순서의 반대로 정리합니다.
    /// </summary>
    /// <returns>비동기 작업</returns>
    public async Task DisposeAsync()
    {
        foreach (IAsyncDisposable disposable in Enumerable.Reverse(_disposables))
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task ConnectWhenRedirectedToRemoteHttpShouldThrow()
    {
        // Given
        Uri target = ToRemoteAddress(await StartHubAsync(HttpTransports.All));
        Uri origin = await StartServerAsync(
            "127.0.0.1",
            app => app.MapPost($"{HubPath}/negotiate", () => Results.Json(new { url = target })));
        SignalRClipboardRelayClient sut = CreateClient(origin);

        // When
        Exception? exception = await Record.ExceptionAsync(() => sut.ConnectAsync(PairingId).WaitAsync(Timeout));

        // Then
        _targetAuthorizationHeaders.Should().BeEmpty();
        exception.Should().BeOfType<InvalidOperationException>();
    }

    [Theory]
    [InlineData(HttpTransportType.ServerSentEvents)]
    [InlineData(HttpTransportType.LongPolling)]
    public async Task ConnectWhenTransportRedirectedToRemoteHttpShouldNotSendToken(HttpTransportType transport)
    {
        // Given
        // SignalR은 401을 받으면 HTTP 리디렉션으로 바뀐 주소에 토큰을 다시 붙여 재시도한다.
        Uri target = ToRemoteAddress(await StartServerAsync(
            "127.0.0.2",
            app => app.Run(context =>
            {
                _targetAuthorizationHeaders.Enqueue(context.Request.Headers.Authorization.ToString());
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            })));
        Uri origin = await StartServerAsync(
            "127.0.0.1",
            app =>
            {
                app.MapPost($"{HubPath}/negotiate", () => Results.Text(
                    $$"""{"connectionId":"test","availableTransports":[{"transport":"{{transport}}","transferFormats":["Text"]}]}"""));
                app.MapGet(HubPath, () => Results.Redirect(target.AbsoluteUri));
            });
        SignalRClipboardRelayClient sut = CreateClient(origin);

        // When
        Exception? exception = await Record.ExceptionAsync(() => sut.ConnectAsync(PairingId).WaitAsync(Timeout));

        // Then
        _targetAuthorizationHeaders.Should().NotBeEmpty().And.NotContain(BearerToken);
        exception.Should().NotBeNull();
    }

    [Theory]
    [InlineData(HttpTransportType.WebSockets)]
    [InlineData(HttpTransportType.ServerSentEvents)]
    [InlineData(HttpTransportType.LongPolling)]
    public async Task ConnectWhenRedirectedToLoopbackHttpShouldSendToken(HttpTransportType transport)
    {
        // Given
        Uri target = await StartHubAsync(transport);
        Uri origin = await StartServerAsync(
            "127.0.0.1",
            app => app.MapPost($"{HubPath}/negotiate", () => Results.Json(new { url = target })));
        SignalRClipboardRelayClient sut = CreateClient(origin);

        // When
        await sut.ConnectAsync(PairingId).WaitAsync(Timeout);

        // Then
        _targetAuthorizationHeaders.Should().NotBeEmpty().And.OnlyContain(header => header == BearerToken);
    }

    /// <summary>
    /// 같은 루프백 서버를 가리키지만 <see cref="Uri.IsLoopback"/>이 거짓인 주소로 바꿔, 외부로 나가지 않고 원격 주소를 재현합니다.
    /// </summary>
    /// <param name="address"><c>127.0.0.2</c>에서 대기하는 서버 주소</param>
    /// <returns>IPv4 매핑 IPv6 주소</returns>
    private static Uri ToRemoteAddress(Uri address)
    {
        Uri remote = new UriBuilder(address) { Host = "[::ffff:127.0.0.2]" }.Uri;
        remote.IsLoopback.Should().BeFalse();
        return remote;
    }

    private SignalRClipboardRelayClient CreateClient(Uri hubUri)
    {
        SignalRClipboardRelayClient client = new(
            new RelayOptions(hubUri, () => Task.FromResult<string?>("test-token")));
        _disposables.Add(client);
        return client;
    }

    private Task<Uri> StartHubAsync(HttpTransportType transports)
    {
        return StartServerAsync(
            "127.0.0.2",
            app =>
            {
                app.Use((context, next) =>
                {
                    _targetAuthorizationHeaders.Enqueue(context.Request.Headers.Authorization.ToString());
                    return next(context);
                });
                app.MapHub<JoinHub>(HubPath, options => options.Transports = transports);
            });
    }

    private async Task<Uri> StartServerAsync(string host, Action<WebApplication> configure)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{host}:0");
        builder.Services.AddSignalR();
        builder.Services.AddTransient(_ => new JoinHub());

        WebApplication server = builder.Build();
        _disposables.Add(server);
        configure(server);
        await server.StartAsync().ConfigureAwait(false);
        return new Uri(new Uri(server.Urls.Single()), HubPath);
    }

    /// <summary>
    /// 페어링 가입 호출을 받기만 하는 허브입니다.
    /// </summary>
    private sealed class JoinHub : Hub
    {
        public Task JoinPairing(string pairingId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);
            return Task.CompletedTask;
        }
    }
}
