using Microsoft.AspNetCore.SignalR.Client;
using Orchid.Contract.Payload;

namespace Orchid.Core.Sync.Relay;

/// <summary>
/// <see cref="HubConnection"/> 기반 릴레이 클라이언트 구현체입니다.
/// </summary>
public sealed class SignalRClipboardRelayClient : IClipboardRelayClient
{
    private readonly HubConnection _connection;
    private bool _disposed;

    /// <summary>
    /// <see cref="SignalRClipboardRelayClient"/> 클래스의 새 인스턴스를 초기화합니다.
    /// </summary>
    /// <param name="options">허브 접속 옵션</param>
    /// <exception cref="ArgumentException">토큰 공급자가 있는데 주소가 <c>https</c>도 loopback <c>http</c>도 아닌 경우</exception>
    public SignalRClipboardRelayClient(RelayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.AccessTokenProvider is not null && !IsTokenAllowed(options.HubUri))
        {
            throw new ArgumentException("액세스 토큰은 https 연결로만 보낼 수 있습니다.", nameof(options));
        }

        _connection = new HubConnectionBuilder()
            .WithUrl(options.HubUri, http =>
            {
                http.AccessTokenProvider = options.AccessTokenProvider;
                if (options.AccessTokenProvider is not null)
                {
                    http.HttpMessageHandlerFactory = inner => new TokenAddressHandler(inner);
                }
            })
            .WithAutomaticReconnect()
            .Build();
        _connection.On<EncryptedPayload>("OnClipboardReceived", OnReceivedAsync);
        _connection.Closed += OnClosedAsync;
    }

    /// <inheritdoc />
    public event Func<EncryptedPayload, Task>? PayloadReceived;

    /// <inheritdoc />
    public event Func<Exception?, Task>? Closed;

    /// <inheritdoc />
    public async Task ConnectAsync(string pairingId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pairingId);

        _connection.Reconnected += _ => _connection.InvokeAsync("JoinPairing", pairingId);
        await
            _connection.StartAsync(cancellationToken)
            .ConfigureAwait(false);
        await
            _connection.InvokeAsync("JoinPairing", pairingId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task SendAsync(string pairingId, EncryptedPayload payload, CancellationToken cancellationToken = default)
    {
        return _connection.InvokeAsync("SendClipboard", pairingId, payload, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _connection.DisposeAsync();
    }

    private static bool IsTokenAllowed(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }

    private Task OnReceivedAsync(EncryptedPayload payload)
    {
        Func<EncryptedPayload, Task>? handler = PayloadReceived;
        return handler is null ? Task.CompletedTask : handler(payload);
    }

    private Task OnClosedAsync(Exception? error)
    {
        Func<Exception?, Task>? handler = Closed;
        return _disposed || handler is null ? Task.CompletedTask : handler(error);
    }

    /// <summary>
    /// 서버가 지시한 새 주소를 포함해, 토큰을 보낼 수 없는 주소로 가는 SignalR 요청을 막습니다.
    /// </summary>
    /// <remarks>
    /// WebSocket 연결은 이 처리기를 거치지 않지만, 같은 주소로 하는 HTTP 협상이 먼저 성공해야 시작합니다.
    /// 협상을 건너뛰도록 설정하면 이 전제가 깨집니다.
    /// </remarks>
    /// <param name="inner">실제로 요청을 보내는 처리기</param>
    private sealed class TokenAddressHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return request.RequestUri is { } uri && IsTokenAllowed(uri)
                ? base.SendAsync(request, cancellationToken)
                : throw new InvalidOperationException("액세스 토큰은 https 연결로만 보낼 수 있습니다.");
        }
    }
}
