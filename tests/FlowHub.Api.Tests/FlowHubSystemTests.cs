using System.Text.Json;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.Agv;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.Simulator;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立て（起動して DB を開き、各コンテキストをつなぎ、AGV との通信の窓口を開く）のテスト。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemTests : IAsyncDisposable
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly AgvSerialNumber Agv3 = new("AG0003");
    private static readonly PanelId A = new("A");
    private static readonly PanelId S = new("S");
    private static readonly PanelId D = new("D");
    private static readonly CarrierTypeId CarrierX = new("X");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flowhub-tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingLoggerProvider _logs = new();
    private readonly ILoggerFactory _loggerFactory;
    private FlowHubSystem? _system;
    private WebApplication? _app;
    private HttpClient? _client;
    private readonly CookieContainer _cookies = new();

    public FlowHubSystemTests() => _loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(_logs));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DatabaseOptions Database => new() { Provider = DatabaseProvider.Sqlite, SqliteDirectory = _directory };

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _system?.Dispose();
        _loggerFactory.Dispose();
        _logs.Dispose();
        await DeleteDirectoryAsync(_directory);
    }

    /// <summary>
    /// DB のファイルを置いたディレクトリを消す。
    /// </summary>
    /// <remarks>
    /// 画面がつないだときの送り（ハブの OnConnectedAsync）は、テストが最初の様子を受け取ったあとも、残りの様子を送るために DB を読み続けている。
    /// アプリを止めても、取り消された読み込みが DB のファイルを手放すまで少しかかるので、消せるまで少し待ってやり直す。
    /// </remarks>
    private static async Task DeleteDirectoryAsync(string directory)
    {
        for (var attempt = 1; ; attempt++)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (!Directory.Exists(directory))
            {
                return;
            }

            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    /// <summary>
    /// 構成を DB に入れる。A（通常）に、S（ステーションの受け渡し）と D（装置の受け渡し）がつながる。
    /// </summary>
    /// <param name="trafficAgvs">交通整理に登録する AGV。</param>
    /// <param name="dispatchingAgvs">配車に登録する AGV。</param>
    private async Task SeedAsync(AgvSerialNumber[] trafficAgvs, AgvSerialNumber[] dispatchingAgvs)
    {
        var options = Database;
        var map = await MapDatabase.OpenAsync(b => Databases.Configure(b, options, MapDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        map.Publish(MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(S, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, S, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [A] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [S] = new(new GridPosition(0, 0), CrossOffset.None, new Outline(-500, -1200, 2000, 1500)),
                [D] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
            })).Snapshot!);

        var traffic = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await traffic.AddAgvTypeAsync("small", new MotionProfile(500, 250, 90), Token);
        foreach (var agv in trafficAgvs)
        {
            await traffic.AddAgvAsync(agv, "small", Token);
        }

        var dispatching = await DispatchingDatabase.OpenAsync(b => Databases.Configure(b, options, DispatchingDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);
        foreach (var agv in dispatchingAgvs)
        {
            await dispatching.AddAgvAsync(agv, "small", CarrierX, Token);
        }
    }

    [Fact]
    public async Task 最初の管理者を作る前に初期パスワードがなければ理由を記録して起動を中止する()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("Identity:SetupPassword", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(_directory, "traffic.db")));
    }

    [Fact]
    public async Task 初期設定の完了後は初期パスワードを外して再起動できる()
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        using (await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token))
        {
            // 最初の管理者の作成と一緒に保存する完了記録を用意する。
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_directory, "identity.db")}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO setup_completion (Id) VALUES (1)";
            command.ExecuteNonQuery();
        }

        configuration["Identity:SetupPassword"] = null;
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("test-only-setup-password", StringComparison.Ordinal));
    }

    private async Task<FlowHubSystem> StartAsync(bool startOnLaunch = false)
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions { CommandWait = TimeSpan.FromMilliseconds(300) }, new SimulatorOptions(), StartOnLaunch: startOnLaunch, HasSetupPassword: true);
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    [Fact]
    public async Task 初期設定で認証されていない場合は管理者を作成できない()
    {
        var client = await ServeAsync(await StartAsync());
        using var body = new StringContent("""{"userId":"admin01"}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/identity/setup/administrator", UriKind.Relative), body, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task 初期設定のログインから管理者を作り使用済みのセッションを断る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        await SeedConsumablesAsync();
        var client = await ServeAsync(await StartAsync(), setupLogin: true);

        var hubUri = new Uri("/hubs/screen/negotiate?negotiateVersion=1", UriKind.Relative);
        using var anonymousHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousHub.StatusCode);
        var statusUri = new Uri("/system/status", UriKind.Relative);
        using var anonymousStatus = await client.GetAsync(statusUri, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStatus.StatusCode);
        using var anonymousStart = await Send("/system/start", "{}", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStart.StatusCode);
        var loginToken = await FormToken("/identity/setup/login-form");
        using var login = await Send("/identity/setup/login", """{"password":"initial-password"}""", loginToken);
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        using var setupHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, setupHub.StatusCode);
        var form = await FormToken("/identity/setup/form");
        using var forbidden = await Send("/identity/setup/administrator", """{"userId":"first"}""", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        using var created = await Send("/identity/setup/administrator", """{"userId":"first"}""", form);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.NotEmpty(JsonNode.Parse(await created.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>());
        Assert.True(created.Headers.CacheControl?.NoStore);
        using var again = await Send("/identity/setup/login", """{"password":"initial-password"}""", await FormToken("/identity/setup/login-form"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var temporary = JsonNode.Parse(await created.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        var credentials = new JsonObject { ["userId"] = "first", ["password"] = temporary }.ToJsonString();
        using var firstLogin = await Send("/identity/user/login", credentials, await FormToken("/identity/user/form"));
        Assert.Equal(HttpStatusCode.OK, firstLogin.StatusCode);
        Assert.True(JsonNode.Parse(await firstLogin.Content.ReadAsStringAsync(Token))!["mustChangePassword"]!.GetValue<bool>());
        using var beforeChange = await client.GetAsync(new Uri("/identity/user/account", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.Forbidden, beforeChange.StatusCode);
        using var temporaryStatus = await client.GetAsync(statusUri, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryStatus.StatusCode);
        using var temporaryHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryHub.StatusCode);
        var rolesPath = new Uri("/identity/user/roles", UriKind.Relative);
        using var temporaryRoles = await client.GetAsync(rolesPath, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryRoles.StatusCode);
        using var changed = await Send("/identity/user/initial-password", """{"password":"permanent-test-password"}""",
            await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var roles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.Equal(4, roles.Count);
        Assert.Equal("admin", Assert.Single(roles, r => r!["fixed"]!.GetValue<bool>())!["id"]!.GetValue<string>());
        var users = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/users", UriKind.Relative), Token))!.AsArray();
        var first = Assert.Single(users)!;
        Assert.Equal("first", first["id"]!.GetValue<string>());
        Assert.Equal("admin", first["role"]!.GetValue<string>());
        Assert.DoesNotContain("passwordHash", first.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        const string addPath = "/identity/user/users";
        var csrf = await FormToken("/identity/user/session");
        const string savePath = "/identity/user/roles/save";
        const string newRole = """{"name":" Ops ","minutes":"480","permissions":["emergencyStop","viewConsumableConfig","arrivalAdd"]}""";
        using var injected = await Send(savePath, """{"name":" Ops ","minutes":"480","permissions":["emergencyStop","userAdmin"]}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, injected.StatusCode);
        using var invalidSave = await Send(savePath, newRole, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSave.StatusCode);
        using var createdRole = await Send(savePath, newRole, csrf);
        Assert.Equal(HttpStatusCode.NoContent, createdRole.StatusCode);
        using var duplicateRole = await Send(savePath, newRole, csrf);
        Assert.Equal(HttpStatusCode.Conflict, duplicateRole.StatusCode);
        using var differentCase = await Send(savePath, """{"name":"ops","minutes":"1"}""", csrf);
        Assert.Equal(HttpStatusCode.NoContent, differentCase.StatusCode);
        using var huge = await Send(savePath, """{"name":"long","minutes":"99999999999999999999"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, huge.StatusCode);
        var savedRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var ops = Assert.Single(savedRoles, r => r!["name"]!.GetValue<string>() == "Ops")!;
        Assert.False(ops["isDefault"]!.GetValue<bool>());
        var expectedPermissions = new[] { "arrivalAdd", "emergencyStop", "viewConsumableConfig" };
        Assert.Equal(expectedPermissions, ops["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal));
        var edited = new JsonObject { ["roleId"] = ops["id"]!.GetValue<string>(), ["name"] = "Night", ["minutes"] = "90" };
        using var edit = await Send(savePath, edited.ToJsonString(), csrf);
        Assert.Equal(HttpStatusCode.NoContent, edit.StatusCode);
        var afterEdit = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.Equal(90, Assert.Single(afterEdit, r => r!["name"]!.GetValue<string>() == "Night")!["idleTimeoutMinutes"]!.GetValue<int>());
        edited["name"] = "Later";
        edited["minutes"] = "60";
        using var laterEdit = await Send(savePath, edited.ToJsonString(), csrf);
        Assert.Equal(HttpStatusCode.NoContent, laterEdit.StatusCode);
        var latestRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var latest = Assert.Single(latestRoles, r => r!["id"]!.GetValue<string>() == ops["id"]!.GetValue<string>())!;
        Assert.Equal("Later", latest["name"]!.GetValue<string>());
        Assert.Equal(expectedPermissions, latest["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal));
        Assert.Equal(60, latest["idleTimeoutMinutes"]!.GetValue<int>());
        using var blankName = await Send(savePath, """{"name":"  ","minutes":"1"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, blankName.StatusCode);
        using var renameAdmin = await Send(savePath, """{"roleId":"admin","name":"changed","minutes":"30"}""", csrf);
        const string permissionsPath = "/identity/user/roles/permissions";
        const string manual = """[{"roleId":"viewer","permission":"manualMove","enabled":true}]""";
        async Task CheckPermissions(string body, HttpStatusCode expected, string requestToken)
        {
            using var response = await Send(permissionsPath, body, requestToken);
            Assert.Equal(expected, response.StatusCode);
        }
        await CheckPermissions(manual, HttpStatusCode.BadRequest, "invalid");
        await CheckPermissions(manual, HttpStatusCode.NoContent, csrf);
        const string otherCheck = """[{"roleId":"viewer","permission":"processTypeAdd","enabled":true}]""";
        await CheckPermissions(otherCheck, HttpStatusCode.NoContent, csrf);
        await CheckPermissions(manual, HttpStatusCode.NoContent, csrf);
        const string undo = """[{"roleId":"viewer","permission":"manualMove","enabled":false}]""";
        await CheckPermissions(undo, HttpStatusCode.NoContent, csrf);
        await CheckPermissions("""[{"roleId":"viewer","permission":"processTypeAdd","enabled":false},{"roleId":"gone","permission":"manualMove","enabled":true}]""", HttpStatusCode.NotFound, csrf);
        await CheckPermissions("""[{"roleId":"viewer","permission":"userAdmin","enabled":true}]""", HttpStatusCode.BadRequest, csrf);
        await CheckPermissions("""[{"roleId":"admin","permission":"manualMove","enabled":false}]""", HttpStatusCode.BadRequest, csrf);
        var permissionRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var viewerPermissions = Assert.Single(permissionRoles, r => r!["id"]!.GetValue<string>() == "viewer")!["permissions"]!.AsArray();
        Assert.Equal("processTypeAdd", Assert.Single(viewerPermissions, p => !((string)p!).StartsWith("view", StringComparison.Ordinal))!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, renameAdmin.StatusCode);
        var adminEdit = new JsonObject { ["roleId"] = "admin", ["name"] = Assert.Single(roles, r => r!["fixed"]!.GetValue<bool>())!["name"]!.GetValue<string>(), ["minutes"] = "23" };
        using var changeAdminTimeout = await Send(savePath, adminEdit.ToJsonString(), csrf);
        Assert.Equal(HttpStatusCode.NoContent, changeAdminTimeout.StatusCode);
        using var renewedAdmin = await client.GetAsync(rolesPath, Token);
        Assert.Equal(TimeSpan.FromMinutes(23), TicketDuration(renewedAdmin));
        const string deleteRolePath = "/identity/user/roles/delete";
        const string deleteMaintenance = """{"roleId":"maintainer"}""";
        using var invalidDeletion = await Send(deleteRolePath, deleteMaintenance, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDeletion.StatusCode);
        using var protectedDeletion = await Send(deleteRolePath, """{"roleId":"viewer"}""", csrf);
        Assert.Equal(HttpStatusCode.Conflict, protectedDeletion.StatusCode);
        using var deletion = await Send(deleteRolePath, deleteMaintenance, csrf);
        Assert.True(deletion.IsSuccessStatusCode);
        using var repeatDeletion = await Send(deleteRolePath, deleteMaintenance, csrf);
        Assert.Equal(HttpStatusCode.NoContent, repeatDeletion.StatusCode);
        var remainingRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.DoesNotContain(remainingRoles, r => r!["id"]!.GetValue<string>() == "maintainer");
        const string defaultPath = "/identity/user/roles/default";
        const string chooseOperator = """{"roleId":"operator"}""";
        using var invalidDefaultToken = await Send(defaultPath, chooseOperator, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDefaultToken.StatusCode);
        using var fixedRole = await Send(defaultPath, """{"roleId":"admin"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, fixedRole.StatusCode);
        using var setOperator = await Send(defaultPath, chooseOperator, csrf);
        Assert.Equal(HttpStatusCode.NoContent, setOperator.StatusCode);
        using var setViewer = await Send(defaultPath, """{"roleId":"viewer"}""", csrf);
        Assert.Equal(HttpStatusCode.NoContent, setViewer.StatusCode);
        using var noToken = await Send(addPath, """{"userId":"new-user"}""", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var added = await Send(addPath, """{"userId":" new-user "}""", csrf);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.True(added.Headers.CacheControl?.NoStore);
        var issued = JsonNode.Parse(await added.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        using var duplicate = await Send(addPath, """{"userId":"new-user"}""", csrf);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var reserved = await Send(addPath, """{"userId":"setup"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
        var updated = JsonNode.Parse(await client.GetStringAsync(new Uri(addPath, UriKind.Relative), Token))!.AsArray();
        var newUser = Assert.Single(updated, row => row!["id"]!.GetValue<string>() == "new-user")!;
        Assert.Equal("viewer", newUser["role"]!.GetValue<string>());
        Assert.True(newUser["mustChangePassword"]!.GetValue<bool>());
        const string rolePath = "/identity/user/users/role";
        using var last = await Send(rolePath, """{"userId":"first","roleId":"viewer"}""", csrf);
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        using var promoted = await Send(rolePath, """{"userId":"new-user","roleId":"admin"}""", csrf);
        Assert.Equal(HttpStatusCode.NoContent, promoted.StatusCode);
        using var restored = await Send(rolePath, """{"userId":"new-user","roleId":"viewer"}""", csrf);
        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        using var logout = await Send("/identity/user/logout", "{}", csrf);
        var viewerCredentials = new JsonObject { ["userId"] = "new-user", ["password"] = issued }.ToJsonString();
        using var viewerLogin = await Send("/identity/user/login", viewerCredentials, await FormToken("/identity/user/form"));
        Assert.Equal(HttpStatusCode.OK, viewerLogin.StatusCode);
        var draftUri = new Uri("/map/draft", UriKind.Relative);
        using var temporaryDraft = await client.GetAsync(draftUri, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryDraft.StatusCode);
        using var viewerReady = await Send("/identity/user/initial-password", """{"password":"viewer-test-password"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, viewerReady.StatusCode);
        TimeSpan? TicketDuration(HttpResponseMessage response)
        {
            var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
            var options = _app!.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get("FlowHub.User");
            var ticket = options.TicketDataFormat.Unprotect(cookie["FlowHub.User=".Length..cookie.IndexOf(';', StringComparison.Ordinal)])!;
            return ticket.Properties.ExpiresUtc - ticket.Properties.IssuedUtc;
        }
        Assert.Equal(TimeSpan.FromDays(7), TicketDuration(viewerReady));
        var accountUri = new Uri("/identity/user/account", UriKind.Relative);
        var currentAccount = JsonNode.Parse(await client.GetStringAsync(accountUri, Token))!;
        Assert.Equal("new-user", currentAccount["userId"]!.GetValue<string>());
        Assert.Equal("閲覧のみ", currentAccount["roleName"]!.GetValue<string>());
        Assert.Equal("processTypeAdd", Assert.Single(currentAccount["permissions"]!.AsArray(), p => !((string)p!).StartsWith("view", StringComparison.Ordinal))!.GetValue<string>());
        var viewerToken = await FormToken("/identity/user/session");
        using var forbiddenStart = await Send("/system/start", "{}", viewerToken);
        using var forbiddenStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenStart.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenStop.StatusCode);
        Assert.Equal("stopped", await StatusAsync(client));
        var logins = _app!.Services.GetRequiredService<IUserLogins>();
        var adminLogin = Assert.IsType<UserLoginResult.Accepted>(
            await logins.LoginAsync("first", "permanent-test-password", TimeProvider.System.GetUtcNow(), 5, TimeSpan.FromMinutes(15), Token));
        var hideDirectory = new PermissionChange("viewer", "viewUsers", false);
        var hideDraft = new PermissionChange("viewer", "viewMapEdit", false);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [hideDirectory, hideDraft], Token));
        foreach (var path in new[] { "/identity/user/users", "/identity/user/roles", "/map/draft" })
        {
            using var hidden = await client.GetAsync(new Uri(path, UriKind.Relative), Token);
            Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        }
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session,
            [hideDirectory with { Enabled = true }, hideDraft with { Enabled = true }], Token));
        var editDraft = new PermissionChange("viewer", "mapEdit", true);
        var publishDraft = new PermissionChange("viewer", "mapPublish", true);
        var shared = await GetJsonAsync(client, "/map/draft");
        var draftJson = shared["draft"]!.ToJsonString();
        var revision = (int)shared["revision"]!;
        static string RevisionBody(int value) => new JsonObject { ["revision"] = value }.ToJsonString();
        var content = $$"""{ "revision": {{revision}}, "draft": {{draftJson}} }""";
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft], Token));
        using var noDraft = await Send("/map/draft/publish", RevisionBody(revision), viewerToken);
        Assert.Equal("noSavedDraft", (string?)JsonNode.Parse(await noDraft.Content.ReadAsStringAsync(Token))!["result"]);
        using var suppliedDraft = await Send("/map/draft/publish", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, suppliedDraft.StatusCode);
        using var forbiddenSave = await Send("/map/draft", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenSave.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editDraft, publishDraft with { Enabled = false }], Token));
        using var forbiddenPublish = await Send("/map/draft/publish", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPublish.StatusCode);
        using var savedDraft = await Send("/map/draft", content, viewerToken);
        var savedRevision = (int)JsonNode.Parse(await savedDraft.Content.ReadAsStringAsync(Token))!["revision"]!;
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft, editDraft with { Enabled = false }], Token));
        using var stalePublish = await Send("/map/draft/publish", RevisionBody(revision), viewerToken);
        Assert.Equal("stale", (string?)JsonNode.Parse(await stalePublish.Content.ReadAsStringAsync(Token))!["result"]);
        using var savedPublish = await Send("/map/draft/publish", RevisionBody(savedRevision), viewerToken);
        Assert.Equal("published", (string?)JsonNode.Parse(await savedPublish.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft with { Enabled = false }], Token));
        var enableStart = new PermissionChange("viewer", "systemStart", true);
        const string controlPath = "/agvs/AG0001/control";
        const string leaveDetached = """{"status":"assignmentPaused","panel":"A","heading":0}""";
        var basic = new PermissionChange("viewer", "controlBasic", true);
        var advanced = new PermissionChange("viewer", "controlAdvanced", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [basic], Token));
        using var deniedReturn = await Send(controlPath, leaveDetached, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedReturn.StatusCode);
        Assert.Empty(await CommandsAsync(client, -1));
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [advanced, basic with { Enabled = false }], Token));
        using var allowedReturn = await Send(controlPath, leaveDetached, viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedReturn.StatusCode);
        var resetNumber = (await CommandsAsync(client, -1)).Single()!["number"];
        using var positioned = await Send("/agv/AG0001/notifications", $$"""{ "type": "positionResetCompleted", "number": {{resetNumber}} }""", viewerToken);
        positioned.EnsureSuccessStatusCode();
        const string auto = """{"status":"auto"}""";
        using var deniedBasic = await Send(controlPath, auto, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedBasic.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [basic, advanced with { Enabled = false }], Token));
        using var deniedManual = await Send(controlPath, """{"status":"manual"}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedManual.StatusCode);
        using var allowedBasic = await Send(controlPath, auto, viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedBasic.StatusCode);
        using var paused = await Send(controlPath, """{"status":"assignmentPaused"}""", viewerToken);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        using var deniedEmergencyStop = await Send("/agvs/AG0001/emergency-stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedEmergencyStop.StatusCode);
        var manualRequests = new[]
        {
            ("manualMove", "move", """{"destination":"S"}"""),
            ("manualStep", "step", """{"kind":"forward"}"""),
            ("manualCarrier", "carrier", """{"action":"raise"}"""),
        };
        using var anonymousManual = new HttpClient { BaseAddress = client.BaseAddress };
        foreach (var (permission, operation, body) in manualRequests)
        {
            var path = $"/agvs/AG0009/manual/{operation}";
            Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymousManual, path, body)).Status);
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            using var invalidManual = await Send(path, body, "invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidManual.StatusCode);
            foreach (var (required, route, command) in manualRequests)
            {
                using var response = await Send($"/agvs/AG0009/manual/{route}", command, viewerToken);
                Assert.Equal(required == permission ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
            using var revokedManual = await Send(path, body, viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, revokedManual.StatusCode);
        }
        var recoveryRequests = new[]
        {
            ("alarmClear", "/agvs/AG0009/alarm-clear", "{}"),
            ("positionReset", "/agvs/AG0009/position-reset", """{"panel":"A","heading":0}"""),
        };
        using var anonymousRecovery = new HttpClient { BaseAddress = client.BaseAddress };
        foreach (var (permission, path, body) in recoveryRequests)
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymousRecovery, path, body)).Status);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            using var invalidRecoveryToken = await Send(path, body, "invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidRecoveryToken.StatusCode);
            foreach (var (required, route, command) in recoveryRequests)
            {
                using var response = await Send(route, command, viewerToken);
                Assert.Equal(required == permission ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
            using var revokedRecovery = await Send(path, body, viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, revokedRecovery.StatusCode);
        }
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStart], Token));
        using var deniedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedStop.StatusCode);
        using var allowedStart = await Send("/system/start", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.NoContent, allowedStart.StatusCode);
        var order = new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue);
        var transportId = await _system!.Dispatching.RequestTransportAsync(order, Token);
        var cancelPath = $"/transports/{transportId.Value}/cancel";
        using var deniedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedCancel.StatusCode);
        var cancelPermission = new PermissionChange("viewer", "transportCancel", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [cancelPermission], Token));
        using var allowedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedCancel.StatusCode);
        Assert.Equal("canceled", (string?)JsonNode.Parse(await allowedCancel.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [cancelPermission with { Enabled = false }], Token));
        using var revokedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, revokedCancel.StatusCode);
        const string stocker = "/devices/AA0001/stocker-setting";
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [new PermissionChange("viewer", "processTypeAdd", false)], Token));
        using var readableDraft = await client.GetAsync(draftUri, Token);
        Assert.Equal(HttpStatusCode.OK, readableDraft.StatusCode);
        var configurationActions = new (string Permission, string Route)[]
        {
            ("processTypeAdd", "/process-types"),
            ("kindEdit", "/kinds/UNKNOWN/edit"),
            ("plateTypeAdd", "/plate-types"),
            ("plateTypeEdit", "/plate-types/UNKNOWN/edit"),
            ("plateTypeDelete", "/plate-types/UNKNOWN/delete"),
            ("processTypeDelete", "/process-types/UNKNOWN/delete"),
            ("varietyAdd", "/varieties"),
            ("varietyEdit", "/varieties/UNKNOWN/edit"),
            ("varietyDelete", "/varieties/UNKNOWN/delete"),
            ("equipmentAdd", "/devices"),
            ("equipmentEdit", "/devices/UNKNOWN/edit"),
            ("equipmentDelete", "/devices/UNKNOWN/delete"),
            ("stationAdd", "/stations"),
            ("stationEdit", "/stations/UNKNOWN/edit"),
            ("stationDelete", "/stations/UNKNOWN/delete"),
            ("stationSelection", "/station-selection"),
            ("arrivalAdd", "/varieties/UNKNOWN/expected-arrivals"),
            ("arrivalRemove", "/expected-arrivals/UNKNOWN/delete"),
            ("workSizeAdd", "/work-sizes"),
            ("workSizeDelete", "/work-sizes/UNKNOWN/delete"),
            ("frameTypeAdd", "/frame-types"),
            ("frameTypeDelete", "/frame-types/UNKNOWN/delete"),
            ("deviceWorkSettingAdd", "/device-work-settings"),
            ("deviceWorkSettingEdit", "/device-work-settings/UNKNOWN/edit"),
            ("deviceWorkSettingDelete", "/device-work-settings/UNKNOWN/delete"),
            ("loaderAdd", "/loaders"),
            ("loaderEdit", "/loaders/UNKNOWN/edit"),
            ("loaderDelete", "/loaders/UNKNOWN/delete"),
            ("recipeAdd", "/recipes"),
            ("recipeEdit", "/recipes/UNKNOWN/edit"),
            ("recipeDelete", "/recipes/UNKNOWN/delete"),
        };
        foreach (var (permission, route) in configurationActions)
        {
            var grant = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant], Token));
            foreach (var action in configurationActions)
            {
                using var response = await Send($"/configuration{action.Route}", "{}", viewerToken);
                if (action.Route == route)
                    Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest);
                else
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant with { Enabled = false }], Token));
        }
        foreach (var path in new[] { "/agv-types", "/agv-types/small/edit", "/agv-types/small/delete" })
        {
            using var deniedType = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedType.StatusCode);
        }
        foreach (var path in new[] { "/agv-registrations", "/agv-registrations/AG0001/edit", "/agv-registrations/AG0001/align", "/agv-registrations/AG0001/delete" })
        {
            using var deniedRegistration = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedRegistration.StatusCode);
        }
        const string typeBody = """{"id":"test","name":"試験用","forward":800,"backward":400,"rotation":90,"chargeAt":30,"resumeAt":90,"special":false}""";
        var typeActions = new[]
        {
            ("agvTypeAdd", "/agv-types", typeBody, "saved"),
            ("agvTypeEdit", "/agv-types/test/edit", typeBody, "saved"),
            ("agvTypeDelete", "/agv-types/test/delete", "{}", "deleted"),
        };
        foreach (var permission in new[] { "agvTypeAdd", "agvTypeEdit", "agvTypeDelete", "processTypeAdd" })
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, path, body, expected) in typeActions)
            {
                using var response = await Send(path, body, viewerToken);
                Assert.Equal(permission == required ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
                if (permission == required)
                    Assert.Equal(expected, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["result"]);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var vehicleActions = new[]
        {
            ("agvAdd", "/agv-registrations", HttpStatusCode.BadRequest),
            ("agvEdit", "/agv-registrations/AG0009/edit", HttpStatusCode.BadRequest),
            ("agvDelete", "/agv-registrations/AG0009/delete", HttpStatusCode.OK),
            ("agvAlign", "/agv-registrations/AG0009/align", HttpStatusCode.OK),
        };
        foreach (var permission in new[] { "agvAdd", "agvEdit", "agvDelete", "agvAlign", "processTypeAdd" })
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, path, permittedStatus) in vehicleActions)
            {
                using var response = await Send(path, "{}", viewerToken);
                Assert.Equal(permission == required ? permittedStatus : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        foreach (var path in new[] { "/map/draft", "/map/draft/validate", "/map/draft/publish" })
        {
            using var deniedDraft = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedDraft.StatusCode);
        }
        var currentDraft = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        foreach (var permission in new[] { "mapValidate", "carrierHeight", "processTypeAdd" })
        {
            var grant = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant], Token));
            using var validation = await Send("/map/draft/validate", $$"""{"draft":{{currentDraft}}}""", viewerToken);
            Assert.Equal(permission == "mapValidate" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, validation.StatusCode);
            using var height = await Send("/map/carrier-heights/S", """{"heightMm":320}""", viewerToken);
            Assert.Equal(permission == "carrierHeight" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, height.StatusCode);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant with { Enabled = false }], Token));
        }
        using var deniedHeight = await Send("/map/carrier-heights/S", """{"heightMm":320}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedHeight.StatusCode);
        foreach (var stockPath in new[] { "/consumables", "/consumables/T-9/edit", "/consumables/T-9/delete" })
        {
            using var deniedStock = await Send(stockPath, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedStock.StatusCode);
        }
        const string recordBody = """{"id":"PERM-1","variety":"DR-5","condition":"new","location":{"kind":"station","stationSerialNumber":"ST0001"}}""";
        var stockActions = new[]
        {
            ("stockCreate", "/consumables", recordBody),
            ("stockUpdate", "/consumables/PERM-1/edit", recordBody),
            ("stockDelete", "/consumables/PERM-1/delete", "{}"),
        };
        foreach (var (granted, _, _) in stockActions)
        {
            var change = new PermissionChange("viewer", granted, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, route, body) in stockActions)
            {
                using var response = await Send(route, body, viewerToken);
                Assert.Equal(required == granted ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var actions = new[]
        {
            ("consumableShip", "ship", "{}"),
            ("consumableCorrect", "correct", """{"variety":"DR-5","condition":"new"}"""),
            ("designate", "designate", """{"deviceSerialNumber": "AA0001"}"""),
            ("cancelDesignation", "cancel-designation", "{}"),
        };
        foreach (var (granted, _, _) in actions)
        {
            var change = new PermissionChange("viewer", granted, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, route, body) in actions)
            {
                using var response = await Send($"/consumables/T-9/{route}", body, viewerToken);
                Assert.Equal(required == granted ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var editStocker = new PermissionChange("viewer", "stockerSetting", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editStocker], Token));
        using var setStocker = await Send(stocker, """{"counts":[{"variety":"DR-5","count":1}]}""", viewerToken);
        Assert.Equal(HttpStatusCode.OK, setStocker.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editStocker with { Enabled = false }], Token));
        using var deniedClear = await Send(stocker, """{"counts":[]}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedClear.StatusCode);
        Assert.Equal([new StockerLine(new VarietyId("DR-5"), 1, 0)], _system.Consumables.ReadStatuses().Devices.Single().Stocker);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStart with { Enabled = false }], Token));
        using var revokedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, revokedStop.StatusCode);
        Assert.Equal("started", await StatusAsync(client));
        var enableStop = new PermissionChange("viewer", "systemStop", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStop], Token));
        using var deniedStart = await Send("/system/start", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedStart.StatusCode);
        using var allowedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.NoContent, allowedStop.StatusCode);
        using var automatic = await client.GetAsync(new Uri("/system/status", UriKind.Relative), Token);
        Assert.Contains(automatic.Headers.GetValues("Set-Cookie"), value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
        using var negotiate = await client.PostAsync(hubUri, null, Token);
        var transport = JsonNode.Parse(await negotiate.Content.ReadAsStringAsync(Token))!;
        Assert.Equal("LongPolling", Assert.Single(transport["availableTransports"]!.AsArray())!["transport"]!.GetValue<string>());
        var connection = Uri.EscapeDataString(transport["connectionToken"]!.GetValue<string>());
        using var poll = await client.GetAsync(new Uri("/hubs/screen?id=" + connection, UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Contains(poll.Headers.GetValues("Set-Cookie"), value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
        using var denied = await Send(addPath, """{"userId":"another"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var selfPromotion = await Send(rolePath, """{"userId":"new-user","roleId":"admin"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, selfPromotion.StatusCode);
        const string unlockPath = "/identity/user/users/unlock";
        const string unlockBody = """{"userId":"new-user","lockToken":"1"}""";
        using var invalidUnlock = await Send(unlockPath, unlockBody, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidUnlock.StatusCode);
        using var viewerUnlock = await Send(unlockPath, unlockBody, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerUnlock.StatusCode);
        using var deniedDefault = await Send(defaultPath, chooseOperator, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedDefault.StatusCode);
        using var viewerDeletion = await Send(deleteRolePath, chooseOperator, await FormToken("/identity/user/session"));
        using var viewerSave = await Send(savePath, newRole, await FormToken("/identity/user/session"));
        await CheckPermissions(manual, HttpStatusCode.Forbidden, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerSave.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerDeletion.StatusCode);
    }

    private async Task<HttpClient> ServeAsync(FlowHubSystem system, bool setupLogin = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            EnvironmentName = setupLogin ? "Development" : "Production",
        });
        if (setupLogin) builder.Configuration["Identity:SetupPassword"] = "initial-password";
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        FlowHubSystem.AddScreenServices(builder.Services, Database);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        _app = builder.Build();
        system.MapEndpoints(_app);
        await _app.StartAsync(Token);

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _client = new HttpClient(new HttpClientHandler { CookieContainer = _cookies }) { BaseAddress = new Uri(address) };
        return _client;
    }

    private async Task<string> FormToken(string path)
    {
        var json = JsonNode.Parse(await _client!.GetStringAsync(new Uri(path, UriKind.Relative), Token));
        return json!["requestToken"]!.GetValue<string>();
    }

    private async Task<HttpResponseMessage> Send(string path, string json, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-FlowHub-CSRF", csrf);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _client!.SendAsync(request, Token);
    }

    private async Task<HttpClient> ServeSignedInScreenAsync(FlowHubSystem system)
    {
        var client = await ServeAsync(system, setupLogin: true);
        using var setup = await Send("/identity/setup/login", """{"password":"initial-password"}""", await FormToken("/identity/setup/login-form"));
        setup.EnsureSuccessStatusCode();
        using var created = await Send("/identity/setup/administrator", """{"userId":"screen"}""", await FormToken("/identity/setup/form"));
        created.EnsureSuccessStatusCode();
        var password = JsonNode.Parse(await created.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        var credentials = new JsonObject { ["userId"] = "screen", ["password"] = password };
        using var login = await Send("/identity/user/login", credentials.ToJsonString(), await FormToken("/identity/user/form"));
        login.EnsureSuccessStatusCode();
        using var changed = await Send("/identity/user/initial-password", """{"password":"screen-test-password"}""", await FormToken("/identity/user/session"));
        changed.EnsureSuccessStatusCode();
        return client;
    }

    [Fact]
    public async Task ログアウトしたらそのログインのCookieはあとから使えずほかのログインはそのまま()
    {
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var cookie = _cookies.GetCookies(client.BaseAddress!).Single(c => c.Name == "FlowHub.User").Value;
        using var other = new HttpClient { BaseAddress = client.BaseAddress };
        var otherCookie = await LoginAsync(other, "screen", "screen-test-password");

        using var logout = await Send("/identity/user/logout", "{}", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // ログアウトの前に写しておいた Cookie（出し直されたもの、持ち出されたもの）は、もう使えない
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync(client.BaseAddress!, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithCookieAsync(client.BaseAddress!, otherCookie)).StatusCode); // ほかの端末のログインはそのまま
    }

    /// <summary>別の端末としてログインし、ログインの Cookie を返す。</summary>
    private static async Task<string> LoginAsync(HttpClient client, string userId, string password)
    {
        using var form = await client.GetAsync(new Uri("/identity/user/form", UriKind.Relative), Token);
        var antiforgery = form.Headers.GetValues("Set-Cookie").Select(v => v[..v.IndexOf(';', StringComparison.Ordinal)]).ToArray();
        var csrf = JsonNode.Parse(await form.Content.ReadAsStringAsync(Token))!["requestToken"]!.GetValue<string>();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/identity/user/login", UriKind.Relative));
        request.Headers.Add("X-FlowHub-CSRF", csrf);
        request.Headers.Add("Cookie", string.Join("; ", antiforgery));
        request.Content = new StringContent(new JsonObject { ["userId"] = userId, ["password"] = password }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, Token);
        response.EnsureSuccessStatusCode();
        var set = response.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("FlowHub.User=", StringComparison.Ordinal));
        return set["FlowHub.User=".Length..set.IndexOf(';', StringComparison.Ordinal)];
    }

    /// <summary>その Cookie だけを付けて、今のアカウントを読む。</summary>
    private static async Task<HttpResponseMessage> WithCookieAsync(Uri baseAddress, string cookie)
    {
        using var client = new HttpClient { BaseAddress = baseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/identity/user/session", UriKind.Relative));
        request.Headers.Add("Cookie", "FlowHub.User=" + cookie);
        return await client.SendAsync(request, Token);
    }

    private static async Task<JsonArray> CommandsAsync(HttpClient client, long lastReceived, string agv = "AG0001")
    {
        using var response = await client.GetAsync(new Uri($"/agv/{agv}/commands?lastReceived={lastReceived}", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["commands"]!.AsArray();
    }

    [Fact]
    public async Task 交通整理と配車の両方に登録されているAGVだけを登録し食い違いを警告としてログに残し画面で知らせる()
    {
        await SeedAsync(trafficAgvs: [Agv1, Agv2], dispatchingAgvs: [Agv1, Agv3]);

        var system = await StartAsync();

        Assert.Equal(Agv1, system.Traffic.GetAgv(Agv1).Id);
        Assert.Throws<InvalidOperationException>(() => system.Traffic.GetAgv(Agv2)); // 登録していない
        Assert.Throws<InvalidOperationException>(() => system.Traffic.GetAgv(Agv3));
        var warnings = _logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToArray();
        Assert.Contains(warnings, m => m.Contains("AG0002", StringComparison.Ordinal) && m.Contains("配車", StringComparison.Ordinal));
        Assert.Contains(warnings, m => m.Contains("AG0003", StringComparison.Ordinal) && m.Contains("交通整理", StringComparison.Ordinal));

        var notices = system.Notices.Recent;
        Assert.All(notices, n => Assert.Equal("AGV の登録が食い違っています", n.Title));
        Assert.Contains(notices, n => n.Detail.Contains("AG0002", StringComparison.Ordinal) && n.Detail.Contains("走行", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Detail.Contains("AG0003", StringComparison.Ordinal) && n.Detail.Contains("配車", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 保存してあるコントロールステータスでAGVを登録する()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);

        var system = await StartAsync();

        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv1).Control); // 新しく登録した AGV は切り離しから
    }

    [Fact]
    public async Task AGVからの通知のあとにイベントを届けて配車が搬送を割り当てる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeAsync(system);
        await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        // 切り離しから、A に置いてオートに戻す（位置リセットの完了の通知は HTTP で届く）
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);

        // 充電残量の通知が届くまでは、搬送を割り当てない
        Assert.Empty(await CommandsAsync(client, (long)reset["number"]!));
        using var battery = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 90 }""", Encoding.UTF8, "application/json"),
            Token);
        var commands = await CommandsAsync(client, (long)reset["number"]!);

        Assert.Equal(HttpStatusCode.NoContent, notified.StatusCode);
        Assert.Equal("motion", (string?)commands.Single()!["type"]); // 充電残量の通知を配車が受けて、S へ向かわせた
    }

    [Fact]
    public async Task 切り離しの間に充電残量が届いていても位置リセットを終えたら搬送を割り当てる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeAsync(system);
        await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        // AGV（シミュレーター）は、起動したら、切り離しのうちに充電残量を知らせる
        using var early = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 100 }""", Encoding.UTF8, "application/json"),
            Token);
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);
        var commands = await CommandsAsync(client, (long)reset["number"]!);

        Assert.Equal("motion", (string?)commands.Single()!["type"]);
    }

    [Fact]
    public void 設定をappsettingsの形から読む()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["Database:SqliteDirectory"] = "dev-data",
            ["Traffic:Planning:Horizon"] = "00:05:00",
            ["Traffic:AgvEndpoints:CommandWait"] = "00:00:30",
            ["Simulator:DeviceTransferDelay"] = "00:00:12",
            ["Simulator:ReplenishmentStation"] = "ST0002",
            ["System:StartOnLaunch"] = "true",
        }).Build();

        var settings = FlowHubSettings.Read(configuration, contentRoot: _directory);

        Assert.Equal(DatabaseProvider.Sqlite, settings.Database.Provider);
        Assert.Equal("dev-data", settings.Database.SqliteDirectory);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.Planning.Horizon);
        Assert.Equal(TimeSpan.FromMilliseconds(200), settings.Planning.ImprovementBudget); // 書いていないものは既定値
        Assert.Equal(TimeSpan.FromSeconds(30), settings.AgvEndpoints.CommandWait);
        Assert.Equal(TimeSpan.FromSeconds(12), settings.Simulator.DeviceTransferDelay);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.Simulator.StationTransferDelay);
        Assert.Equal("ST0002", settings.Simulator.ReplenishmentStation);
        Assert.True(settings.StartOnLaunch);
        Assert.False(FlowHubSettings.Read(new ConfigurationBuilder().Build(), _directory).StartOnLaunch); // 書かなければ停止から
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("00:00:30", 30)]
    public void 外部との通信のタイムアウトを設定から読み書いていなければ10秒にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["External:CallTimeout"] = written }).Build();

        var setting = FlowHubSettings.Read(configuration, _directory).ExternalCallTimeout;

        Assert.Equal(TimeSpan.FromSeconds(seconds), setting.Timeout);
        Assert.IsType<TimeoutSetting.Accepted>(setting);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("十秒")]
    [InlineData("100.00:00:00")] // 待てる時間（約49日）を超える
    public void 外部との通信のタイムアウトが0以下か読めなければ10秒にして書いた値を覚える(string written)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["External:CallTimeout"] = written }).Build();

        var setting = FlowHubSettings.Read(configuration, _directory).ExternalCallTimeout;

        Assert.Equal(TimeSpan.FromSeconds(10), setting.Timeout);
        Assert.Equal(written, Assert.IsType<TimeoutSetting.Rejected>(setting).Written);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("00:01:00", 60)]
    [InlineData("0", 30)]
    public void ステーションが出すIDを待つ時間を設定から読み書いていないか誤りなら30秒にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Station:PickTimeout"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).StationPickTimeout.Timeout);
    }

    [Fact]
    public async Task ステーションが出すIDを待つ時間を消耗品の管理に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            StationPickTimeout = TimeoutSetting.StationPick("-00:00:01"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(30), _system.Consumables.PickTimeout);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title == "設定の誤り");
        Assert.Contains("Station:PickTimeout", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("30 秒待ちます", notice.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData("00:10:00", 600)]
    [InlineData("abc", 300)]
    public void 受け渡しが終わらないと知らせるまでの時間を設定から読み書いていないか誤りなら5分にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Dispatching:TransferOverdueAfter"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).TransferOverdue.Timeout);
    }

    [Fact]
    public async Task 受け渡しが終わらないと知らせるまでの時間を配車に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            TransferOverdue = TimeoutSetting.TransferOverdue("0"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(5), _system.Dispatching.TransferOverdueAfter);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title == "設定の誤り");
        Assert.Contains("Dispatching:TransferOverdueAfter", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("300 秒を過ぎても", notice.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 再起動したらAGVの中にあった消耗品を所在不明にしてログと画面で知らせほかの消耗品は戻す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true);
        using (var first = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token))
        {
            first.Consumables.RegisterStation(new StationLayout(new StationSerialNumber("ST0009"), new PanelId("S"), [ConsumableKind.Peeler]));
            first.Consumables.RegisterProcessType(new ProcessTypeId("drill-9"));
            first.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, new ProcessTypeId("drill-9"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
            first.Consumables.RegisterVariety(new VarietyId("V-9"), ConsumableKind.Peeler);
            first.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("V-9"), ConsumableKind.Peeler, ConsumableCondition.New, new OnAgv(new TransportId(3)));
            first.Consumables.RegisterConsumable(new ConsumableId("T-2"), new VarietyId("V-9"), ConsumableKind.Peeler, ConsumableCondition.New, new LostLocation());
        }

        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(new LostLocation(), _system.Consumables.GetConsumable(new ConsumableId("T-1")).Location);
        Assert.True(_system.Consumables.TryGetConsumable(new ConsumableId("T-2"), out _));
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title == "再起動したので、AGV の中にあった消耗品を所在不明にしました");
        Assert.Contains("T-1", notice.Detail, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("T-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 外部との通信のタイムアウトを消耗品の管理に渡す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall("00:00:30"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(30), _system.Consumables.ExternalCallTimeout);
        Assert.DoesNotContain(_system.Notices.Recent, n => n.Title == "設定の誤り");
    }

    [Fact]
    public async Task 外部との通信のタイムアウトの設定が誤っていたら10秒で動きログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall("00:00:00"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(10), _system.Consumables.ExternalCallTimeout);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("External:CallTimeout", StringComparison.Ordinal));
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title == "設定の誤り");
        Assert.Contains("External:CallTimeout", notice.Detail, StringComparison.Ordinal);
    }

    // ---- 運転状態 ----

    [Fact]
    public async Task 起動したときは停止から始め搬送を割り当てない()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();

        Assert.False(system.Dispatching.IsRunning);
    }

    [Fact]
    public async Task 設定で起動したらすぐスタートにできる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);

        Assert.True(system.Dispatching.IsRunning);
    }

    [Fact]
    public async Task HTTPで運転状態を切り替えて読める()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);

        var initial = await StatusAsync(client);
        using var invalid = await Send("/system/start", "{}", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("stopped", await StatusAsync(client));
        var token = await FormToken("/identity/user/session");
        using var started = await Send("/system/start", "{}", token);
        var afterStart = await StatusAsync(client);
        using var stopped = await Send("/system/stop", "{}", token);
        var afterStop = await StatusAsync(client);

        Assert.Equal("stopped", initial);
        Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        Assert.Equal("started", afterStart);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal("stopped", afterStop);
    }

    [Fact]
    public async Task HTTPで搬送を取りやめられる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var id = await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        var cancel = $"/transports/{id.Value}/cancel";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var denied = await anonymous.PostAsync(new Uri(cancel, UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var invalid = await Send(cancel, "{}", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var csrf = await FormToken("/identity/user/session");
        using var canceled = await Send(cancel, "{}", csrf);
        using var unknown = await Send("/transports/999/cancel", "{}", csrf);

        Assert.Equal(HttpStatusCode.OK, canceled.StatusCode);
        Assert.Equal("canceled", (string?)JsonNode.Parse(await canceled.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task HTTPで中断した搬送のやり直しと取りやめを頼める()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var id = await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var denied = await anonymous.PostAsync(new Uri($"/transports/{id.Value}/retry", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var csrf = await FormToken("/identity/user/session");
        using var retry = await Send($"/transports/{id.Value}/retry", "{}", csrf);
        using var cancel = await Send($"/transports/{id.Value}/cancel-interrupted", "{}", csrf);
        using var unknown = await Send("/transports/999/retry", "{}", csrf);

        using var retryPermission = await Send($"/transports/{id.Value}/retry-permission", "{}", csrf);

        // 中断していない搬送なので、どちらも断る
        Assert.Equal("notRefused", (string?)JsonNode.Parse(await retryPermission.Content.ReadAsStringAsync(Token))!["result"]); // 許可を断っていない
        Assert.Equal("notInterrupted", (string?)JsonNode.Parse(await retry.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal("notInterrupted", (string?)JsonNode.Parse(await cancel.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    // ---- 画面からの AGV の操作 ----

    [Fact]
    public async Task 切り離しから位置を指定してオートに戻しAGVへ位置リセットを送る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agvs/AG0001/control", """{"status":"auto"}""")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agvs/AG0001/control", """{"status":"auto","panel":"A","heading":90}""")).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var (status, result) = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto", "panel": "A", "heading": 90 }""");
        var commands = await CommandsAsync(client, -1);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("accepted", result);
        Assert.Equal("positionReset", (string?)commands.Single()!["type"]);
    }

    [Fact]
    public async Task 受け付けられない操作は理由の種類を返し形の正しくない頼みと知らないAGVは断る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string stop = "/agvs/AG0001/emergency-stop";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, stop, "{}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, stop, "{}")).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var notManual = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "S" }"""); // 切り離し中
        var noPosition = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto" }""");
        var offMap = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "auto", "panel": "NOWHERE", "heading": 0 }""");
        var unknownStatus = await OperateAsync(client, "/agvs/AG0001/control", """{ "status": "sleep" }""");
        var unknownAgv = await OperateAsync(client, "/agvs/AG0009/emergency-stop", "{}");

        Assert.Equal((HttpStatusCode.Conflict, "notAllowed"), notManual);
        Assert.Equal(HttpStatusCode.BadRequest, noPosition.Status);
        Assert.Equal(HttpStatusCode.BadRequest, offMap.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownStatus.Status);
        Assert.Equal(HttpStatusCode.NotFound, unknownAgv.Status);
        Assert.Equal((HttpStatusCode.Conflict, "notAllowed"), await OperateAsync(client, stop, "{}"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.AssignmentPaused, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var resetCompleted = await client.PostAsync(new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"), Token);
        resetCompleted.EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, stop, "{}"));
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, "/agvs/AG0001/alarm-clear", "{}"));
        Assert.Equal((HttpStatusCode.OK, "accepted"), await OperateAsync(client, "/agvs/AG0001/position-reset", """{"panel":"A","heading":90}"""));
    }

    [Fact]
    public async Task マニュアルのAGVへ行き先と着いたときの向きを送る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Manual, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var completed = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);

        var already = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "A", "arrival": 0 }""");
        var turn = await OperateAsync(client, "/agvs/AG0001/manual/move", """{ "destination": "A", "arrival": 90 }""");

        Assert.Equal((HttpStatusCode.OK, "alreadyThere"), already);
        Assert.Equal((HttpStatusCode.OK, "accepted"), turn);
    }

    // ---- 消耗品の操作（装置とストッカー、ステーションの在庫の画面から） ----

    /// <summary>装置 AA0001（スロット2つ）とステーション ST0001、品種 DR-5 と DR-6 を DB に入れる。</summary>
    private async Task SeedConsumablesAsync()
    {
        var options = Database;
        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        await consumables.AddProcessTypeAsync(new ProcessTypeId("P"), Token);
        await consumables.AddKindAsync(new ConsumableKindSettings(ConsumableKind.Peeler, new ProcessTypeId("P"), new CarrierCarriage(CarrierX, 2)), Token);
        await consumables.AddVarietyAsync(new VarietyId("DR-5"), ConsumableKind.Peeler, Token);
        await consumables.AddVarietyAsync(new VarietyId("DR-6"), ConsumableKind.Peeler, Token);
        await devices.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), S), new HashSet<PanelId> { S }, Token);
        await consumables.AddStationAsync(new StationLayout(new StationSerialNumber("ST0001"), S, [ConsumableKind.Peeler]), Token);
        await devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("AA0001"), D, new DeviceKind("AA")), new HashSet<PanelId> { D }, Token);
        await consumables.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("AA0001"), D, [2]), Token);
    }

    [Fact]
    public async Task ストッカーの設定を保存しスロットの数を超える設定は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/devices/AA0001/stocker-setting";
        const string clear = """{"counts":[]}""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, clear)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, clear)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var saved = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": 2 }] }""");
        var exceeds = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": 2 }, { "variety": "DR-6", "count": 1 }] }""");
        var unknownVariety = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-9", "count": 1 }] }""");
        var negative = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": [{ "variety": "DR-5", "count": -1 }] }""");
        var unknownDevice = await OperateAsync(client, "/devices/JJ0001/stocker-setting", """{ "counts": [] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "exceedsSlots"), exceeds);
        Assert.Equal(HttpStatusCode.BadRequest, unknownVariety.Status);
        Assert.Equal(HttpStatusCode.BadRequest, negative.Status);
        Assert.Equal(HttpStatusCode.NotFound, unknownDevice.Status);
        Assert.Equal([new StockerLine(new VarietyId("DR-5"), 2, 0)], system.Consumables.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task ストッカーの設定で装置ごとの優先度を保存し1未満は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        const string path = "/devices/AA0001/stocker-setting";

        var saved = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1, "priority": 2 }, { "variety": "DR-6", "count": 1 }] }""");
        var zero = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1, "priority": 0 }] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);
        Assert.Equal(
            [new StockerLine(new VarietyId("DR-5"), 1, 0) { Priority = DevicePriority.Rank(2) }, new StockerLine(new VarietyId("DR-6"), 1, 0)],
            system.Consumables.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task 装置にプレートの置き場所を足し置き場所ごとの設定を保存し合わない設定は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Consumables.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 3), Token);
        await system.Consumables.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Cutter, new ProcessTypeId("P"), new PlateCarriage(new PlateTypeId("PL"))), Token);
        await system.Consumables.AddVarietyAsync(new VarietyId("CU-1"), ConsumableKind.Cutter, Token);
        const string path = "/devices/AA0001/stocker-setting";

        var device = await OperateAsync(client, "/configuration/devices/AA0001/edit", """{ "panel": "D", "slots": [2], "platePlaces": 2 }""");
        var saved = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 1 }], "places": [{ "place": 2, "priority": 1, "counts": [{ "variety": "CU-1", "count": 3 }] }] }""");
        var slotsOnly = await OperateAsync(client, path, """{ "counts": [{ "variety": "DR-5", "count": 2 }] }""");
        var exceeds = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 1, "counts": [{ "variety": "CU-1", "count": 4 }] }] }""");
        var wrong = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 1, "counts": [{ "variety": "DR-5", "count": 1 }] }] }""");
        var noPlace = await OperateAsync(client, path, """{ "counts": [], "places": [{ "place": 3, "counts": [] }] }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), device);
        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "saved"), slotsOnly);
        Assert.Equal((HttpStatusCode.OK, "exceedsPlateCapacity"), exceeds);
        Assert.Equal((HttpStatusCode.OK, "wrongCarriage"), wrong);
        Assert.Equal((HttpStatusCode.OK, "noSuchPlace"), noPlace);
        Assert.Equal(2, system.Consumables.ReadConfiguration().Devices.Single().PlatePlaces);
        Assert.Equal(
            [new PlatePlaceLine(1, []), new PlatePlaceLine(2, [new PlaceCount(new VarietyId("CU-1"), 3)]) { Priority = DevicePriority.Rank(1) }],
            system.Consumables.ReadStatuses().Devices.Single().PlatePlaces);
    }

    [Fact]
    public async Task ステーションの消耗品の出庫を頼みステーションにないものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        system.Consumables.RegisterConsumable(new ConsumableId("T-2"), new VarietyId("DR-5"), ConsumableKind.Peeler, ConsumableCondition.New, new InStocker(new DeviceSerialNumber("AA0001"), new SlotRef(1, 1)));

        var requested = await OperateAsync(client, "/consumables/T-1/ship", "{}");
        var notAtStation = await OperateAsync(client, "/consumables/T-2/ship", "{}");
        var unknown = await OperateAsync(client, "/consumables/T-9/ship", "{}");

        Assert.Equal((HttpStatusCode.OK, "requested"), requested);
        Assert.Equal((HttpStatusCode.OK, "notAtStation"), notAtStation);
        Assert.Equal((HttpStatusCode.OK, "notAtStation"), unknown); // 登録されていない ID も、ステーションにないものとして断る
    }

    [Fact]
    public async Task 要確認の消耗品を直しもう要確認でなければ断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Consumables.ReportReadAtStationAsync(new StationSerialNumber("ST0001"), new ConsumableId("X-1"), Token); // 登録されていない ID は要確認

        var corrected = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "used" }""");
        var again = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "new" }""");
        var unknownVariety = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-9", "condition": "new" }""");
        var unknownCondition = await OperateAsync(client, "/consumables/X-1/correct", """{ "variety": "DR-5", "condition": "broken" }""");

        Assert.Equal((HttpStatusCode.OK, "corrected"), corrected);
        Assert.Equal((HttpStatusCode.OK, "notNeedingCheck"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownVariety.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownCondition.Status);
        Assert.Equal(ConsumableCondition.Used, system.Consumables.GetConsumable(new ConsumableId("X-1")).Condition);
    }

    [Fact]
    public async Task 届ける消耗品を指名して取り消し指名できないものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        system.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("DR-5"), ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(new StationSerialNumber("ST0001")));
        system.Consumables.RegisterConsumable(new ConsumableId("U-1"), new VarietyId("DR-5"), ConsumableKind.Peeler, ConsumableCondition.Used, new AtStation(new StationSerialNumber("ST0001")));

        var designated = await OperateAsync(client, "/consumables/T-1/designate", """{ "deviceSerialNumber": "AA0001" }""");
        var used = await OperateAsync(client, "/consumables/U-1/designate", """{ "deviceSerialNumber": "AA0001" }""");
        var noDevice = await OperateAsync(client, "/consumables/T-1/designate", "{}");
        Assert.Equal(DeviceTarget.To(new DeviceSerialNumber("AA0001")), system.Consumables.ReadConsumables().Single(c => c.Id.Value == "T-1").Designation);
        var canceled = await OperateAsync(client, "/consumables/T-1/cancel-designation", "{}");

        Assert.Equal((HttpStatusCode.OK, "designated"), designated);
        Assert.Equal((HttpStatusCode.OK, "notDesignatable"), used);
        Assert.Equal(HttpStatusCode.BadRequest, noDevice.Status);
        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal(DeviceTarget.None, system.Consumables.ReadConsumables().Single(c => c.Id.Value == "T-1").Designation);
    }

    [Fact]
    public async Task 在庫を手入力で登録し直し消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string body = """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/consumables", body)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/consumables", body)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        ConsumableRecord Record() => system.Consumables.ReadConsumables().Single();

        var registered = await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");
        var again = await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");
        var unknownPlace = await OperateAsync(client, "/consumables", """{ "id": "T-2", "variety": "DR-5", "condition": "new", "location": { "kind": "moon" } }""");
        Assert.Equal(new AtStation(new StationSerialNumber("ST0001")), Record().Location);

        var edited = await OperateAsync(client, "/consumables/T-1/edit", """{ "variety": "DR-6", "condition": "used", "location": { "kind": "slot", "deviceSerialNumber": "AA0001", "stocker": 1, "slot": 2 } }""");
        Assert.Equal((ConsumableVariety.Of(new VarietyId("DR-6")), ConsumableCondition.Used, (ConsumableLocation)new InStocker(new DeviceSerialNumber("AA0001"), new SlotRef(1, 2))), (Record().Variety, Record().Condition, Record().Location));
        var deleted = await OperateAsync(client, "/consumables/T-1/delete", "{}");
        var gone = await OperateAsync(client, "/consumables/T-1/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), registered);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownPlace.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Equal((HttpStatusCode.OK, "notFound"), gone);
        Assert.Empty(system.Consumables.ReadConsumables());

        // 削除したあとも、これまでの動きは同じ ID で読める（新しい順。操作した利用者のログイン名つき）
        using var history = JsonDocument.Parse(await client.GetStringAsync(new Uri("/consumables/T-1/history", UriKind.Relative), Token));
        var entries = history.RootElement.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(["deleted", "edited", "registered"], entries.Select(e => e.GetProperty("kind").GetString()));
        Assert.All(entries, e => Assert.Equal(("manualEntry", "screen"), (e.GetProperty("category").GetString(), e.GetProperty("operator").GetString())));
        Assert.Equal("slot", entries[1].GetProperty("location").GetProperty("kind").GetString());
        Assert.False(history.RootElement.GetProperty("hasMore").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(new Uri("/consumables/T-1/history?skip=-1", UriKind.Relative), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(new Uri("/consumables/T-1/history", UriKind.Relative), Token)).StatusCode);
    }

    // ---- ワークの設定（サイズ、フレームの種類） ----

    [Fact]
    public async Task ワークのサイズとフレームの種類を加え消し同じ名前は断り空の名前は頼みの誤りにする()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var addedSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        var sameSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        var blankSize = await OperateAsync(client, "/configuration/work-sizes", """{ "id": " " }""");
        var addedFrame = await OperateAsync(client, "/configuration/frame-types", """{ "id": "FR" }""");
        var deletedFrame = await OperateAsync(client, "/configuration/frame-types/FR/delete", "{}");
        var missingFrame = await OperateAsync(client, "/configuration/frame-types/FR/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), addedSize);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), sameSize);
        Assert.Equal(HttpStatusCode.BadRequest, blankSize.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedFrame);
        Assert.Equal((HttpStatusCode.OK, "saved"), deletedFrame);
        Assert.Equal((HttpStatusCode.OK, "notFound"), missingFrame);
        Assert.Equal([new WorkSizeId("12インチ")], system.WorkSettings.Sizes());
        Assert.Empty(system.WorkSettings.FrameTypes());
    }

    [Fact]
    public async Task ワークを運ぶキャリアの種類を形ごとに決め空のキャリアと知らない形は頼みの誤りにする()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var framed = await OperateAsync(client, "/configuration/work-carriers/framed", """{ "carrier": "frame-carrier" }""");
        var blank = await OperateAsync(client, "/configuration/work-carriers/bare", """{ "carrier": " " }""");
        var unknownForm = await OperateAsync(client, "/configuration/work-carriers/boxed", """{ "carrier": "x" }""");
        var upstream = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "upstream" }""");
        var badSource = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "robot" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), framed);
        Assert.Equal(HttpStatusCode.BadRequest, blank.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), upstream);
        Assert.Equal(HttpStatusCode.BadRequest, badSource.Status);
        Assert.Equal(DesignationSource.Upstream, system.WorkSettings.DesignationSource());
        Assert.Equal(WorkCarrier.Of(new CarrierTypeId("frame-carrier")), system.WorkSettings.CarrierFor(WorkForm.Framed));
        Assert.Equal(WorkCarrier.NotSet, system.WorkSettings.CarrierFor(WorkForm.Bare));
        Assert.Contains(new CarrierTypeId("frame-carrier"), FlowHubSystem.CarrierTypes(system.Consumables, system.WorkSettings)); // AGV に付けるキャリアの種類の候補に入る
    }

    [Fact]
    public async Task 装置のワークの設定を決め変え外し決めた装置は装置のタブから消せない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 2 }""");
        var again = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 2 }""");
        var unknownDevice = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "ZZ0009", "input": "bare", "output": "bare", "capacity": 1 }""");
        var badCapacity = await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "bare", "capacity": 0 }""");
        var badForm = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "box", "output": "bare", "capacity": 1 }""");
        var edited = await OperateAsync(client, "/configuration/device-work-settings/AA0001/edit", """{ "input": "framed", "output": "framed", "capacity": 3 }""");
        var deleteDevice = await OperateAsync(client, "/configuration/devices/AA0001/delete", "{}");
        var editedSetting = system.WorkSettings.DeviceSettings().Single();
        var removed = await OperateAsync(client, "/configuration/device-work-settings/AA0001/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), again);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknownDevice);
        Assert.Equal(HttpStatusCode.BadRequest, badCapacity.Status);
        Assert.Equal(HttpStatusCode.BadRequest, badForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "inUse"), deleteDevice);
        Assert.Equal(new DeviceWorkSetting(new DeviceSerialNumber("AA0001"), WorkForm.Framed, WorkForm.Framed, 3), editedSetting);
        Assert.Equal((HttpStatusCode.OK, "saved"), removed);
        Assert.Empty(system.WorkSettings.DeviceSettings());
    }

    [Fact]
    public async Task ローダーを加え変え消しほかと重なるパネルや形の誤りは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0001", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }""");
        var overlap = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0002", "panel": "S", "input": "bare", "output": "framed", "capacity": 2 }""");
        var badForm = await OperateAsync(client, "/configuration/loaders", """{ "serialNumber": "LD0003", "panel": "D", "input": "box", "output": "framed", "capacity": 2 }""");
        var edited = await OperateAsync(client, "/configuration/loaders/LD0001/edit", """{ "panel": "D", "input": "framed", "output": "framed", "capacity": 4 }""");
        var editedEntry = Assert.Single(system.WorkSettings.Loaders());
        var deleted = await OperateAsync(client, "/configuration/loaders/LD0001/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), overlap);
        Assert.Equal(HttpStatusCode.BadRequest, badForm.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal(new LoaderRegistration(new LoaderSerialNumber("LD0001"), D), editedEntry.Registration);
        Assert.Equal(new LoaderWorkSetting(WorkForm.Framed, WorkForm.Framed, 4), Assert.IsType<LoaderConfigured>(editedEntry.Setting).Setting);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Empty(system.WorkSettings.Loaders());
    }

    [Fact]
    public async Task レシピを加え直し消し合わないところは工程と装置を返して断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 1 }""");

        var added = await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut-12" }]] }""");
        var edited = await OperateAsync(client, "/configuration/recipes/R1/edit", """{ "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut-8" }]] }""");
        using var invalid = await client.PostAsync(
            new Uri("/configuration/recipes", UriKind.Relative),
            new StringContent("""{ "id": "R2", "steps": [[{ "serialNumber": "AA0001", "deviceData": "a" }], [{ "serialNumber": "AA0001", "deviceData": "b" }]] }""", System.Text.Encoding.UTF8, "application/json"),
            Token);
        using var invalidBody = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(Token));
        var emptySteps = await OperateAsync(client, "/configuration/recipes", """{ "id": "R3", "steps": [] }""");
        var removeSetting = await OperateAsync(client, "/configuration/device-work-settings/AA0001/delete", "{}");
        var deleted = await OperateAsync(client, "/configuration/recipes/R1/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal("recipeInvalid", invalidBody.RootElement.GetProperty("result").GetString());
        var problem = Assert.Single(invalidBody.RootElement.GetProperty("problems").EnumerateArray());
        Assert.Equal(("formsDisconnected", 2, "AA0001", "AA0001"), (problem.GetProperty("kind").GetString(), problem.GetProperty("step").GetInt32(), problem.GetProperty("serialNumber").GetString(), problem.GetProperty("to").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, emptySteps.Status);
        Assert.Equal((HttpStatusCode.OK, "inUse"), removeSetting);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Empty(system.WorkSettings.Recipes());
    }

    [Fact]
    public async Task 入庫したワークに指定し優先度を変え仮のIDを直して取り除ける()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/device-work-settings", """{ "serialNumber": "AA0001", "input": "bare", "output": "framed", "capacity": 1 }""");
        await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "cut" }]] }""");
        await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        await system.WorkSettings.AddLoaderAsync(new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("Z")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), new HashSet<PanelId> { new("Z") }, Token);
        await system.WorkLedger.ReportEnteredAsync(new LoaderSerialNumber("LD0001"), ReadWorkId.Unreadable, Token);

        var designated = await OperateAsync(client, "/works/TMP-000001/designate", """{ "recipe": "R1", "size": "12インチ", "priority": 2 }""");
        var again = await OperateAsync(client, "/works/TMP-000001/designate", """{ "recipe": "R1", "size": "12インチ" }""");
        var badPriority = await OperateAsync(client, "/works/TMP-000001/priority", """{ "priority": 0 }""");
        var unranked = await OperateAsync(client, "/works/TMP-000001/priority", "{}");
        var renamed = await OperateAsync(client, "/works/TMP-000001/rename", """{ "id": "W-1" }""");
        var notTemporary = await OperateAsync(client, "/works/W-1/rename", """{ "id": "W-2" }""");
        var record = Assert.Single(system.WorkLedger.Works());
        var notAbnormal = await OperateAsync(client, "/works/W-1/location", """{ "kind": "loader", "serialNumber": "LD0001", "completedSteps": 0 }""");
        var badLocation = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0001", "phase": "needsCheck", "completedSteps": 0 }""");
        var notNeedsCheck = await OperateAsync(client, "/works/W-1/retry-processing", "{}");
        var removed = await OperateAsync(client, "/works/W-1/remove", "{}");
        var missing = await OperateAsync(client, "/works/W-1/remove", "{}");

        Assert.Equal((HttpStatusCode.OK, "designated"), designated);
        Assert.Equal((HttpStatusCode.OK, "alreadyDesignated"), again);
        Assert.Equal(HttpStatusCode.BadRequest, badPriority.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), unranked);
        Assert.Equal((HttpStatusCode.OK, "saved"), renamed);
        Assert.Equal((HttpStatusCode.OK, "notTemporary"), notTemporary);
        Assert.Equal((new WorkId("W-1"), WorkPriority.None), (record.Id, Assert.IsType<WorkDesignated>(record.Stage).Priority));
        Assert.Equal((HttpStatusCode.OK, "notAbnormal"), notAbnormal);
        Assert.Equal(HttpStatusCode.BadRequest, badLocation.Status);
        Assert.Equal((HttpStatusCode.OK, "notNeedsCheck"), notNeedsCheck);
        Assert.Equal((HttpStatusCode.OK, "saved"), removed);
        Assert.Equal((HttpStatusCode.OK, "notFound"), missing);
    }

    // ---- 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定） ----

    [Fact]
    public async Task 加工の種類と消耗品の種類とプレートの種類と品種と入庫の予定を加え変え消し使われているものは断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/consumables", """{ "id": "T-1", "variety": "DR-5", "condition": "new", "location": { "kind": "station", "stationSerialNumber": "ST0001" } }""");

        var addedProcess = await OperateAsync(client, "/configuration/process-types", """{ "id": "Q" }""");
        var sameProcess = await OperateAsync(client, "/configuration/process-types", """{ "id": "Q" }""");
        var processInUse = await OperateAsync(client, "/configuration/process-types/P/delete", "{}");

        var addedPlate = await OperateAsync(client, "/configuration/plate-types", """{ "id": "PL", "capacity": 3 }""");
        var badCapacity = await OperateAsync(client, "/configuration/plate-types", """{ "id": "PL2", "capacity": 0 }""");
        var editedPlate = await OperateAsync(client, "/configuration/plate-types/PL/edit", """{ "capacity": 5 }""");
        var editedPeeler = await OperateAsync(client, "/configuration/kinds/peeler/edit", """{ "processType": "P", "carrier": "Z", "capacity": 4 }""");
        var peelerInUse = await OperateAsync(client, "/configuration/kinds/peeler/edit", """{ "processType": "Q", "carrier": "Z", "capacity": 4 }""");
        var cutterSetUp = await OperateAsync(client, "/configuration/kinds/cutter/edit", """{ "processType": "Q", "plate": "PL" }""");
        var carriageMismatch = await OperateAsync(client, "/configuration/kinds/cutter/edit", """{ "processType": "Q", "carrier": "Z", "capacity": 4 }""");
        var unknownKind = await OperateAsync(client, "/configuration/kinds/drill/edit", """{ "processType": "Q", "plate": "PL" }""");
        var plateInUse = await OperateAsync(client, "/configuration/plate-types/PL/delete", "{}");
        var plateCarrier = await OperateAsync(client, "/configuration/plate-carrier", """{ "carrier": "plate-carrier" }""");

        var addedVariety = await OperateAsync(client, "/configuration/varieties", """{ "id": "DR-7", "kind": "cutter" }""");
        var kindNotSetUp = await OperateAsync(client, "/configuration/varieties", """{ "id": "DR-8", "kind": "grindstone" }""");
        var varietyInUse = await OperateAsync(client, "/configuration/varieties/DR-5/edit", """{ "kind": "cutter" }""");
        var editedVariety = await OperateAsync(client, "/configuration/varieties/DR-6/edit", """{ "kind": "cutter" }""");

        var expected = await OperateAsync(client, "/configuration/varieties/DR-7/expected-arrivals", """{ "consumable": "T-5" }""");
        var stocked = await OperateAsync(client, "/configuration/varieties/DR-7/expected-arrivals", """{ "consumable": "T-1" }""");
        var removedExpected = await OperateAsync(client, "/configuration/expected-arrivals/T-5/delete", "{}");
        var removedStocked = await OperateAsync(client, "/configuration/expected-arrivals/T-1/delete", "{}");
        var deletedVariety = await OperateAsync(client, "/configuration/varieties/DR-7/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), addedProcess);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), sameProcess);
        Assert.Equal((HttpStatusCode.OK, "inUse"), processInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedPlate);
        Assert.Equal(HttpStatusCode.BadRequest, badCapacity.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedPlate);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedPeeler);
        Assert.Equal((HttpStatusCode.OK, "inUse"), peelerInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), cutterSetUp);
        Assert.Equal(HttpStatusCode.BadRequest, carriageMismatch.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unknownKind.Status);
        Assert.Equal((HttpStatusCode.OK, "inUse"), plateInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), plateCarrier);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("plate-carrier")), system.Consumables.ReadConfiguration().PlateCarrier);
        Assert.Equal((HttpStatusCode.OK, "saved"), addedVariety);
        Assert.Equal((HttpStatusCode.OK, "notFound"), kindNotSetUp);
        Assert.Equal((HttpStatusCode.OK, "inUse"), varietyInUse);
        Assert.Equal((HttpStatusCode.OK, "saved"), editedVariety);
        Assert.Equal((HttpStatusCode.OK, "saved"), expected);
        Assert.Equal((HttpStatusCode.OK, "alreadyRegistered"), stocked);
        Assert.Equal((HttpStatusCode.OK, "saved"), removedExpected);
        Assert.Equal((HttpStatusCode.OK, "notFound"), removedStocked);
        Assert.Equal((HttpStatusCode.OK, "saved"), deletedVariety);

        var configuration = system.Consumables.ReadConfiguration();
        Assert.Equal(["P", "Q"], configuration.ProcessTypes.Select(p => p.Value));
        Assert.Equal([new PlateTypeSettings(new PlateTypeId("PL"), 5)], configuration.PlateTypes.Select(p => p.Settings));
        Assert.Equal([("DR-5", "peeler"), ("DR-6", "cutter")], configuration.Varieties.Select(v => (v.Variety.Value, v.Kind.Id)));
        Assert.Equal(["Z", "plate-carrier"], system.Consumables.CarrierTypes.Select(c => c.Value));
    }

    [Fact]
    public async Task 装置とステーションを公開中のマップの受け渡しパネルで加え変え消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // マップの受け渡しパネルは S と D
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/configuration/devices";
        const string device = """{ "serialNumber": "BB0001", "panel": "D", "slots": [2, 3] }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, device)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, device)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, path, device);
        var notTransfer = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "A", "slots": [1] }""");
        var taken = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "D", "slots": [1] }""");
        var noStocker = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "CC0001", "panel": "S", "slots": [] }"""); // ストッカーも置き場所もない装置（ワークだけの装置）
        var noStockerKind = system.Consumables.ReadConfiguration().Devices.Single(d => d.Device.Value == "CC0001").Registration;
        var noStockerDeleted = await OperateAsync(client, "/configuration/devices/CC0001/delete", "{}");
        var oddSerial = await OperateAsync(client, "/configuration/devices", """{ "serialNumber": "1号機", "panel": "S", "slots": [1] }"""); // 形が違うシリアルナンバーで、装置の種類がない
        var badRank = await OperateAsync(client, "/configuration/devices/BB0001/edit", """{ "panel": "D", "slots": [4], "slotRanks": [{ "stocker": 1, "slot": 5, "rank": 1 }] }""");
        var edited = await OperateAsync(client, "/configuration/devices/BB0001/edit", """{ "panel": "D", "slots": [4], "slotRanks": [{ "stocker": 1, "slot": 3, "rank": 1 }] }""");
        var ranks = system.Consumables.ReadConfiguration().Devices.Single(d => d.Device.Value == "BB0001").SlotRanks;
        var noKinds = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": [] }""");
        var mixedKinds = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": ["cutter", "peeler"] }""");
        var station = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0001", "panel": "S", "kinds": ["peeler"] }""");
        var secondStation = await OperateAsync(client, "/configuration/stations", """{ "serialNumber": "ST0002", "panel": "S", "kinds": ["peeler"] }"""); // 受け渡しパネルが使われている
        var oldest = await OperateAsync(client, "/configuration/station-selection", """{ "rule": "oldest" }""");
        var unknownRule = await OperateAsync(client, "/configuration/station-selection", """{ "rule": "random" }""");
        var deleted = await OperateAsync(client, "/configuration/devices/BB0001/delete", "{}");
        var gone = await OperateAsync(client, "/configuration/stations/ST0009/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), notTransfer);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), taken);
        Assert.Equal((HttpStatusCode.OK, "saved"), noStocker);
        Assert.Equal((HttpStatusCode.OK, "kindRequired"), oddSerial);
        Assert.Equal(new DeviceKind("CC"), Assert.IsType<RegisteredDevice>(noStockerKind).Registration.Kind); // 装置の種類は、先頭の2文字
        Assert.Equal((HttpStatusCode.OK, "saved"), noStockerDeleted);
        Assert.Equal(HttpStatusCode.BadRequest, badRank.Status); // ないスロットに順位を付けた
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal(new Dictionary<SlotRef, int> { [new SlotRef(1, 3)] = 1 }, ranks);
        Assert.Equal(HttpStatusCode.BadRequest, noKinds.Status);
        Assert.Equal(HttpStatusCode.BadRequest, mixedKinds.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), station);
        Assert.Equal((HttpStatusCode.OK, "panelUnavailable"), secondStation);
        Assert.Equal((HttpStatusCode.OK, "saved"), oldest);
        Assert.Equal(HttpStatusCode.BadRequest, unknownRule.Status);
        Assert.Equal(StationSelectionRule.Oldest, system.Consumables.StationSelection);
        Assert.Equal((HttpStatusCode.OK, "saved"), deleted);
        Assert.Equal((HttpStatusCode.OK, "notFound"), gone);
        var configuration = system.Consumables.ReadConfiguration();
        Assert.Empty(configuration.Devices);
        Assert.Equal([new StationConfigurationView(new StationSerialNumber("ST0001"), S, InUse: false) { Kinds = [ConsumableKind.Peeler] }], configuration.Stations);
    }

    // ---- マップの下書き（マップの編集の画面から） ----

    [Fact]
    public async Task 下書きがなければ公開中の版の写しを返し保存したら番号を進めて古い番号からの保存は断る()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/map/draft", "{}")).Status);
        using var anonymousDraft = await anonymous.GetAsync(new Uri("/map/draft", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDraft.StatusCode);
        var first = await GetJsonAsync(client, "/map/draft");
        Assert.Equal(0, (int)first["revision"]!);
        Assert.Null(first["savedAt"]);
        Assert.Equal(1, (int)first["publishedVersion"]!);
        Assert.Equal(["A", "S", "D"], first["draft"]!["panels"]!.AsArray().Select(p => (string)p!["id"]!));

        // 検証しない：つながりの先のパネルがなくても保存できる
        const string Draft = """{ "panelSizeMm": 1000, "panels": [{ "id": "P1", "type": "Normal", "hasChargingPin": false, "carrierLoweringHeading": null, "column": 0, "row": 0, "crossOffsetEastMm": 0, "crossOffsetSouthMm": 0, "outline": null }], "connections": [{ "from": "P1", "to": "NOWHERE", "distanceMm": 1000, "heading": 90, "oneWay": false }] }""";
        var save = $$"""{ "revision": 0, "draft": {{Draft}} }""";
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/map/draft", save)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var saved = await OperateAsync(client, "/map/draft", save);
        var stale = await OperateAsync(client, "/map/draft", $$"""{ "revision": 0, "draft": {{Draft}} }""");
        var noDraft = await OperateAsync(client, "/map/draft", """{ "revision": 1 }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), saved);
        Assert.Equal((HttpStatusCode.OK, "stale"), stale);
        Assert.Equal(HttpStatusCode.BadRequest, noDraft.Status);
        var second = await GetJsonAsync(client, "/map/draft");
        Assert.Equal(1, (int)second["revision"]!);
        Assert.NotNull(second["savedAt"]);
        Assert.Equal("NOWHERE", (string)second["draft"]!["connections"]![0]!["to"]!);
    }

    [Fact]
    public async Task 下書きを公開するときと同じに検証して見つかった問題を文で返す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var published = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        const string Broken = """{ "panelSizeMm": 1000, "panels": [{ "id": "P1", "type": "Normal", "hasChargingPin": false, "carrierLoweringHeading": null, "column": 0, "row": 0, "crossOffsetEastMm": 0, "crossOffsetSouthMm": 0, "outline": null }], "connections": [{ "from": "P1", "to": "NOWHERE", "distanceMm": 1000, "heading": 90, "oneWay": false }] }""";

        var ok = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{published}} }""");
        var broken = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{Broken}} }""");

        Assert.Empty(ok["problems"]!.AsArray());
        Assert.Contains(broken["problems"]!.AsArray(), p => ((string)p!).Contains("NOWHERE", StringComparison.Ordinal));
        Assert.Equal(0, (int)(await GetJsonAsync(client, "/map/draft"))["revision"]!); // 検証では保存しない
        var saved = await PostJsonAsync(client, "/map/draft", $$"""{ "revision": 0, "draft": {{Broken}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", new JsonObject { ["revision"] = (int)saved["revision"]! }.ToJsonString());
        Assert.Equal("problems", (string?)refused["result"]);
        Assert.Contains(refused["problems"]!.AsArray(), p => ((string)p!).Contains("NOWHERE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGVがいるパネルをなくす版は公開を断りどのAGVかを出しほかは停止中で走っているAGVがなければ公開してすぐ切り替え下書きを消す()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.AssignmentPaused, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using (await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token))
        {
        }

        // A を P1 に置き換えた版（A にいる AG0001 は、いるパネルがなくなる）
        var original = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var draft = original.Replace("\"A\"", "\"P1\"", StringComparison.Ordinal);
        var stale = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 5, "draft": {{draft}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{draft}} }""");

        Assert.Equal("stale", (string)stale["result"]!);
        Assert.Equal("problems", (string)refused["result"]!);
        Assert.Contains(refused["problems"]!.AsArray(), p => ((string)p!).Contains("AGV AG0001 がいるパネル A", StringComparison.Ordinal));
        var agv = system.Traffic.GetAgv(Agv1);
        Assert.Equal((ControlStatus.AssignmentPaused, AgvPosition.At(new PanelId("A"), new Heading(0))), (agv.Control, agv.Position)); // 何も変えていない

        // AGV がいるパネルを残した版は、公開する
        var published = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{original}} }""");
        Assert.Equal("published", (string)published["result"]!);
        Assert.Equal(2, (int)published["version"]!);
        Assert.Empty(published["agvs"]!.AsArray());
        var after = await GetJsonAsync(client, "/map/draft");
        Assert.Null(after["savedAt"]); // 下書きは消え、公開中の版の写しから始める
        Assert.Equal(2, (int)after["publishedVersion"]!);
        Assert.Contains(after["draft"]!["panels"]!.AsArray(), p => (string)p!["id"]! == "A");
    }

    [Fact]
    public async Task マップの公開中はスタートを待たせず断り公開後の再操作で開始する()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var draft = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationToken = Token;
        using var release = new ManualResetEventSlim();
        _logs.OnRecorded = entry =>
        {
            if (entry.Category != typeof(MapPublisher).FullName) return;
            publishing.TrySetResult();
            release.Wait(cancellationToken);
        };
        var publish = PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{draft}} }""");
        try
        {
            await publishing.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            using var response = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("mapPublishing", (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["result"]);
        }
        finally
        {
            release.Set();
            await publish;
        }
        Assert.Equal("published", (string?)(await publish)["result"]);
        Assert.Equal("stopped", await StatusAsync(client));
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        Assert.Equal("started", await StatusAsync(client));
    }

    [Fact]
    public async Task 運転中と装置の受け渡しパネルがなくなる版は公開しない()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync(); // 装置 AA0001 は D、ステーション ST0001 は S
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var published = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        var withoutD = published.Replace("\"D\"", "\"D9\"", StringComparison.Ordinal);

        var validated = await PostJsonAsync(client, "/map/draft/validate", $$"""{ "draft": {{withoutD}} }""");
        var refused = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{withoutD}} }""");
        using var started = await Send("/system/start", "{}", await FormToken("/identity/user/session"));
        started.EnsureSuccessStatusCode();

        var running = await PostJsonAsync(client, "/map/draft/publish", $$"""{ "revision": 0, "draft": {{published}} }""");

        Assert.Contains(validated["problems"]!.AsArray(), p => ((string)p!).StartsWith("装置 AA0001 の受け渡しパネル D が", StringComparison.Ordinal));
        Assert.Equal("problems", (string)refused["result"]!);
        Assert.Equal("running", (string)running["result"]!);
        Assert.Equal(1, (int)(await GetJsonAsync(client, "/map/draft"))["publishedVersion"]!);
    }

    [Fact]
    public async Task キャリアの高さを手入力で入れて空にでき下書きと一緒に読める()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // 受け渡しパネルは S と D
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string path = "/map/carrier-heights/S";
        const string set = """{ "heightMm": 320 }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, path, set)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, path, set)).Status);
        Assert.Empty((await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray());
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var saved = await PostJsonAsync(client, path, set);
        var heights = (await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray();
        var notTransfer = await PostJsonAsync(client, "/map/carrier-heights/A", """{ "heightMm": 320 }""");
        var zero = await OperateAsync(client, "/map/carrier-heights/S", """{ "heightMm": 0 }""");
        var cleared = await PostJsonAsync(client, "/map/carrier-heights/S", """{ "heightMm": null }""");

        Assert.Equal("saved", (string)saved["result"]!);
        Assert.Equal("manual", (string)saved["height"]!["source"]!);
        Assert.Equal(("S", 320), ((string)heights.Single()!["panel"]!, (int)heights.Single()!["heightMm"]!));
        Assert.Equal("notTransferPanel", (string)notTransfer["result"]!);
        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);
        Assert.Equal("saved", (string)cleared["result"]!);
        Assert.Null(cleared["height"]);
        Assert.Empty((await GetJsonAsync(client, "/map/draft"))["heights"]!.AsArray());
    }

    private static async Task<JsonNode> PostJsonAsync(HttpClient client, string path, string body)
    {
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
    }

    private static async Task<JsonNode> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
    }

    // ---- AGV の種類（AGV と AGV の種類の登録の画面から） ----

    [Fact]
    public async Task AGVの種類を加え変え消し変えた値は動いているAGVに効く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]); // 種類 small を AG0001 が使う
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        const string addType = """{"id":"large","name":"大きい","forward":800,"backward":400,"rotation":90,"special":false}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agv-types", addType)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agv-types", addType)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var added = await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "chargeAt": null, "resumeAt": null, "special": false }""");
        var sameId = await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "別", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var sameName = await OperateAsync(client, "/agv-types", """{ "id": "huge", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var badId = await OperateAsync(client, "/agv-types", """{ "id": "大", "name": "とても大きい", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");
        var edited = await OperateAsync(client, "/agv-types/small/edit", """{ "name": "小さい", "forward": 600, "backward": 300, "rotation": 45, "chargeAt": 30, "resumeAt": 90, "special": true }""");
        var inUse = await OperateAsync(client, "/agv-types/small/delete", "{}");
        var deleted = await OperateAsync(client, "/agv-types/large/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "idTaken"), sameId);
        Assert.Equal((HttpStatusCode.OK, "nameTaken"), sameName);
        Assert.Equal(HttpStatusCode.BadRequest, badId.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), edited);
        Assert.Equal((HttpStatusCode.OK, "inUse"), inUse);
        Assert.Equal((HttpStatusCode.OK, "deleted"), deleted);
        Assert.True(system.Traffic.GetAgv(Agv1).CanTravelSpecialTransfer); // 動いている AGV に効いた
        Assert.Equal([new AgvTypeView("small", "小さい", 600, 300, 45, 30, 90, true)], system.Fleet.Current.Types);
    }

    // ---- AGV の登録（AGV と AGV の種類の登録の画面から） ----

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50, Token);
        }

        return condition();
    }

    private static AgvRegistrationView? RegistrationOf(FlowHubSystem system, string id) => system.Fleet.Current.Agvs.SingleOrDefault(a => a.SerialNumber == id);

    [Fact]
    public async Task AGVを加え変え消す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []); // 種類 small
        await SeedConsumablesAsync(); // キャリアの種類 X
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        const string registration = """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""";
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymous, "/agv-registrations", registration)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await OperateAsync(client, "/agv-registrations", registration)).Status);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/agv-types", """{ "id": "large", "name": "大きい", "forward": 800, "backward": 400, "rotation": 90, "special": true }""");

        var added = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""");
        var again = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0005", "type": "small", "carrier": "X" }""");
        var unknownCarrier = await OperateAsync(client, "/agv-registrations", """{ "serialNumber": "AG0006", "type": "small", "carrier": "Q" }""");
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(new AgvSerialNumber("AG0005")).Control); // 加えた AGV は切り離しから
        var changed = await OperateAsync(client, "/agv-registrations/AG0005/edit", """{ "type": "large", "carrier": "X" }""");
        Assert.True(system.Traffic.GetAgv(new AgvSerialNumber("AG0005")).CanTravelSpecialTransfer); // 変えた種類が、動かす AGV に効いた
        Assert.Equal(new AgvRegistrationView("AG0005", "large", "X", "both"), RegistrationOf(system, "AG0005"));
        var deleted = await OperateAsync(client, "/agv-registrations/AG0005/delete", "{}");

        Assert.Equal((HttpStatusCode.OK, "saved"), added);
        Assert.Equal((HttpStatusCode.OK, "idTaken"), again);
        Assert.Equal(HttpStatusCode.BadRequest, unknownCarrier.Status);
        Assert.Equal((HttpStatusCode.OK, "saved"), changed);
        Assert.Equal((HttpStatusCode.OK, "deleted"), deleted);
        Assert.Null(RegistrationOf(system, "AG0005"));
        Assert.DoesNotContain(system.Traffic.ListAgvs(), a => a.Id.Value == "AG0005");
    }

    [Fact]
    public async Task 初めてGETしてきたAGVを自動で登録して知らせ種類とキャリアの種類を入れたら動かすAGVになる()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        using var agv = new HttpClient { BaseAddress = client.BaseAddress };
        Assert.Empty(await CommandsAsync(agv, -1, "AG0009"));
        // 知らせは、リクエストのあとの後始末で届く（応答が返ってから届くことがある）
        Assert.True(await EventuallyAsync(() => RegistrationOf(system, "AG0009") is not null));
        Assert.Equal(new AgvRegistrationView("AG0009", null, null, "unconfigured"), RegistrationOf(system, "AG0009"));
        Assert.Contains(system.Notices.Recent, n => n.Title == "AGV を登録しました" && n.Detail.Contains("AG0009", StringComparison.Ordinal));

        var configured = await OperateAsync(client, "/agv-registrations/AG0009/edit", """{ "type": "small", "carrier": "X" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), configured);
        Assert.Equal(new AgvRegistrationView("AG0009", "small", "X", "both"), RegistrationOf(system, "AG0009"));
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(new AgvSerialNumber("AG0009")).Control);
    }

    [Fact]
    public async Task 登録が食い違っているAGVを足りない側に登録してそろえる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv2]); // AG0001 は走行だけ、AG0002 は配車だけ
        await SeedConsumablesAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var trafficOnly = await OperateAsync(client, "/agv-registrations/AG0001/align", """{ "carrier": "X" }""");
        var dispatchOnly = await OperateAsync(client, "/agv-registrations/AG0002/align", """{ "type": "small" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), trafficOnly);
        Assert.Equal((HttpStatusCode.OK, "saved"), dispatchOnly);
        Assert.Equal("both", RegistrationOf(system, "AG0001")!.Registration);
        Assert.Equal("both", RegistrationOf(system, "AG0002")!.Registration);
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv1).Control); // そろえた AGV は切り離しから
        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv2).Control);
    }

    [Fact]
    public async Task AGVの種類を片方のDBに書けなかったら先に書いた方を元に戻す()
    {
        await SeedAsync(trafficAgvs: [], dispatchingAgvs: []);
        var options = Database;
        var dispatching = await DispatchingDatabase.OpenAsync(b => Databases.Configure(b, options, DispatchingDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await dispatching.AddAgvTypeAsync("ghost", ChargePercent.Default, ChargePercent.Default, Token); // 配車の側にだけ、同じ ID の種類がある
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var result = await OperateAsync(client, "/agv-types", """{ "id": "ghost", "name": "幽霊", "forward": 800, "backward": 400, "rotation": 90, "special": false }""");

        Assert.Equal((HttpStatusCode.OK, "failed"), result);
        var trafficStore = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        Assert.DoesNotContain(await trafficStore.LoadAgvTypesAsync(Token), t => t.Id == "ghost");
    }

    private static async Task<(HttpStatusCode Status, string? Result)> OperateAsync(HttpClient client, string path, string body)
    {
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        return (response.StatusCode, text.TrimStart().StartsWith('{') ? (string?)JsonNode.Parse(text)!["result"] : null);
    }

    // ---- 画面へのリアルタイムの知らせ（SignalR） ----

    [Fact]
    public async Task 画面がつないだときに今の運転状態が届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeSignedInScreenAsync(system);
        var received = new SnapshotQueue<SystemStatusSnapshot>();
        await using var screen = await ConnectScreenAsync(client, received);

        var first = await received.NextAsync();

        Assert.Equal("started", first.State);
    }

    [Fact]
    public async Task 画面がつないだときに公開中のマップと外形のある装置とステーションが届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var options = Database;
        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        await devices.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), S), new HashSet<PanelId> { S }, Token);
        await consumables.AddStationAsync(new StationLayout(new StationSerialNumber("ST0001"), S, [ConsumableKind.Peeler]), Token);
        await devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("AA0001"), D, new DeviceKind("AA")), new HashSet<PanelId> { D }, Token);
        await consumables.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("AA0001"), D, [2]), Token); // D には外形がない
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var map = new SnapshotQueue<MapViewSnapshot>();
        await using var screen = await ConnectScreenAsync(client, new SnapshotQueue<SystemStatusSnapshot>(), map: map);

        var first = await map.NextAsync();

        Assert.Equal(1, first.MapVersion);
        Assert.Equal(1000, first.PanelSizeMm);
        Assert.Equal(["A", "S", "D"], first.Panels.Select(p => p.Id));
        Assert.Equal(new PanelView("S", "Transfer", false, null, 0, 0, 0, 0), first.Panels[1]);
        Assert.Equal(2, first.Connections.Count);
        Assert.Equal([new EquipmentView("ST0001", "station", "S", new OutlineView(-500, -1200, 2000, 1500))], first.Equipment);
    }

    [Fact]
    public async Task 運転状態が変わったら新しい番号で全員に届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeSignedInScreenAsync(system);
        var receivedA = new SnapshotQueue<SystemStatusSnapshot>();
        var receivedB = new SnapshotQueue<SystemStatusSnapshot>();
        await using var screenA = await ConnectScreenAsync(client, receivedA);
        await using var screenB = await ConnectScreenAsync(client, receivedB);
        var first = await receivedA.NextAsync();
        await receivedB.NextAsync();

        using var stopped = await Send("/system/stop", "{}", await FormToken("/identity/user/session"));
        var changedA = await receivedA.NextAsync();
        var changedB = await receivedB.NextAsync();

        Assert.Equal("stopped", changedA.State);
        Assert.True(changedA.Version > first.Version);
        Assert.Equal(changedA, changedB);
    }

    [Fact]
    public async Task 画面がつないだときにAGVの様子が届き充電残量が変わったら新しい番号で届く()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var agvs = new SnapshotQueue<AgvsWire>();
        await using var screen = await ConnectScreenAsync(client, new SnapshotQueue<SystemStatusSnapshot>(), agvs);

        var first = await agvs.NextAsync();
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 57 }""", Encoding.UTF8, "application/json"),
            Token);
        var changed = await agvs.NextAsync();

        var agv = Assert.Single(first.Agvs);
        Assert.Equal(new AgvSnapshot("AG0001", null, null, "unregistered", "detached", false, null), agv); // 新しく登録した AGV は、切り離しで位置がわからない
        Assert.True(changed.Version > first.Version);
        Assert.Equal(57, Assert.Single(changed.Agvs).BatteryPercent);
    }

    private async Task<HubConnection> ConnectScreenAsync(HttpClient client, SnapshotQueue<SystemStatusSnapshot> received, SnapshotQueue<AgvsWire>? agvs = null, SnapshotQueue<MapViewSnapshot>? map = null)
    {
        var connection = new HubConnectionBuilder().WithUrl(new Uri(client.BaseAddress!, "/hubs/screen"), options => options.Cookies = _cookies).Build();
        connection.On<SystemStatusSnapshot>("systemStatus", received.Add);
        connection.On<AgvsWire>("agvs", snapshot => agvs?.Add(snapshot));
        connection.On<MapViewSnapshot>("map", snapshot => map?.Add(snapshot));
        await connection.StartAsync(Token);
        return connection;
    }

    /// <summary>画面に届いた AGV の様子（受け取るための形）。</summary>
    private sealed record AgvsWire(long Version, AgvSnapshot[] Agvs);

    /// <summary>届いた様子を、届いた順に取り出す。</summary>
    private sealed class SnapshotQueue<T>
    {
        private readonly System.Threading.Channels.Channel<T> _channel = System.Threading.Channels.Channel.CreateUnbounded<T>();

        public void Add(T snapshot) => _channel.Writer.TryWrite(snapshot);

        public async Task<T> NextAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            return await _channel.Reader.ReadAsync(timeout.Token);
        }
    }

    private static async Task<string?> StatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/system/status", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["state"];
    }
}
