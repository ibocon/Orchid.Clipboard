using MediatR;
using Orchid.Service.Clipboard.Application.Command;
using Orchid.Service.Clipboard.Application.Common;

namespace Orchid.Service.Clipboard.Application.Handler;

/// <summary>
/// <see cref="PushClipboardCommand"/> 커맨드를 처리하여 요청한 사용자의 연결로 SignalR 전달을 수행하는 핸들러입니다.
/// </summary>
public sealed class PushClipboardCommandHandler : IRequestHandler<PushClipboardCommand, bool>
{
    private readonly IRealtimeBroadcastService _broadcastService;

    /// <summary>
    /// <see cref="PushClipboardCommandHandler"/> 클래스의 새 인스턴스를 초기화합니다.
    /// </summary>
    /// <param name="broadcastService">실시간 브로드캐스트 추상화 서비스</param>
    public PushClipboardCommandHandler(IRealtimeBroadcastService broadcastService)
    {
        _broadcastService = broadcastService ?? throw new ArgumentNullException(nameof(broadcastService));
    }

    /// <inheritdoc />
    public async Task<bool> Handle(PushClipboardCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 요청한 사용자의 디바이스로만 E2EE 암호화 페이로드 전달
        await _broadcastService.BroadcastAsync(request.UserId, request.Payload, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
