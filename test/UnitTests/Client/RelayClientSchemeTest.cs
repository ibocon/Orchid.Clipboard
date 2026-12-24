using FluentAssertions;
using Orchid.Core.Sync.Relay;
using Xunit;

namespace Orchid.UnitTest.Client;

/// <summary>
/// 토큰 공급자가 있을 때 <see cref="SignalRClipboardRelayClient"/>가 허용하는 허브 주소를 검증하는 단위 테스트입니다.
/// </summary>
public sealed class RelayClientSchemeTest
{
    [Fact]
    public void CreateWhenTokenProviderWithRemoteHttpShouldThrow()
    {
        // Given
        RelayOptions options = CreateOptions("http://example.test/hubs/clipboard");

        // When
        Action act = () => _ = new SignalRClipboardRelayClient(options);

        // Then
        act.Should().Throw<ArgumentException>().WithParameterName("options");
    }

    [Theory]
    [InlineData("https://example.test/hubs/clipboard")]
    [InlineData("http://localhost/hubs/clipboard")]
    [InlineData("http://127.0.0.1/hubs/clipboard")]
    [InlineData("http://[::1]/hubs/clipboard")]
    public void CreateWhenTokenProviderWithAllowedUriShouldNotThrow(string hubUri)
    {
        // Given
        RelayOptions options = CreateOptions(hubUri);

        // When
        Action act = () => _ = new SignalRClipboardRelayClient(options);

        // Then
        act.Should().NotThrow();
    }

    private static RelayOptions CreateOptions(string hubUri)
    {
        return new RelayOptions(new Uri(hubUri), () => Task.FromResult<string?>("test-token"));
    }
}
