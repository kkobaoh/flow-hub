using FlowHub.PathPlanning;
using System.Net;
using System.Text.Json.Nodes;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Gateway.Tests;

/// <summary>
/// AGV との通信の HTTP の窓口を、本物の交通整理につないで確かめるテスト（つながりを確かめる数件だけ。窓口だけの分岐は <see cref="AgvEndpointsTests"/>）。
/// </summary>
public sealed class AgvEndpointsWithTrafficTests : IAsyncDisposable
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly PanelId B = new("B");
    private static readonly PanelId T = new("T");
    private static readonly AgvMotion Motion = new(500, 250, 90);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly IMapEditor _map = InMemoryMap.Create();
    private readonly RecordingPublisher _events = new();
    private readonly RecordingRegistrations _registrations = new();
    private readonly TrafficService _service;
    private readonly RecordingAlerts _alerts = new();
    private AgvEndpointHost? _host;

    public AgvEndpointsWithTrafficTests()
    {
        // A →(0度) B →(0度) T（受け渡しパネル）
        _map.Publish(MapSnapshot.Create(
            [
                new Panel(new PanelId("A"), PanelType.Normal, false),
                new Panel(B, PanelType.Normal, false),
                new Panel(T, PanelType.Transfer, true),
            ],
            [
                new Connection(new PanelId("A"), B, 800, new Heading(0), OneWay: false),
                new Connection(B, T, 800, new Heading(0), OneWay: false),
            ]).Snapshot!);
        _service = new TrafficService(_map, _events, TimeProvider.System, new RoutePlanner(), new PrioritizedPlanner(TimeProvider.System), autoRegistrations: _registrations);
        _service.RegisterAgv(Agv, Motion);
    }

    private sealed class RecordingRegistrations : IAgvAutoRegistrationStore
    {
        public List<AgvSerialNumber> Added { get; } = [];

        public Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
        {
            Added.Add(id);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _service.Dispose();
    }

    /// <summary>
    /// サーバーを立てる。コマンドがないときに待つ時間は、テストのために短くする。
    /// </summary>
    private async Task<AgvEndpointHost> StartAsync(TimeSpan? commandWait = null, TimeProvider? timeProvider = null)
    {
        _host = await AgvEndpointHost.StartAsync(new AgvLink(_service), commandWait ?? TimeSpan.FromMilliseconds(50), timeProvider ?? TimeProvider.System, _alerts);
        return _host;
    }

    /// <summary>
    /// AGV を位置リセットして、待機中にする（番号 1 は位置リセット）。
    /// </summary>
    private async Task ReadyAtAsync(string panel, int heading)
    {
        await _service.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId(panel), new Heading(heading)), None);
        await new AgvLink(_service).TakeCommandsAsync(Agv, -1, None);
        await new AgvLink(_service).ReportAsync(Agv, new AgvPositionResetCompletedReport(1), None);
    }

    // ---- コマンドを取りに来る ----

    [Fact]
    public async Task 位置リセットのコマンドを番号とパネルと角度で返す()
    {
        var host = await StartAsync();
        await _service.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId("A"), new Heading(90)), None);

        var commands = await host.CommandsAsync(-1);

        AgvEndpointHost.AssertJson("""[{ "number": 1, "type": "positionReset", "panel": "A", "heading": 90 }]""", commands);
    }

    [Fact]
    public async Task 待っている間にコマンドができたらすぐに返す()
    {
        // 窓口の時計は進めない。返ってくるのは、交通整理が変化を知らせたときだけ
        var clock = new WaitingClock(DateTimeOffset.UnixEpoch);
        var host = await StartAsync(TimeSpan.FromSeconds(10), clock);
        await ReadyAtAsync("A", 0);

        var polling = host.CommandsAsync(1);
        await clock.WaitStartedAsync(TestContext.Current.CancellationToken);
        await _service.MoveAgvAsync(Agv, B, MoveDeadline.None, "test", None);
        var commands = await polling;

        AgvEndpointHost.AssertJson("""[{ "number": 2, "type": "motion", "steps": [{ "action": "forward", "distanceMm": 800, "panel": "B" }] }]""", commands);
        Assert.Equal(DateTimeOffset.UnixEpoch, clock.GetUtcNow());
    }

    [Fact]
    public async Task 登録されていないAGVの通知には404を返す()
    {
        var host = await StartAsync();

        using var notification = await host.NotifyAsync("""{ "type": "battery", "percent": 50 }""", agv: "AGV-X");

        Assert.Equal(HttpStatusCode.NotFound, notification.StatusCode);
        Assert.Empty(_events.Published.OfType<AgvAutoRegistered>());
    }

    [Fact]
    public async Task 未登録のAGVが初めてGETしてきたら種類を決めないまま登録し切り離しのAGVと同じに答える()
    {
        var host = await StartAsync();

        using var commands = await host.Client.GetAsync(new Uri("/agv/AGV-X/commands?lastReceived=-1", UriKind.Relative), None);
        using var again = await host.Client.GetAsync(new Uri("/agv/AGV-X/commands?lastReceived=-1", UriKind.Relative), None);
        using var position = await host.Client.GetAsync(new Uri("/agv/AGV-Y/position", UriKind.Relative), None);
        using var notification = await host.NotifyAsync("""{ "type": "battery", "percent": 50 }""", agv: "AGV-X");

        Assert.Equal(HttpStatusCode.OK, commands.StatusCode);
        Assert.Empty(JsonNode.Parse(await commands.Content.ReadAsStringAsync(None))!["commands"]!.AsArray());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, position.StatusCode); // 位置の GET でも登録する。位置はわからない
        Assert.Equal(HttpStatusCode.NoContent, notification.StatusCode); // 通知は受けて無視する
        Assert.Equal([new AgvSerialNumber("AGV-X"), new AgvSerialNumber("AGV-Y")], _events.Published.OfType<AgvAutoRegistered>().Select(e => e.Agv)); // 知らせるのは1回だけ
        Assert.Equal([new AgvSerialNumber("AGV-X"), new AgvSerialNumber("AGV-Y")], _registrations.Added);
    }

    // ---- 位置を取りに来る ----

    [Fact]
    public async Task 最後に把握していた位置を返す()
    {
        var host = await StartAsync();
        await ReadyAtAsync("B", 180);

        using var response = await host.PositionAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AgvEndpointHost.AssertJson("""{ "panel": "B", "heading": 180 }""", JsonNode.Parse(await response.Content.ReadAsStringAsync(None)));
    }

    // ---- 通知 ----

    [Fact]
    public async Task 動作の受信と前進の完了の通知を受けて位置を更新する()
    {
        var host = await StartAsync();
        await ReadyAtAsync("A", 0);
        await _service.MoveAgvAsync(Agv, B, MoveDeadline.None, "test", None);
        await host.CommandsAsync(1);

        using var received = await host.NotifyAsync("""{ "type": "motionReceived", "number": 2 }""");
        using var moved = await host.NotifyAsync("""{ "type": "moved", "number": 2, "direction": "forward", "panel": "B" }""");

        Assert.Equal(HttpStatusCode.NoContent, received.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        Assert.Equal(AgvPosition.At(new PanelId("B"), new Heading(0)), _service.GetAgv(Agv).Position);
    }
}
