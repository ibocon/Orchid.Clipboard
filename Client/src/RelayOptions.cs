namespace Orchid.Core.Sync.Relay;

/// <summary>
/// 클립보드 릴레이 허브 접속 옵션입니다.
/// </summary>
/// <param name="HubUri">
/// <c>/hubs/clipboard</c>까지 포함한 절대 URI. 토큰 공급자가 있으면 <c>https</c>여야 하며, loopback만 <c>http</c>를 허용합니다.
/// 연결 중에 서버가 이 조건에 맞지 않는 주소를 지시하면 토큰을 보내지 않고 실패합니다.
/// </param>
/// <param name="AccessTokenProvider">
/// 액세스 토큰 공급자. 연결할 때마다(자동 재연결 포함) 호출되므로 그 시점에 유효한 토큰을 반환해야 합니다.
/// 생략하면 토큰 없이 연결합니다.
/// </param>
public sealed record RelayOptions(Uri HubUri, Func<Task<string?>>? AccessTokenProvider = null);
