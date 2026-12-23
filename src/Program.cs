using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Orchid.Service.Clipboard.Application.Common;
using Orchid.Service.Clipboard.Infrastructure.Realtime;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string authority = GetRequiredSetting(builder.Configuration, "Authentication:Authority");
string audience = GetRequiredSetting(builder.Configuration, "Authentication:Audience");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // 토큰은 Authorization 헤더로만 받는다. 쿼리 문자열은 요청 로그에 남을 수 있어 읽지 않는다.
        options.Authority = authority;
        options.Audience = audience;
    });
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddScoped<IRealtimeBroadcastService, SignalRBroadcastService>();
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(Program).Assembly));

WebApplication app = builder.Build();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<ClipboardHub>("/hubs/clipboard", options => options.CloseOnAuthenticationExpiration = true)
    .RequireAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "Orchid.Service.Clipboard" }))
    .AllowAnonymous();

await app.RunAsync().ConfigureAwait(false);

static string GetRequiredSetting(IConfiguration configuration, string key)
{
    string? value = configuration[key];
    return string.IsNullOrWhiteSpace(value)
        ? throw new InvalidOperationException($"필수 설정 '{key}'이(가) 없습니다.")
        : value;
}
