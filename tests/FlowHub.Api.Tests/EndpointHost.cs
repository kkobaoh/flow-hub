using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using FlowHub.Api.Composition;
using FlowHub.Identity.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FlowHub.Api.Tests;

/// <summary>
/// 画面の窓口を1つだけ開いて試すための、小さなサーバー。システムを丸ごと起動せず、窓口に渡す相手は偽物にできる。
/// ログインしている人とそのパーミッションは決めた値で、守り方（ログイン、パーミッション、CSRF トークン）は本物の窓口と同じものを通る。
/// </summary>
internal sealed class EndpointHost : IAsyncDisposable
{
    /// <summary>ログインしている人の ID。</summary>
    public const string User = "screen";

    private const string ValidToken = "valid";
    private const string SignedInHeader = "X-Test-SignedIn";

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private EndpointHost(WebApplication app, HttpClient client)
    {
        _app = app;
        _client = client;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <param name="map">試す窓口を開く。</param>
    /// <param name="permissions">ログインしている人のパーミッション。</param>
    public static async Task<EndpointHost> StartAsync(Action<IEndpointRouteBuilder> map, params string[] permissions)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(SignedInHandler.Name).AddScheme<AuthenticationSchemeOptions, SignedInHandler>(SignedInHandler.Name, _ => { });
        builder.Services.AddAuthorizationBuilder().AddPolicy(ScreenAuthorization.Ready, p => p.RequireAuthenticatedUser());
        builder.Services.AddSingleton<IAntiforgery, FixedAntiforgery>();
        var logins = DispatchProxy.Create<IUserLogins, OneAccountLogins>();
        ((OneAccountLogins)(object)logins).Account = new CurrentAccount(User, "テストのロール", permissions, DisplayLanguage.NotChosen);
        builder.Services.AddSingleton(logins);
        var app = builder.Build();
        map(app);
        await app.StartAsync(Token);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new EndpointHost(app, new HttpClient { BaseAddress = new Uri(address) });
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    public Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(string path, bool signedIn = true) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative)), signedIn);

    public Task<(HttpStatusCode Status, JsonNode? Body)> PostAsync(string path, string json = "{}", bool signedIn = true, bool validToken = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add(FixedAntiforgery.Header, validToken ? ValidToken : "invalid");
        return SendAsync(request, signedIn);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpRequestMessage message, bool signedIn)
    {
        using var request = message;
        if (signedIn)
        {
            request.Headers.Add(SignedInHeader, "yes");
        }

        using var response = await _client.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        return (response.StatusCode, body.Length == 0 ? null : JsonNode.Parse(body));
    }

    /// <summary>印のヘッダーが付いていれば、ログインしている人として通す（クレームの形は、本物のログインと同じ）。</summary>
    private sealed class SignedInHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey(SignedInHeader))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, User), new Claim("credential", "stamp"), new Claim("stage", "ready")], Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
        }
    }

    /// <summary>決めた文字だけを正しいトークンとみなす。</summary>
    private sealed class FixedAntiforgery : IAntiforgery
    {
        public const string Header = "X-FlowHub-CSRF";

        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(httpContext.Request.Headers[Header] == ValidToken);

        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();

        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();

        public Task ValidateRequestAsync(HttpContext httpContext) => throw new NotSupportedException();

        public void SetCookieTokenAndHeader(HttpContext httpContext) => throw new NotSupportedException();
    }
}

/// <summary>今のアカウントだけに答える、利用者のログイン。窓口の守り方が使うのは、これだけ（DispatchProxy は継いで使うので、sealed にしない）。</summary>
public class OneAccountLogins : DispatchProxy
{
    public CurrentAccount? Account { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.Name == nameof(IUserLogins.GetCurrentAccountAsync)
            ? Task.FromResult(Account)
            : throw new NotSupportedException(targetMethod?.Name);
}
