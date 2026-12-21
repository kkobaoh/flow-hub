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
/// 組み立てのテストの、起動の準備（一時フォルダーの SQLite、構成を入れる、起動する、窓口を開く、ログイン済みのクライアントを作る）と、
/// 窓口に話しかける小道具。主題ごとのテストは、これを受け継ぐ。
/// </summary>
public abstract class FlowHubSystemTestBase : IAsyncDisposable
{
    private protected static readonly AgvSerialNumber Agv1 = new("AG0001");
    private protected static readonly AgvSerialNumber Agv2 = new("AG0002");
    private protected static readonly AgvSerialNumber Agv3 = new("AG0003");
    private protected static readonly PanelId A = new("A");
    private protected static readonly PanelId S = new("S");
    private protected static readonly PanelId D = new("D");
    private protected static readonly CarrierTypeId CarrierX = new("X");

    /// <summary>
    /// 上位と連携するとき、起動したら最初に届く報告（起動のときは、いつも停止から始めるので、全体の状態の「停止」。連番は 1）。
    /// 上位へ届いた報告を数えるテストは、これを数え始めにする。
    /// </summary>
    private protected static readonly FlowHub.HostLink.Contracts.HostOperationReport StoppedOnLaunch = new(FlowHub.HostLink.Contracts.HostOperationState.Stopped);

    private protected readonly string _directory = Path.Combine(Path.GetTempPath(), "flowhub-tests", Guid.NewGuid().ToString("N"));
    private protected readonly RecordingLoggerProvider _logs = new();
    private protected readonly ILoggerFactory _loggerFactory;
    private protected FlowHubSystem? _system;
    private protected WebApplication? _app;
    private protected HttpClient? _client;
    private protected readonly CookieContainer _cookies = new();

