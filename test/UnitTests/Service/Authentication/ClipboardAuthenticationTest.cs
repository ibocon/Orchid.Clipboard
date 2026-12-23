using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Orchid.Contract.Model;
using Orchid.Contract.Payload;
using Orchid.Contract.Request;
using Xunit;

namespace Orchid.UnitTest.Service;

/// <summary>
/// 테스트 서버로 토큰 검증, 사용자별 연결 분리, 토큰 로그 미노출을 검증하는 테스트입니다.
/// </summary>
public sealed class ClipboardAuthenticationTest : IDisposable
{
    private const string Issuer = "https://issuer.test/realms/orchid";
    private const string Audience = "orchid-clipboard";
    private const string PushPath = "/api/clipboard/push";
    private const string HubPath = "/hubs/clipboard";
    private const string NegotiatePath = HubPath + "/negotiate?negotiateVersion=1";
    private const string PairingId = "ABCDEF";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly SymmetricSecurityKey SigningKey = new(RandomNumberGenerator.GetBytes(32));

    private readonly CapturingLoggerProvider _logs = new();
    private readonly WebApplicationFactory<Program> _factory;

    public ClipboardAuthenticationTest()
    {
        _factory = CreateFactory(Issuer, Audience);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task AnonymousRequestToApiAndHubShouldBeUnauthorized()
    {
        // When
        (HttpStatusCode push, HttpStatusCode hub) = await RequestApiAndHubAsync(token: null);

        // Then
        push.Should().Be(HttpStatusCode.Unauthorized);
        hub.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expired")]
    [InlineData("signature")]
    public async Task InvalidTokenRequestToApiAndHubShouldBeUnauthorized(string defect)
    {
        // Given
        string token = defect switch
        {
            "issuer" => CreateToken("user-1", issuer: "https://other.test/realms/orchid"),
            "audience" => CreateToken("user-1", audience: "other-api"),
            "expired" => CreateToken("user-1", lifetime: TimeSpan.FromHours(-1)),
            _ => CreateToken("user-1", key: new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)))
        };

        // When
        (HttpStatusCode push, HttpStatusCode hub) = await RequestApiAndHubAsync(token);

        // Then
        push.Should().Be(HttpStatusCode.Unauthorized);
        hub.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ValidTokenRequestToApiAndHubShouldSucceed()
    {
        // When
        (HttpStatusCode push, HttpStatusCode hub) = await RequestApiAndHubAsync(CreateToken("user-1"));

        // Then
        push.Should().Be(HttpStatusCode.OK);
        hub.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnonymousHealthRequestShouldSucceed()
    {
        // Given
        using HttpClient client = _factory.CreateClient();

        // When
        using HttpResponseMessage response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        // Then
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("", Audience)]
    [InlineData(Issuer, "")]
    public void StartWhenAuthenticationSettingMissingShouldFail(string authority, string audience)
    {
        // Given
        using WebApplicationFactory<Program> factory = CreateFactory(authority, audience);

        // When
        Action act = () => factory.CreateClient().Dispose();

        // Then
        act.Should().Throw<InvalidOperationException>().WithMessage("*Authentication:*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PayloadShouldReachOnlySameUserWhenPairingIdIsShared(bool viaRest)
    {
        // Given
        string userToken = CreateToken("user-1");
        string otherToken = CreateToken("user-2");
        await using HubConnection sender = CreateConnection(userToken);
        await using HubConnection receiver = CreateConnection(userToken);
        await using HubConnection other = CreateConnection(otherToken);
        await using HubConnection otherSender = CreateConnection(otherToken);
        Task<EncryptedPayload> received = FirstPayloadAsync(receiver);
        Task<EncryptedPayload> otherReceived = FirstPayloadAsync(other);
        foreach (HubConnection connection in new[] { sender, receiver, other, otherSender })
        {
            await connection.StartAsync();
            await connection.InvokeAsync("JoinPairing", PairingId);
        }

        EncryptedPayload payload = CreatePayload();
        EncryptedPayload marker = CreatePayload();

        // When
        if (viaRest)
        {
            (await PushAsync(userToken, payload)).Should().Be(HttpStatusCode.OK);
        }
        else
        {
            await sender.InvokeAsync("SendClipboard", PairingId, payload);
        }

        // 다른 사용자가 처음 받은 내용이 뒤에 보낸 marker이면 앞의 payload는 전달되지 않은 것이다.
        await otherSender.InvokeAsync("SendClipboard", PairingId, marker);

        // Then
        (await received.WaitAsync(Timeout)).CipherText.Should().Equal(payload.CipherText);
        (await otherReceived.WaitAsync(Timeout)).CipherText.Should().Equal(marker.CipherText);
    }

    [Fact]
    public async Task HubConnectionShouldCloseWhenTokenExpires()
    {
        // Given
        await using HubConnection connection = CreateConnection(CreateToken("user-1", lifetime: TimeSpan.FromSeconds(4)));
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        // When
        await connection.StartAsync();
        await connection.InvokeAsync("JoinPairing", PairingId);

        // Then
        Func<Task> act = () => closed.Task.WaitAsync(Timeout);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task HeaderTokenShouldNotAppearInLogsEvenAtTraceLevel()
    {
        // Given
        using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Logging:LogLevel:Default", "Trace")
                .UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace"));
        string valid = CreateToken("user-1");
        string expired = CreateToken("user-1", lifetime: TimeSpan.FromHours(-1));

        // When
        await RequestApiAndHubAsync(valid, factory);
        await RequestApiAndHubAsync(expired, factory);
        await using (HubConnection connection = CreateConnection(valid, factory))
        {
            await connection.StartAsync();
            await connection.InvokeAsync("JoinPairing", PairingId);
        }

        // Then
        _logs.Messages.Should().Contain(m => m.Contains(PushPath, StringComparison.Ordinal), "Trace 로그가 수집돼야 한다");
        ShouldNotLogToken(valid);
        ShouldNotLogToken(expired);
    }

    [Fact]
    public async Task QueryStringTokenShouldBeRejectedAndNotLogged()
    {
        // Given
        string token = CreateToken("user-1");
        using HttpClient client = _factory.CreateClient();

        // When
        using HttpResponseMessage response =
            await client.PostAsync(new Uri($"{NegotiatePath}&access_token={token}", UriKind.Relative), content: null);

        // Then
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ShouldNotLogToken(token);
    }

    private static EncryptedPayload CreatePayload()
    {
        return new(Guid.NewGuid(), RandomNumberGenerator.GetBytes(16), [2], [3], "AES-256-GCM", DateTimeOffset.UtcNow);
    }

    private static string CreateToken(
        string userId,
        string issuer = Issuer,
        string audience = Audience,
        TimeSpan? lifetime = null,
        SecurityKey? key = null)
    {
        DateTime expires = DateTime.UtcNow + (lifetime ?? TimeSpan.FromMinutes(10));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = expires.AddHours(-1),
            IssuedAt = expires.AddHours(-1),
            Expires = expires,
            Claims = new Dictionary<string, object> { ["sub"] = userId },
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.HmacSha256)
        });
    }

    private static Task<EncryptedPayload> FirstPayloadAsync(HubConnection connection)
    {
        TaskCompletionSource<EncryptedPayload> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<EncryptedPayload>("OnClipboardReceived", payload => first.TrySetResult(payload));
        return first.Task;
    }

    private WebApplicationFactory<Program> CreateFactory(string authority, string audience)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Authentication:Authority", authority);
            builder.UseSetting("Authentication:Audience", audience);
            builder.ConfigureLogging(logging => logging.AddProvider(_logs));

            // 발급자 메타데이터와 서명 키만 고정해 네트워크 없이 서비스의 검증 설정을 그대로 쓴다.
            OpenIdConnectConfiguration metadata = new() { Issuer = Issuer };
            metadata.SigningKeys.Add(SigningKey);
            builder.ConfigureServices(services => services.Configure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme,
                options => options.Configuration = metadata));
        });
    }

    private HubConnection CreateConnection(string token, WebApplicationFactory<Program>? factory = null)
    {
        WebApplicationFactory<Program> host = factory ?? _factory;
        return new HubConnectionBuilder()
            .WithUrl(new Uri(host.Server.BaseAddress, HubPath), options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                options.HttpMessageHandlerFactory = _ => host.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
    }

    private async Task<(HttpStatusCode Push, HttpStatusCode Hub)> RequestApiAndHubAsync(
        string? token,
        WebApplicationFactory<Program>? factory = null)
    {
        HttpStatusCode push = await PushAsync(token, CreatePayload(), factory).ConfigureAwait(false);
        using HttpClient client = CreateClient(token, factory);
        using HttpResponseMessage hub = await client.PostAsync(new Uri(NegotiatePath, UriKind.Relative), content: null).ConfigureAwait(false);
        return (push, hub.StatusCode);
    }

    private async Task<HttpStatusCode> PushAsync(
        string? token,
        EncryptedPayload payload,
        WebApplicationFactory<Program>? factory = null)
    {
        using HttpClient client = CreateClient(token, factory);
        PushClipboardRequest request = new(Guid.NewGuid(), DevicePlatform.Windows, ContentType.Text, payload);
        using HttpResponseMessage response = await client.PostAsJsonAsync(new Uri(PushPath, UriKind.Relative), request).ConfigureAwait(false);
        return response.StatusCode;
    }

    private HttpClient CreateClient(string? token, WebApplicationFactory<Program>? factory)
    {
        HttpClient client = (factory ?? _factory).CreateClient();
        client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private void ShouldNotLogToken(string token)
    {
        // 서명을 뺀 앞부분만 남아도 노출이므로 페이로드 조각으로 검사한다.
        string[] segments = token.Split('.');
        _logs.Messages.Should().NotContain(m =>
            m.Contains(segments[1], StringComparison.Ordinal) || m.Contains(segments[2], StringComparison.Ordinal));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            _messages.Enqueue(state.ToString() ?? string.Empty);
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _messages.Enqueue($"{formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }
}
