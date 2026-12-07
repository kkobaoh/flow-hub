using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 交通整理が全台の経路を計画し、パネルごとの通る順番を守らせるテスト。
/// </summary>
public class TrafficPlanningTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly MotionProfile Motion = new(500, 250, 90);
    private static readonly DateTimeOffset Early = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Late = Early.AddMinutes(10);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] CrossroadsPanels = ["N", "M", "S", "E", "W"];
    private static readonly string[] LongCrossroadsPanels = ["N2", "N", "M", "S", "E", "W"];

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Early;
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

    /// <summary>全台の経路の計画の頼みを残す。</summary>
    private sealed class RecordingPlanner : IPathPlanner
    {
        private readonly PrioritizedPlanner _inner = new(new FixedTimeProvider());

        public List<PlanningRequest> Requests { get; } = [];

        public PlanningResult Plan(PlanningRequest request)
        {
            Requests.Add(request);
            return _inner.Plan(request);
        }
    }

    /// <summary>頼みの、計画の順番の AGV の並び。</summary>
    private static string[] OrderOf(PlanningRequest request) => request.Agents.Select(agent => agent.Id).ToArray();

    /// <summary>
    /// 十字路。N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。
    /// </summary>
    private static IMapEditor Crossroads()
    {
        var store = InMemoryMap.Create();
        PanelId P(string id) => new(id);
        store.Publish(MapSnapshot.Create(
            CrossroadsPanels.Select(id => new Panel(P(id), PanelType.Normal, false)),
            [
                new Connection(P("N"), P("M"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(180), OneWay: false),
                new Connection(P("E"), P("M"), 800, new Heading(270), OneWay: false),
                new Connection(P("M"), P("W"), 800, new Heading(270), OneWay: false),
            ]).Snapshot!);
        return store;
    }

    /// <summary>
    /// 2台を登録し、位置リセットを済ませて待機中にする。AG0001 は N（180度）、AG0002 は E（270度）。
    /// </summary>
    private static async Task<(TrafficService Service, RecordingPublisher Events)> TwoAgvsAsync(IPathPlanner? planner = null)
    {
        var events = new RecordingPublisher();
        var service = planner is null
            ? TrafficFactory.Create(Crossroads(), events, new FixedTimeProvider())
            : TrafficFactory.Create(Crossroads(), events, new FixedTimeProvider(), fleetPlanner: planner);
        foreach (var (agv, pose) in new[] { (Agv1, new Pose("N", 180)), (Agv2, new Pose("E", 270)) })
        {
            service.RegisterAgv(agv, Motion);
            await service.ResetPositionAsync(agv, pose, None);
            await service.HandleCommandRequestAsync(agv, -1, None);
            await service.HandlePositionResetCompletedAsync(agv, 1, None);
        }

        events.Published.Clear();
        return (service, events);
    }

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv) =>
        (await service.HandleCommandRequestAsync(agv, 1, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 先のAGVが十字路を通り過ぎるまであとのAGVには区間を渡さず通り過ぎたら渡す()
    {
        var (service, _) = await TwoAgvsAsync();
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);

        var result = await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Late), "transport-2", None);
        var beforePassing = await MotionOf(service, Agv2);
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("M"), None);
        await service.HandleMoveCompletedAsync(Agv1, 2, MoveDirection.Forward, new PanelId("S"), None);
        var afterPassing = await MotionOf(service, Agv2);

        Assert.Equal(MoveResult.Started, result); // 計画どおりの順番待ちは、待っているとはしない
        Assert.Null(beforePassing);
        Assert.Equal(AgvWaiting.None, service.GetAgv(Agv2).Waiting); // 通り過ぎて区間を渡したので、もう待っていない
        Assert.Equal<TravelCommand>(
            [new ForwardCommand(800, new PanelId("M")), new ForwardCommand(800, new PanelId("W"))],
            afterPassing!.Steps);
    }

    [Fact]
    public async Task 動かす頼みは一台だけ足し必要時刻が早くても今の計画のあとに通し全台を立て直したら必要時刻の順にする()
    {
        // AG0002 は緊急停止中なので、計画はあっても区間を渡せない。そこへ、必要時刻の早い AG0001 の頼みが来る
        var planner = new RecordingPlanner();
        var (service, _) = await TwoAgvsAsync(planner);
        await service.EmergencyStopAsync(Agv2, None);
        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Late), "transport-2", None);
        planner.Requests.Clear();

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);
        var added = await MotionOf(service, Agv1);
        await service.MapPublishedAsync(None); // 全台を立て直す
        var replanned = await MotionOf(service, Agv1);

        Assert.Equal(MoveResult.Started, result);
        Assert.Equal(["AG0002", "AG0001"], OrderOf(planner.Requests[0])); // 足した AGV は一番あと
        Assert.Null(added); // AG0002 が先に十字路を通るので、AG0001 は待つ
        Assert.NotNull(replanned); // 立て直したら、必要時刻の早い AG0001 が先に十字路を通る
    }

    [Fact]
    public async Task まだ一度も全台の計画を立てていなければ全台を立てる()
    {
        var planner = new RecordingPlanner();
        var (service, _) = await TwoAgvsAsync(planner);
        planner.Requests.Clear();

        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);

        Assert.Equal(["AG0001", "AG0002"], OrderOf(Assert.Single(planner.Requests)));
    }

    [Fact]
    public async Task まだ動いているAGVの行き先を変えるときは全台を立て直す()
    {
        var planner = new RecordingPlanner();
        var (service, _) = await TwoAgvsAsync(planner);
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);
        await MotionOf(service, Agv1); // 区間を渡した（動いている）
        planner.Requests.Clear();

        await service.MoveAgvAsync(Agv1, new PanelId("M"), MoveDeadline.At(Early), "transport-1", None);

        Assert.Equal(["AG0001", "AG0002"], OrderOf(Assert.Single(planner.Requests))); // 全台：行き先のない AG0002 は最後
    }

    [Fact]
    public async Task 一台だけ足して塞がれていたら全台を立て直して試す()
    {
        // AG0002 が十字路の真ん中 M にいて、どかせない（行き先がない）
        var planner = new RecordingPlanner();
        var (service, _) = await TwoAgvsAsync(planner);
        await service.ResetPositionAsync(Agv2, new Pose("M", 270), None);
        await service.HandleCommandRequestAsync(Agv2, 1, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 2, None);
        await service.MapPublishedAsync(None); // 全台の計画を一度立てておく
        planner.Requests.Clear();

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);

        Assert.Equal(MoveResult.Waiting, result);
        Assert.Equal(2, planner.Requests.Count);
        Assert.Equal(["AG0002", "AG0001"], OrderOf(planner.Requests[0])); // 1台だけ足した
        Assert.Equal(["AG0001", "AG0002"], OrderOf(planner.Requests[1])); // 全台を立て直した
    }

    [Fact]
    public async Task 必要時刻が同じなら頼まれた順に通す()
    {
        var (service, _) = await TwoAgvsAsync();
        await service.EmergencyStopAsync(Agv1, None);
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None); // 先に頼まれた

        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Early), "transport-2", None);

        Assert.Null(await MotionOf(service, Agv2)); // AG0001 が先なので、AG0002 は待つ
    }

    [Fact]
    public async Task 順番待ちのあいだはどのAGVがどのパネルを通るのを待っているかをAGVの様子に載せる()
    {
        var (service, _) = await TwoAgvsAsync();
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);
        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Late), "transport-2", None);
        await MotionOf(service, Agv2);

        Assert.Equal(AgvWaiting.For(Agv1, new PanelId("M")), service.GetAgv(Agv2).Waiting);
        Assert.Equal(AgvWaiting.None, service.GetAgv(Agv1).Waiting);
    }

    [Fact]
    public async Task 塞がれて行けないあいだはAGVの様子に載せ空いて出発したら消す()
    {
        var (service, _) = await TwoAgvsAsync();
        await service.ResetPositionAsync(Agv2, new Pose("M", 270), None);
        await service.HandleCommandRequestAsync(Agv2, 1, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 2, None);

        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);
        var whileBlocked = service.GetAgv(Agv1).Waiting;
        await service.ResetPositionAsync(Agv2, new Pose("W", 270), None);
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 3, None);
        await MotionOf(service, Agv1);

        Assert.Equal(AgvWaiting.Blocked, whileBlocked);
        Assert.Equal(AgvWaiting.None, service.GetAgv(Agv1).Waiting);
    }

    [Fact]
    public async Task 動かせないAGVに塞がれていたら待ち位置リセットで空いたら計画を立て直して出発する()
    {
        // AG0002 が十字路の真ん中 M にいて、どかせない（行き先がない）
        var (service, _) = await TwoAgvsAsync();
        await service.ResetPositionAsync(Agv2, new Pose("M", 270), None);
        await service.HandleCommandRequestAsync(Agv2, 1, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 2, None);

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early), "transport-1", None);
        var whileBlocked = await MotionOf(service, Agv1);
        await service.ResetPositionAsync(Agv2, new Pose("W", 270), None);
        await service.HandleCommandRequestAsync(Agv2, 2, None);
        await service.HandlePositionResetCompletedAsync(Agv2, 3, None);
        var afterReset = await MotionOf(service, Agv1);

        Assert.Equal(MoveResult.Waiting, result);
        Assert.Null(whileBlocked);
        Assert.NotNull(afterReset);
    }

    [Fact]
    public async Task 必要時刻までの残り時間を計画に渡し入れ替えると遅れるなら順番を入れ替えない()
    {
        // N2 →(180度) N →(180度) M →(180度) S と、E →(270度) M →(270度) W。AG0001 は N2 から S へ、AG0002 は E から W へ。
        // AG0001 が先なら、AG0001 は 4.8秒で着く。入れ替えると 6.4秒になり、4.8秒の必要時刻に遅れるので、入れ替えない。
        // （残り時間が渡っていなければ、到着時刻の合計が小さい「AG0002 が先」に入れ替えてしまう）
        var store = InMemoryMap.Create();
        static PanelId P(string id) => new(id);
        store.Publish(MapSnapshot.Create(
            LongCrossroadsPanels.Select(id => new Panel(P(id), PanelType.Normal, false)),
            [
                new Connection(P("N2"), P("N"), 800, new Heading(180), OneWay: false),
                new Connection(P("N"), P("M"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(180), OneWay: false),
                new Connection(P("E"), P("M"), 800, new Heading(270), OneWay: false),
                new Connection(P("M"), P("W"), 800, new Heading(270), OneWay: false),
            ]).Snapshot!);
        var service = TrafficFactory.Create(store, new RecordingPublisher(), new FixedTimeProvider());
        foreach (var (agv, pose) in new[] { (Agv1, new Pose("N2", 180)), (Agv2, new Pose("E", 270)) })
        {
            service.RegisterAgv(agv, Motion);
            await service.ResetPositionAsync(agv, pose, None);
            await service.HandleCommandRequestAsync(agv, -1, None);
            await service.HandlePositionResetCompletedAsync(agv, 1, None);
        }

        await service.EmergencyStopAsync(Agv1, None); // 区間をまだ渡さないように止めておく
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Early.AddSeconds(4.8)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.At(Early.AddSeconds(100)), "transport-2", None);
        await service.MapPublishedAsync(None); // 全台を立て直す（1台だけ足したときは、改善しない）

        Assert.Null(await MotionOf(service, Agv2)); // AG0001 が先なので、AG0002 は十字路の手前で待つ
    }

    [Fact]
    public async Task マップの上に経路がなければ経路が見つからないとする()
    {
        var events = new RecordingPublisher();
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            [new Panel(new PanelId("A"), PanelType.Normal, false), new Panel(new PanelId("X"), PanelType.Normal, false)],
            []).Snapshot!);
        var service = TrafficFactory.Create(store, events, new FixedTimeProvider());
        service.RegisterAgv(Agv1, Motion);
        await service.ResetPositionAsync(Agv1, new Pose("A", 0), None);
        await service.HandleCommandRequestAsync(Agv1, -1, None);
        await service.HandlePositionResetCompletedAsync(Agv1, 1, None);

        var result = await service.MoveAgvAsync(Agv1, new PanelId("X"), MoveDeadline.None, "transport-1", None);

        Assert.Equal(MoveResult.NoRoute, result);
    }
}
