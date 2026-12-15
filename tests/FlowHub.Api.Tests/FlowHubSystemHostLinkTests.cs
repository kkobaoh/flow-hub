using FlowHub.Api.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：上位システムとの連携のモード（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// 読めない値と、まだ作っていないモードは、既定で動かさずに、起動を止めて知らせる。
/// </summary>
public sealed class FlowHubSystemHostLinkTests : FlowHubSystemTestBase
{
    private FlowHubSettings Settings(string? work, string? consumable)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = work;
        configuration["HostLink:ConsumableMode"] = consumable;
        return FlowHubSettings.Read(configuration, _directory);
    }

    [Theory]
    [InlineData("HostLink:ConsumableMode", null, "Standard")]
    [InlineData("HostLink:ConsumableMode", "Integrated", "Connected")]
    public async Task まだ作っていないモードを選ぶと起動を止めてわけを知らせる(string key, string? work, string? consumable)
    {
        var written = work is null or "Integrated" ? consumable! : work;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"「{written}」", exception.Message, StringComparison.Ordinal);
        Assert.Contains("まだ作っていない", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error
            && entry.Message.Contains(key, StringComparison.Ordinal)
            && entry.Message.Contains($"「{written}」", StringComparison.Ordinal));
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any()); // 何も始めない（DB も開かない）
    }

    [Theory]
    [InlineData("HostLink:WorkMode", "Stand", null)]
    [InlineData("HostLink:WorkMode", "", null)]
    [InlineData("HostLink:ConsumableMode", null, "MES")]
    [InlineData("HostLink:ConsumableMode", "Integrated", "1")]
    [InlineData("HostLink:WorkMode", "NotLinked", null)] // 古い値（2026-12-15 に名前を変えた）は、読み替えない
    [InlineData("HostLink:WorkMode", "Stage1", null)]
    [InlineData("HostLink:WorkMode", "stage2", null)]
    [InlineData("HostLink:ConsumableMode", null, "NotLinked")]
    public async Task 読めない値でもインテグレーテッドとして動かさずに起動を止めてわけを知らせる(string key, string? work, string? consumable)
    {
        var written = work is null or "Integrated" ? consumable! : work;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains(key, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"「{written}」", exception.Message, StringComparison.Ordinal);
        Assert.Contains("読めません", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error
            && entry.Message.Contains(key, StringComparison.Ordinal)
            && entry.Message.Contains($"「{written}」", StringComparison.Ordinal));
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any());
    }

    [Fact]
    public async Task ワークと消耗品のどちらも誤っていればどちらのわけも知らせる()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(Settings("Standard2", "auto"), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains("HostLink:WorkMode", exception.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ConsumableMode", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("HostLink:WorkMode", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("HostLink:ConsumableMode", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Integrated", "Integrated")]
    [InlineData("integrated", null)]
    public async Task インテグレーテッドなら起動する(string? work, string? consumable)
    {
        _system = await FlowHubSystem.StartAsync(Settings(work, consumable), TimeProvider.System, _loggerFactory, Token);

        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:", StringComparison.Ordinal));
    }

    // ---- 上位との通信の設定（報告を送る先の上位の URL、窓口を守るキー） ----

    private FlowHubSettings StandardSettings(string? hostUrl, string? apiKey, bool simulatedHost = false)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = "Standard";
        configuration["HostLink:HostUrl"] = hostUrl;
        configuration["HostLink:ApiKey"] = apiKey;
        configuration["HostLink:ReportRetryAfter"] = "00:00:00.200";
        if (simulatedHost)
        {
            configuration["Simulator:UseHost"] = "true";
        }

        return FlowHubSettings.Read(configuration, _directory);
    }

    [Theory]
    [InlineData(null, "secret-key", "HostLink:HostUrl がありません")]
    [InlineData("mes.example/flowhub", "secret-key", "HostLink:HostUrl の「mes.example/flowhub」は読めません")]
    [InlineData("http://mes.example/flowhub", null, "HostLink:ApiKey がありません")]
    [InlineData("http://mes.example/flowhub", " ", "HostLink:ApiKey がありません")]
    public async Task スタンダードを選んだのに上位のURLかキーがなければ何も始めずに起動を止めてわけを知らせる(string? hostUrl, string? apiKey, string problem)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(StandardSettings(hostUrl, apiKey), TimeProvider.System, _loggerFactory, Token));

        Assert.Contains(problem, exception.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(problem, StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("secret-key", StringComparison.Ordinal)); // キーは、ログに出さない
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any()); // 何も始めない（DB も開かない）
    }

    /// <summary>上位の代わりの、ローカルのサーバー（届いた報告の JSON を覚える。<see cref="Status"/> で、届かない上位の代わりもする）。</summary>
    private sealed class HostReceiver : IAsyncDisposable
    {
        private readonly Microsoft.AspNetCore.Builder.WebApplication _app;
        private readonly System.Collections.Concurrent.ConcurrentQueue<System.Text.Json.Nodes.JsonNode> _received = new();

        private HostReceiver(Microsoft.AspNetCore.Builder.WebApplication app) => _app = app;

        public string Url { get; private set; } = string.Empty;

        public int Status { get; set; } = 204;

        public IReadOnlyList<System.Text.Json.Nodes.JsonNode> Received => [.. _received];

        public static async Task<HostReceiver> StartAsync()
        {
            var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateSlimBuilder();
            Microsoft.AspNetCore.Hosting.HostingAbstractionsWebHostBuilderExtensions.UseUrls(builder.WebHost, "http://127.0.0.1:0");
            var app = builder.Build();
            var receiver = new HostReceiver(app);
            Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapPost(app, "/flowhub/reports", async (Microsoft.AspNetCore.Http.HttpRequest request, CancellationToken cancellationToken) =>
            {
                using var reader = new StreamReader(request.Body);
                var body = await reader.ReadToEndAsync(cancellationToken);
                if (receiver.Status is >= 200 and < 300)
                {
                    receiver._received.Enqueue(System.Text.Json.Nodes.JsonNode.Parse(body)!);
                }

                return Microsoft.AspNetCore.Http.Results.StatusCode(receiver.Status);
            });
            await app.StartAsync(CancellationToken.None);
            var address = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(app.Services)
                .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
            receiver.Url = address + "/flowhub/reports";
            return receiver;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private static FlowHub.Traffic.Contracts.AgvFaulted Faulted(string agv) =>
        new(FlowHub.BuildingBlocks.Contracts.EventMetadata.Start($"agv:{agv}", TimeProvider.System), new FlowHub.Traffic.Contracts.AgvSerialNumber(agv));

    [Fact]
    public async Task スタンダードで上位のURLとキーがあれば起動し報告を上位のURLへ連番つきのJSONで送る()
    {
        await using var receiver = await HostReceiver.StartAsync();
        _system = await FlowHubSystem.StartAsync(StandardSettings(receiver.Url, "secret-key"), TimeProvider.System, _loggerFactory, Token);

        // 交通整理の「異常になった」を、本物と同じ購読で受けて、警報として報告する
        await _system.Events.PublishAsync(Faulted("AG0001"), Token);
        await _system.AfterWorkAsync(Token);
        await _system.Events.PublishAsync(Faulted("AG0002"), Token);
        await _system.AfterWorkAsync(Token);

        Assert.True(await TestWait.EventuallyAsync(() => receiver.Received.Count >= 2), $"上位に届いた報告が {receiver.Received.Count} 件です。");
        Assert.Equal([1L, 2L], receiver.Received.Select(r => r["sequence"]!.GetValue<long>()));
        Assert.All(receiver.Received, r => Assert.Equal(("alarm", "agvError"), (r["type"]!.GetValue<string>(), r["alarm"]!.GetValue<string>())));
        Assert.Contains("AG0001", receiver.Received[0]["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkStatus("standard", "integrated", "connected"), _system.ReadHostLink().ToStatus());
    }

    [Fact]
    public async Task 上位へ報告が届かなければ切れていると画面で知らせ届いたら戻ったと知らせる()
    {
        await using var receiver = await HostReceiver.StartAsync();
        receiver.Status = 503;
        _system = await FlowHubSystem.StartAsync(StandardSettings(receiver.Url, "secret-key"), TimeProvider.System, _loggerFactory, Token);
        var system = _system;

        await system.Events.PublishAsync(Faulted("AG0001"), Token);
        await system.AfterWorkAsync(Token);

        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "disconnected"), "上位との通信が、切れているになりません。");
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title == "上位へ報告を送れません")));
        Assert.Contains("503", system.Notices.Recent.First(n => n.Title == "上位へ報告を送れません").Detail, StringComparison.Ordinal);

        receiver.Status = 204; // 上位が戻った。ためておいた報告を、同じ連番で送り直す
        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "connected"), "上位との通信が、戻りません。");
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title == "上位へ報告を送れるようになりました")));
        Assert.Equal([1L], receiver.Received.Select(r => r["sequence"]!.GetValue<long>()));
    }

    [Fact]
    public async Task 上位からの窓口はキーが合えば答え合わなければ401で断ってログと画面で知らせる()
    {
        _system = await FlowHubSystem.StartAsync(StandardSettings(null, "secret-key", simulatedHost: true), TimeProvider.System, _loggerFactory, Token);
        var client = await ServeAsync(_system);

        using var withKey = new HttpRequestMessage(HttpMethod.Get, new Uri("/host/status", UriKind.Relative));
        withKey.Headers.Add("X-FlowHub-Key", "secret-key");
        using var answered = await client.SendAsync(withKey, Token);
        using var wrongKey = new HttpRequestMessage(HttpMethod.Get, new Uri("/host/status", UriKind.Relative));
        wrongKey.Headers.Add("X-FlowHub-Key", "wrong-key");
        using var refused = await client.SendAsync(wrongKey, Token);
        using var noKey = await client.GetAsync(new Uri("/host/works/transports", UriKind.Relative), Token);

        Assert.Equal(System.Net.HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("""{"operation":"stopped"}""", await answered.Content.ReadAsStringAsync(Token));
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, noKey.StatusCode);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title == "上位システムからの頼みを、キーが合わないので断りました"); // 続けて届いても、画面のメッセージは1分に1回（ログには毎回。GatewayAlertsTests）
        Assert.DoesNotContain("wrong-key", notice.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("secret-key", StringComparison.Ordinal) || entry.Message.Contains("wrong-key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 仮の上位を使いキーがなければ上位からの窓口はすべて断る()
    {
        _system = await FlowHubSystem.StartAsync(StandardSettings(null, null, simulatedHost: true), TimeProvider.System, _loggerFactory, Token);
        var client = await ServeAsync(_system);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/host/status", UriKind.Relative));
        request.Headers.Add("X-FlowHub-Key", "");
        using var response = await client.SendAsync(request, Token);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task インテグレーテッドのときの上位からの窓口はキーが合っても連携していないと断る()
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:ApiKey"] = "secret-key";
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        var client = await ServeAsync(_system);

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/host/works/transports", UriKind.Relative)) { Content = new StringContent("{}") };
        request.Headers.Add("X-FlowHub-Key", "secret-key");
        using var response = await client.SendAsync(request, Token);

        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("""{"result":"refused","reason":"notLinked"}""", await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkStatus("integrated", "integrated", "notLinked"), _system.ReadHostLink().ToStatus());
    }

    [Fact]
    public async Task 画面は今のモードと上位との通信の様子をHTTPとSignalRで読める()
    {
        _system = await FlowHubSystem.StartAsync(StandardSettings(null, null, simulatedHost: true), TimeProvider.System, _loggerFactory, Token);
        var system = _system;
        var host = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        using var anonymous = new HttpClient();
        var client = await ServeSignedInScreenAsync(system);
        anonymous.BaseAddress = client.BaseAddress;

        using var notSignedIn = await anonymous.GetAsync(new Uri("/system/host-link", UriKind.Relative), Token);
        var status = await GetJsonAsync(client, "/system/host-link");
        var received = new SnapshotQueue<FlowHub.Api.Composition.Screens.HostLinkSnapshot>();
        await using var screen = await ConnectHostLinkAsync(client, received);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, notSignedIn.StatusCode); // ログインしていなければ読めない（運転状態と同じ）
        Assert.Equal("""{"workMode":"standard","consumableMode":"integrated","hostConnection":"connected","workHost":"none","stoppedBy":"none"}""", status.ToJsonString());
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(1, "standard", "integrated", "connected"), await received.NextAsync());

        // 仮の上位に届かなくすると、画面に「切れている」が届く。戻すと、「届いている」が届く
        host.Fail = true;
        await system.Events.PublishAsync(Faulted("AG0001"), Token);
        await system.AfterWorkAsync(Token);
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(2, "standard", "integrated", "disconnected"), await received.NextAsync());

        host.Fail = false;
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(3, "standard", "integrated", "connected"), await received.NextAsync());
    }

    /// <summary>画面のハブにつなぎ、上位システムとの連携の様子（<c>hostLink</c>）を受け取る。</summary>
    private async Task<Microsoft.AspNetCore.SignalR.Client.HubConnection> ConnectHostLinkAsync(HttpClient client, SnapshotQueue<FlowHub.Api.Composition.Screens.HostLinkSnapshot> received)
    {
        var connection = Microsoft.AspNetCore.SignalR.Client.HubConnectionBuilderHttpExtensions
            .WithUrl(new Microsoft.AspNetCore.SignalR.Client.HubConnectionBuilder(), new Uri(client.BaseAddress!, "/hubs/screen"), options => options.Cookies = _cookies)
            .Build();
        Microsoft.AspNetCore.SignalR.Client.HubConnectionExtensions.On<FlowHub.Api.Composition.Screens.HostLinkSnapshot>(connection, "hostLink", received.Add);
        await connection.StartAsync(Token);
        return connection;
    }
}