    private protected FlowHubSystemTestBase() => _loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(_logs));

    private protected static CancellationToken Token => TestContext.Current.CancellationToken;

    private protected DatabaseOptions Database => new() { Provider = DatabaseProvider.Sqlite, SqliteDirectory = _directory };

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
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// DB のファイルを置いたディレクトリを消す。
    /// </summary>
    /// <remarks>
    /// 画面がつないだときの送り（ハブの OnConnectedAsync）は、テストが最初の様子を受け取ったあとも、残りの様子を送るために DB を読み続けている。
    /// アプリを止めても、取り消された読み込みが DB のファイルを手放すまで少しかかるので、消せるまで少し待ってやり直す。
    /// </remarks>
    private protected static async Task DeleteDirectoryAsync(string directory)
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
    private protected async Task SeedAsync(AgvSerialNumber[] trafficAgvs, AgvSerialNumber[] dispatchingAgvs)
    {
        var options = Database;
        var map = await MapDatabase.OpenAsync(b => Databases.Configure(b, options, MapDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await map.PublishAsync(MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(S, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, S, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [A] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [S] = new(new GridPosition(0, 0), CrossOffset.None, new Outline(-500, -1200, 2000, 1500)),
                [D] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
            })).Snapshot!, TestContext.Current.CancellationToken);

        var traffic = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await traffic.AddAgvTypeAsync("small", new AgvMotion(500, 250, 90), Token);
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

    private protected async Task<FlowHubSystem> StartAsync(bool startOnLaunch = false)
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions { CommandWait = TimeSpan.FromMilliseconds(300) }, new SimulatorOptions(), StartOnLaunch: startOnLaunch, HasSetupPassword: true);
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    private protected async Task<HttpClient> ServeAsync(FlowHubSystem system, bool setupLogin = false)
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

    private protected async Task<string> FormToken(string path)
    {
        var json = JsonNode.Parse(await _client!.GetStringAsync(new Uri(path, UriKind.Relative), Token));
        return json!["requestToken"]!.GetValue<string>();
    }

    private protected async Task<HttpResponseMessage> Send(string path, string json, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-FlowHub-CSRF", csrf);
        if (RevisionFor(path) is { } revision)
        {
            request.Headers.Add(SettingsRevisions.Header, revision);
        }

        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _client!.SendAsync(request, Token);
    }

    private protected async Task<HttpClient> ServeSignedInScreenAsync(FlowHubSystem system)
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

    /// <summary>別の端末としてログインし、ログインの Cookie を返す。</summary>
    private protected static async Task<string> LoginAsync(HttpClient client, string userId, string password)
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
    private protected static async Task<HttpResponseMessage> WithCookieAsync(Uri baseAddress, string cookie)
    {
        using var client = new HttpClient { BaseAddress = baseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/identity/user/session", UriKind.Relative));
        request.Headers.Add("Cookie", "FlowHub.User=" + cookie);
        return await client.SendAsync(request, Token);
    }

    private protected static async Task<JsonArray> CommandsAsync(HttpClient client, long lastReceived, string agv = "AG0001")
    {
        using var response = await client.GetAsync(new Uri($"/agv/{agv}/commands?lastReceived={lastReceived}", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["commands"]!.AsArray();
    }

    /// <summary>装置 AA0001（スロット2つ）とステーション ST0001、品種 DR-5 と DR-6 を DB に入れる。</summary>
    private protected async Task SeedConsumablesAsync()
    {
        var options = Database;
        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        await consumables.AddProcessTypeAsync(new ProcessTypeId("P"), Token);
        await consumables.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("P"), new CarrierCarriage(CarrierX, 2)), Token);
        await consumables.AddVarietyAsync(new VarietyId("DR-5"), ConsumableKind.GrinderWheel, Token);
        await consumables.AddVarietyAsync(new VarietyId("DR-6"), ConsumableKind.GrinderWheel, Token);
        await devices.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), S), new HashSet<PanelId> { S }, Token);
        await consumables.AddStationAsync(new StationLayout(new StationSerialNumber("ST0001"), S, [ConsumableKind.GrinderWheel]), Token);
        await devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("AA0001"), D, new DeviceKind("AA")), new HashSet<PanelId> { D }, Token);
        await consumables.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("AA0001"), D, [2]), Token);
    }

    private protected static async Task<JsonNode> PostJsonAsync(HttpClient client, string path, string body)
    {
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), new StringContent(body, Encoding.UTF8, "application/json"), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
    }

    private protected static async Task<JsonNode> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
    }

    private protected static AgvRegistrationView? RegistrationOf(FlowHubSystem system, string id) => system.Fleet.Current.Agvs.SingleOrDefault(a => a.SerialNumber == id);

    /// <summary>応答の状態コードと、中身の <c>result</c>（なければ null）。</summary>
    private protected static async Task<(HttpStatusCode Status, string? Result)> ResultOf(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        return (response.StatusCode, text.TrimStart().StartsWith('{') ? (string?)JsonNode.Parse(text)!["result"] : null);
    }

    private protected async Task<(HttpStatusCode Status, string? Result)> OperateAsync(HttpClient client, string path, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (RevisionFor(path) is { } revision)
        {
            request.Headers.Add(SettingsRevisions.Header, revision); // 画面と同じく、今のタブの版を添える
        }

        using var response = await client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        return (response.StatusCode, text.TrimStart().StartsWith('{') ? (string?)JsonNode.Parse(text)!["result"] : null);
    }

    /// <summary>
    /// 後始末をして、それまでに公開したイベントを届け終えるまで待つ。裏の処理（タイマー、シミュレーター、上位への報告など）が
    /// 届けている途中だと、後始末（<see cref="FlowHubSystem.AfterWorkAsync"/>）は待たずに戻り、イベントはその裏の処理があとで届けるため
    /// （届けている側を待つと、購読者がシミュレーターの完了を待つときに、互いに待って止まる。2026-12-20 に調べた）。
    /// </summary>
    private protected static async Task SettleAsync(FlowHubSystem system)
    {
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.Delivery.IsIdle), "イベントを届け終えませんでした。");
    }

    /// <summary>設定の保存の口なら、今のタブの版（設定の保存の口でなければ null）。</summary>
    private protected string? RevisionFor(string path)
    {
        if (_system is null)
        {
            return null;
        }

        try
        {
            return _system.SettingsRevisions.Current(SettingsRevisions.TabOf(path));
        }
        catch (InvalidOperationException)
        {
            return null; // 版を持たない口
        }
    }

    private protected async Task<HubConnection> ConnectScreenAsync(HttpClient client, SnapshotQueue<SystemStatusSnapshot> received, SnapshotQueue<AgvsWire>? agvs = null, SnapshotQueue<MapViewSnapshot>? map = null)
    {
        var connection = new HubConnectionBuilder().WithUrl(new Uri(client.BaseAddress!, "/hubs/screen"), options => options.Cookies = _cookies).Build();
        connection.On<SystemStatusSnapshot>("systemStatus", received.Add);
        connection.On<AgvsWire>("agvs", snapshot => agvs?.Add(snapshot));
        connection.On<MapViewSnapshot>("map", snapshot => map?.Add(snapshot));
        await connection.StartAsync(Token);
        return connection;
    }

    /// <summary>画面に届いた AGV の様子（受け取るための形）。</summary>
    private protected sealed record AgvsWire(long Version, AgvSnapshot[] Agvs);

    /// <summary>届いた様子を、届いた順に取り出す。</summary>
    private protected sealed class SnapshotQueue<T>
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

    private protected static async Task<string?> StatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/system/status", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["state"];
    }
}
