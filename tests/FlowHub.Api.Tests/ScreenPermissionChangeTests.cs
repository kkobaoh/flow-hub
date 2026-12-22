using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR.Client;

namespace FlowHub.Api.Tests;

/// <summary>
/// ロールやパーミッションを保存したら、そのロールを持つ人の画面とのつながり（SignalR）をサーバーが切るテスト
/// （docs/screens.md「共通の認可規則」。2026-12-10 に決定）。
/// </summary>
public sealed class ScreenPermissionChangeTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task ロールのパーミッションを保存したらそのロールの人の画面だけを切る()
    {
        await using var screens = await PrepareAsync();

        using var saved = await AdminSendAsync("/identity/user/roles/permissions", """[{"roleId":"viewer","permission":"manualMove","enabled":true}]""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await screens.Viewer.Closed;
        Assert.Equal(HubConnectionState.Connected, screens.Operator.Connection.State);
    }

    [Fact]
    public async Task ロールの名前や時間を保存したらそのロールの人の画面だけを切る()
    {
        await using var screens = await PrepareAsync();

        using var saved = await AdminSendAsync("/identity/user/roles/save", """{"roleId":"operator","name":"運用2","minutes":"480"}""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await screens.Operator.Closed;
        Assert.Equal(HubConnectionState.Connected, screens.Viewer.Connection.State);
    }

    [Fact]
    public async Task 利用者のロールを変えたらその人の画面だけを切る()
    {
        await using var screens = await PrepareAsync();

        using var changed = await AdminSendAsync("/identity/user/users/role", """{"userId":"operator1","roleId":"viewer"}""");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        await screens.Operator.Closed;
        Assert.Equal(HubConnectionState.Connected, screens.Viewer.Connection.State);
    }

    [Fact]
    public async Task 仮パスワードを出し直したらその人の画面だけを切る()
    {
        // 画面へ送るときは、つないだときに読んだ利用者の情報を使い回すので、利用者の情報が変わったら切る（R17。2026-12-21 にユーザーが決定）
        await using var screens = await PrepareAsync();

        using var issued = await AdminSendAsync("/identity/user/users/temporary-password", """{"userId":"operator1"}""");
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);

        await screens.Operator.Closed;
        Assert.Equal(HubConnectionState.Connected, screens.Viewer.Connection.State);
    }

    [Fact]
    public async Task 自分のパスワードを変えたらその人の画面だけを切る()
    {
        await using var screens = await PrepareAsync();

        await screens.Operator.PostAsync("/identity/user/password", """{"currentPassword":"changed-password","password":"changed-again"}""");

        await screens.Operator.Closed;
        Assert.Equal(HubConnectionState.Connected, screens.Viewer.Connection.State);
    }

    [Fact]
    public async Task 断られた保存では画面を切らない()
    {
        await using var screens = await PrepareAsync();

        using var refused = await AdminSendAsync("/identity/user/roles/permissions", """[{"roleId":"viewer","permission":"userAdmin","enabled":true}]""");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var saved = await AdminSendAsync("/identity/user/roles/permissions", """[{"roleId":"operator","permission":"manualMove","enabled":true}]""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await screens.Operator.Closed; // 後の保存で切れるまで待ってから、前の断られた保存で切れていないことを確かめる
        Assert.Equal(HubConnectionState.Connected, screens.Viewer.Connection.State);
    }

    /// <summary>管理者（screen）でログインし、閲覧のみの viewer1 と運用の operator1 を作って、それぞれの画面をつなぐ。</summary>
    private async Task<Screens> PrepareAsync()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        await ServeSignedInScreenAsync(system);
        var viewerPassword = await AddUserAsync("viewer1");
        var operatorPassword = await AddUserAsync("operator1");
        using var role = await AdminSendAsync("/identity/user/users/role", """{"userId":"operator1","roleId":"operator"}""");
        Assert.Equal(HttpStatusCode.OK, role.StatusCode);
        var viewer = await ConnectAsAsync("viewer1", viewerPassword);
        var @operator = await ConnectAsAsync("operator1", operatorPassword);
        return new Screens(viewer, @operator);
    }

    private async Task<HttpResponseMessage> AdminSendAsync(string path, string json) => await Send(path, json, await FormToken("/identity/user/session"));

    private async Task<string> AddUserAsync(string userId)
    {
        using var added = await AdminSendAsync("/identity/user/users", new JsonObject { ["userId"] = userId }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        return JsonNode.Parse(await added.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
    }

    /// <summary>別の端末としてログインし（仮パスワードも変える）、画面をつなぐ。</summary>
    private async Task<Screen> ConnectAsAsync(string userId, string temporaryPassword)
    {
        var cookies = new CookieContainer();
        var baseAddress = _client!.BaseAddress!;

        // その端末として送る（CSRF のトークンは、tokenPath から読む）
        async Task PostAsync(string path, string json, string tokenPath)
        {
            using var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = baseAddress };
            var csrf = JsonNode.Parse(await client.GetStringAsync(new Uri(tokenPath, UriKind.Relative), Token))!["requestToken"]!.GetValue<string>();
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
            request.Headers.Add("X-FlowHub-CSRF", csrf);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, Token);
            response.EnsureSuccessStatusCode();
        }

        await PostAsync("/identity/user/login", new JsonObject { ["userId"] = userId, ["password"] = temporaryPassword }.ToJsonString(), "/identity/user/form");
        await PostAsync("/identity/user/initial-password", """{"password":"changed-password"}""", "/identity/user/session");

        var connection = new HubConnectionBuilder().WithUrl(new Uri(baseAddress, "/hubs/screen"), options => options.Cookies = cookies).Build();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await connection.StartAsync(Token);
        return new Screen(connection, closed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token), (path, json) => PostAsync(path, json, "/identity/user/session"));
    }

    /// <param name="PostAsync">その画面の端末として送る（パス、JSON）。</param>
    private sealed record Screen(HubConnection Connection, Task Closed, Func<string, string, Task> PostAsync);

    private sealed record Screens(Screen Viewer, Screen Operator) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Viewer.Connection.DisposeAsync();
            await Operator.Connection.DisposeAsync();
        }
    }
}
