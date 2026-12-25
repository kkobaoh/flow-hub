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
    [InlineData("HostLink:ConsumableMode", null, "connected")]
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

    private FlowHubSettings StandardSettings(string? hostUrl, string? apiKey, bool simulatedHost = false, string workMode = "Standard")
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = workMode;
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

    private static FlowHub.Traffic.Contracts.AgvFaulted Faulted(string agv) =>
        new(FlowHub.BuildingBlocks.Contracts.EventMetadata.CreateRoot($"agv:{agv}", TimeProvider.System), new FlowHub.Traffic.Contracts.AgvSerialNumber(agv));

    [Fact]
    public async Task スタンダードで上位のURLとキーがあれば起動し報告を上位のURLへ連番つきのJSONで送る()
    {
        await using var receiver = await HostReceiver.StartAsync();
        _system = await FlowHubSystem.StartAsync(StandardSettings(receiver.Url, "secret-key"), TimeProvider.System, _loggerFactory, Token);

        // 交通整理の「異常になった」を、本物と同じ購読で受けて、警報として報告する
        await _system.Events.PublishAsync(Faulted("AG0001"), Token);
        await SettleAsync(_system);
        await _system.Events.PublishAsync(Faulted("AG0002"), Token);
        await SettleAsync(_system);

        Assert.True(await TestWait.EventuallyAsync(() => receiver.Reports.Count >= 3), $"上位に届いた報告が {receiver.Reports.Count} 件です。");
        Assert.Equal([1L, 2L, 3L], receiver.Reports.Select(r => r["sequence"]!.GetValue<long>()));
        Assert.Equal(("operation", "stopped"), (receiver.Reports[0]["type"]!.GetValue<string>(), receiver.Reports[0]["state"]!.GetValue<string>())); // 起動したときの停止
        Assert.All(receiver.Reports.Skip(1), r => Assert.Equal(("alarm", "agvError"), (r["type"]!.GetValue<string>(), r["alarm"]!.GetValue<string>())));
        Assert.Contains("AG0001", receiver.Reports[1]["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkStatus("standard", "integrated", "connected") { WorkLinked = true, SendsReports = true }, _system.ReadHostLink().ToStatus());
    }

    [Fact]
    public async Task 上位へ報告が届かなければ切れていると画面で知らせ届いたら戻ったと知らせる()
    {
        await using var receiver = await HostReceiver.StartAsync();
        receiver.Status = 503;
        _system = await FlowHubSystem.StartAsync(StandardSettings(receiver.Url, "secret-key"), TimeProvider.System, _loggerFactory, Token);
        var system = _system;

        await system.Events.PublishAsync(Faulted("AG0001"), Token);
        await SettleAsync(system);

        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "disconnected"), "上位との通信が、切れているになりません。");
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title.Japanese == "上位へ報告を送れません")));
        Assert.Contains("503", system.Notices.Recent.First(n => n.Title.Japanese == "上位へ報告を送れません").Detail.Japanese, StringComparison.Ordinal);

        receiver.Status = 204; // 上位が戻った。ためておいた報告を、同じ連番で送り直す
        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "connected"), "上位との通信が、戻りません。");
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title.Japanese == "上位へ報告を送れるようになりました")));
        Assert.Equal([1L, 2L], receiver.Reports.Select(r => r["sequence"]!.GetValue<long>())); // 起動したときの停止と、警報
    }

    [Theory]
    [InlineData("Standard")]
    [InlineData("Connected")]
    public async Task 上位が止まったまま起動すると確かめの間隔を待たずに切れているにして画面で知らせる(string workMode)
    {
        await using var receiver = await HostReceiver.StartAsync();
        receiver.Status = 503;
        _system = await FlowHubSystem.StartAsync(StandardSettings(receiver.Url, "secret-key", workMode: workMode), TimeProvider.System, _loggerFactory, Token);
        var system = _system;

        // 確かめの間隔（既定 30秒）より、ずっと短いあいだに、切れているになる（報告は、起動したときの停止のほかは、まだ何も足していない）
        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "disconnected"), "上位との通信が、切れているになりません。");
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title.Japanese == "上位へ報告を送れません")));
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
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "上位システムからの頼みを、キーが合わないので断りました"); // 続けて届いても、画面のメッセージは1分に1回（ログには毎回。GatewayAlertsTests）
        Assert.DoesNotContain("wrong-key", notice.Detail.Japanese, StringComparison.Ordinal);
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
        Assert.Equal("""{"workMode":"standard","consumableMode":"integrated","hostConnection":"connected","workHost":"none","stoppedBy":"none","workLinked":true,"consumableLinked":false,"workCellLinked":false,"sendsReports":true}""", status.ToJsonString());
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(1, "standard", "integrated", "connected") { WorkLinked = true, SendsReports = true }, await received.NextAsync());

        // 仮の上位に届かなくすると、画面に「切れている」が届く。戻すと、「届いている」が届く
        host.Fail = true;
        await system.Events.PublishAsync(Faulted("AG0001"), Token);
        await SettleAsync(system);
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(2, "standard", "integrated", "disconnected") { WorkLinked = true, SendsReports = true }, await received.NextAsync());

        host.Fail = false;
        Assert.Equal(new FlowHub.Api.Composition.Screens.HostLinkSnapshot(3, "standard", "integrated", "connected") { WorkLinked = true, SendsReports = true }, await received.NextAsync());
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
