using System.Security.Claims;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Orchid.Contract.Model;
using Orchid.Contract.Payload;
using Orchid.Contract.Request;
using Orchid.Service.Clipboard.Api.Controller;
using Orchid.Service.Clipboard.Application.Command;
using Xunit;

namespace Orchid.UnitTest.Service;

/// <summary>
/// <see cref="ClipboardController"/>의 HTTP 응답 매핑(200 Ok 및 400 BadRequest) 동작을 검증하는 단위 테스트입니다.
/// </summary>
public sealed class ClipboardControllerTest
{
    [Fact]
    public async Task PushWhenSenderSucceedsShouldReturnOk()
    {
        // Given
        Mock<ISender> senderMock = new();
        senderMock.Setup(s => s.Send(It.IsAny<PushClipboardCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        ClipboardController controller = CreateController(senderMock.Object, "user-1");
        EncryptedPayload payload = new(Guid.NewGuid(), [1], [2], [3], "AES", DateTimeOffset.UtcNow);
        PushClipboardRequest request = new(Guid.NewGuid(), DevicePlatform.Windows, ContentType.Text, payload);

        // When
        IActionResult response = await controller.Push(request, CancellationToken.None);

        // Then
        response.Should().BeOfType<OkObjectResult>();
        senderMock.Verify(
            s => s.Send(new PushClipboardCommand("user-1", request.DeviceId, payload), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task PushWhenSenderFailsShouldReturnBadRequest()
    {
        // Given
        Mock<ISender> senderMock = new();
        senderMock.Setup(s => s.Send(It.IsAny<PushClipboardCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        ClipboardController controller = CreateController(senderMock.Object, "user-1");
        EncryptedPayload payload = new(Guid.NewGuid(), [1], [2], [3], "AES", DateTimeOffset.UtcNow);
        PushClipboardRequest request = new(Guid.NewGuid(), DevicePlatform.Windows, ContentType.Text, payload);

        // When
        IActionResult response = await controller.Push(request, CancellationToken.None);

        // Then
        response.Should().BeOfType<BadRequestResult>();
    }

    [Fact]
    public async Task PushWhenUserIdMissingShouldReturnUnauthorizedWithoutSending()
    {
        // Given
        Mock<ISender> senderMock = new();
        ClipboardController controller = CreateController(senderMock.Object, userId: null);
        EncryptedPayload payload = new(Guid.NewGuid(), [1], [2], [3], "AES", DateTimeOffset.UtcNow);
        PushClipboardRequest request = new(Guid.NewGuid(), DevicePlatform.Windows, ContentType.Text, payload);

        // When
        IActionResult response = await controller.Push(request, CancellationToken.None);

        // Then
        response.Should().BeOfType<UnauthorizedResult>();
        senderMock.VerifyNoOtherCalls();
    }

    private static ClipboardController CreateController(ISender sender, string? userId)
    {
        Claim[] claims = userId is null ? [] : [new Claim(ClaimTypes.NameIdentifier, userId)];
        return new ClipboardController(sender)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
            }
        };
    }
}
