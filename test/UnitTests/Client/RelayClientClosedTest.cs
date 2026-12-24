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
/// <see cref="SignalRClipboardRelayClient"/>의 연결 종료 알림을 루프백 허브로 검증하는 단위 테스트입니다.
/// </summary>
public sealed class RelayClientClosedTest : IAsyncLifetime
{
    private const string PairingId = "ABCDEF";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    // HubConnection은 종료 이벤트를 기다리지 않고 따로 실행하므로, 늦게 오는 호출까지 세려고 기다리는 시간
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);

    private readonly Channel<HubCallerContext> _joins = Channel.CreateUnbounded<HubCallerContext>();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closedCount;
    private WebApplication? _server;
    private SignalRClipboardRelayClient? _sut;

    /// <summary>
    /// 루프백 허브 서버를 시작하고 <c>Closed</c>를 구독한 클라이언트를 연결합니다.
    /// </summary>
    /// <returns>비동기 작업</returns>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        builder.Services.AddTransient(_ => new JoinHub(_joins.Writer));

        _server = builder.Build();
        _server.MapHub<JoinHub>("/hubs/clipboard");
        await _server.StartAsync().ConfigureAwait(false);

        _sut = CreateClient(
            new RelayOptions(new Uri(new Uri(_server.Urls.Single()), "/hubs/clipboard")));
        _sut.Closed += _ =>
        {
            Interlocked.Increment(ref _closedCount);
            _closed.TrySetResult();
            return Task.CompletedTask;
        };
        await _sut.ConnectAsync(PairingId).WaitAsync(Timeout).ConfigureAwait(false);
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
    public async Task ClosedWhenServerEndsConnectionShouldNotify()
    {
        // Given
        HubCallerContext connection = await _joins.Reader.ReadAsync().AsTask().WaitAsync(Timeout);

        // When
        // Abort()는 재연결 금지를 알리며 닫으므로 재시도 없이 연결이 끝난다.
        connection.Abort();
        await _closed.Task.WaitAsync(Timeout);
        await Task.Delay(SettleTime);

        // Then
        Volatile.Read(ref _closedCount).Should().Be(1);
    }

    [Fact]
    public async Task ClosedWhenClientDisposedShouldNotNotify()
    {
        // When
        await _sut!.DisposeAsync().AsTask().WaitAsync(Timeout);
        await Task.Delay(SettleTime);

        // Then
        Volatile.Read(ref _closedCount).Should().Be(0);
    }

    private static SignalRClipboardRelayClient CreateClient(RelayOptions options)
    {
        return new SignalRClipboardRelayClient(options);
    }

    /// <summary>
    /// 페어링에 가입한 연결을 테스트에 전달하는 허브입니다.
    /// </summary>
    /// <param name="joins">가입한 연결을 전달하는 채널</param>
    private sealed class JoinHub(ChannelWriter<HubCallerContext> joins) : Hub
    {
        public Task JoinPairing(string pairingId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);
            return joins.WriteAsync(Context).AsTask();
        }
    }
}
