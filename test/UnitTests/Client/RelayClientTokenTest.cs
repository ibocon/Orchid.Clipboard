using System.Collections.Concurrent;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Orchid.Core.Sync.Relay;
using Xunit;

namespace Orchid.UnitTest.Client;

/// <summary>
/// <see cref="SignalRClipboardRelayClient"/>의 액세스 토큰 전송을 루프백 허브로 검증하는 단위 테스트입니다.
/// </summary>
public sealed class RelayClientTokenTest : IAsyncLifetime
{
    private const string PairingId = "ABCDEF";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly ConcurrentQueue<string> _authorizationHeaders = new();
    private readonly Channel<HubCallerContext> _joins = Channel.CreateUnbounded<HubCallerContext>();
    private WebApplication? _server;
    private SignalRClipboardRelayClient? _sut;

    /// <summary>
    /// 요청별 <c>Authorization</c> 헤더를 기록하는 루프백 허브 서버를 시작합니다.
    /// </summary>
    /// <returns>비동기 작업</returns>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        builder.Services.AddTransient(_ => new RecordingHub(_joins.Writer));

        _server = builder.Build();
        _server.Use((context, next) =>
        {
            _authorizationHeaders.Enqueue(context.Request.Headers.Authorization.ToString());
            return next(context);
        });
        _server.MapHub<RecordingHub>("/hubs/clipboard");
        await _server.StartAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 클라이언트와 서버를 정리합니다.
    /// </summary>
    /// <returns>비동기 작업</returns>
    public async Task DisposeAsync()
    {
        if (_sut is not null)
        {
            await _sut.DisposeAsync().ConfigureAwait(false);
        }

        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task ConnectWhenTokenProviderGivenShouldSendBearerToken()
    {
        // Given
        _sut = CreateClient(new RelayOptions(GetHubUri(), () => Task.FromResult<string?>("test-token")));

        // When
        await _sut.ConnectAsync(PairingId).WaitAsync(Timeout);

        // Then
        _authorizationHeaders.Should().NotBeEmpty().And.OnlyContain(header => header == "Bearer test-token");
    }

    [Fact]
    public async Task ReconnectWhenConnectionLostShouldSendNewToken()
    {
        // Given
        int issued = 0;
        _sut = CreateClient(
            new RelayOptions(GetHubUri(), () => Task.FromResult<string?>($"token-{Interlocked.Increment(ref issued)}")));
        await _sut.ConnectAsync(PairingId).WaitAsync(Timeout);
        HubCallerContext firstConnection = await WaitForJoinAsync();
        string[] firstHeaders = [.. _authorizationHeaders];
        _authorizationHeaders.Clear();

        // When
        // HubCallerContext.Abort()는 재연결 금지를 알리며 닫으므로, 전송 연결을 끊어 연결 유실을 재현한다.
        firstConnection.GetHttpContext()!.Abort();
        await WaitForJoinAsync();

        // Then
        _authorizationHeaders.Should().NotBeEmpty()
            .And.OnlyContain(header => header.StartsWith("Bearer token-", StringComparison.Ordinal))
            .And.NotIntersectWith(firstHeaders);
    }

    [Fact]
    public async Task ConnectWhenTokenProviderOmittedShouldSendNoAuthorizationHeader()
    {
        // Given
        _sut = CreateClient(new RelayOptions(GetHubUri()));

        // When
        await _sut.ConnectAsync(PairingId).WaitAsync(Timeout);

        // Then
        _authorizationHeaders.Should().NotBeEmpty().And.OnlyContain(header => header.Length == 0);
    }

    private static SignalRClipboardRelayClient CreateClient(RelayOptions options)
    {
        return new SignalRClipboardRelayClient(options);
    }

    private Uri GetHubUri()
    {
        return new Uri(new Uri(_server!.Urls.Single()), "/hubs/clipboard");
    }

    private Task<HubCallerContext> WaitForJoinAsync()
    {
        return _joins.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
    }

    /// <summary>
    /// 페어링 가입 호출만 기록하는 허브입니다.
    /// </summary>
    /// <param name="joins">가입한 연결을 전달하는 채널</param>
    private sealed class RecordingHub(ChannelWriter<HubCallerContext> joins) : Hub
    {
        public Task JoinPairing(string pairingId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);
            return joins.WriteAsync(Context).AsTask();
        }
    }
}
