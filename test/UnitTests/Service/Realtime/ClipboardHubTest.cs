using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using Orchid.Contract.Payload;
using Orchid.Service.Clipboard.Infrastructure.Realtime;
using Xunit;

namespace Orchid.UnitTest.Service;

/// <summary>
/// <see cref="ClipboardHub"/>의 사용자별 페어링 그룹 격리 중계를 검증하는 단위 테스트입니다.
/// </summary>
public sealed class ClipboardHubTest
{
    private static readonly EncryptedPayload Payload = new(Guid.NewGuid(), [1], [2], [3], "AES-256-GCM", DateTimeOffset.UtcNow);

    [Fact]
    public async Task JoinPairingWhenPairingIdGivenShouldAddConnectionToGroup()
    {
        // Given
        Mock<IGroupManager> groups = new();
        ClipboardHub sut = CreateHub(groups.Object, new Mock<IHubCallerClients>().Object);

        // When
        await sut.JoinPairing("ABCDEF");

        // Then
        groups.Verify(g => g.AddToGroupAsync("conn-1", "user-1:ABCDEF", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendClipboardWhenPayloadGivenShouldRelayOnlyToOthersInGroup()
    {
        // Given
        Mock<IClientProxy> groupProxy = new();
        Mock<IHubCallerClients> clients = new();
        clients.Setup(c => c.OthersInGroup("user-1:ABCDEF")).Returns(groupProxy.Object);
        ClipboardHub sut = CreateHub(new Mock<IGroupManager>().Object, clients.Object);

        // When
        await sut.SendClipboard("ABCDEF", Payload);

        // Then
        groupProxy.Verify(
            p => p.SendCoreAsync("OnClipboardReceived", It.Is<object?[]>(a => ReferenceEquals(a[0], Payload)), It.IsAny<CancellationToken>()),
            Times.Once);
        clients.Verify(c => c.Others, Times.Never);
        clients.Verify(c => c.All, Times.Never);
    }

    [Fact]
    public async Task SendClipboardWhenPairingIdBlankShouldThrow()
    {
        // Given
        ClipboardHub sut = CreateHub(new Mock<IGroupManager>().Object, new Mock<IHubCallerClients>().Object);

        // When
        Func<Task> act = () => sut.SendClipboard(" ", Payload);

        // Then
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SamePairingIdForDifferentUsersShouldUseDifferentGroups()
    {
        // Given
        List<string> joined = [];
        Mock<IGroupManager> groups = new();
        groups.Setup(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, group, _) => joined.Add(group))
            .Returns(Task.CompletedTask);
        IHubCallerClients clients = new Mock<IHubCallerClients>().Object;

        // When
        await CreateHub(groups.Object, clients, "user-1").JoinPairing("ABCDEF");
        await CreateHub(groups.Object, clients, "user-2").JoinPairing("ABCDEF");

        // Then
        joined.Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task JoinPairingWhenPairingIdContainsSeparatorShouldThrow()
    {
        // Given
        Mock<IGroupManager> groups = new();
        ClipboardHub sut = CreateHub(groups.Object, new Mock<IHubCallerClients>().Object);

        // When
        Func<Task> act = () => sut.JoinPairing("user-2:ABCDEF");

        // Then
        await act.Should().ThrowAsync<ArgumentException>();
        groups.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task JoinPairingWhenUserIdMissingShouldThrow()
    {
        // Given
        Mock<IGroupManager> groups = new();
        ClipboardHub sut = CreateHub(groups.Object, new Mock<IHubCallerClients>().Object, userId: null);

        // When
        Func<Task> act = () => sut.JoinPairing("ABCDEF");

        // Then
        await act.Should().ThrowAsync<HubException>();
        groups.VerifyNoOtherCalls();
    }

    private static ClipboardHub CreateHub(IGroupManager groups, IHubCallerClients clients, string? userId = "user-1")
    {
        Mock<HubCallerContext> context = new();
        context.SetupGet(c => c.ConnectionId).Returns("conn-1");
        context.SetupGet(c => c.UserIdentifier).Returns(userId);
        return new ClipboardHub
        {
            Groups = groups,
            Clients = clients,
            Context = context.Object
        };
    }
}
