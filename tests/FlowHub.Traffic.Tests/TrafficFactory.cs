using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// テストで、交通整理の窓口を、本物の経路の計算（ルーティングと全台の経路の計画）で作る。
/// マップと、位置が決まった AGV を用意する小道具も持つ。
/// </summary>
internal static class TrafficFactory
{
    /// <summary>テストの AGV の速さ。どのテストも同じ値を使う。</summary>
    public static readonly AgvMotion Motion = new(500, 250, 90);

    /// <summary>時刻を気にしないテストの時計の、始めの時刻。</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly string[] CrossroadsPanels = ["N", "M", "S", "E", "W"];

    /// <summary>時刻を気にしないテストの時計（<see cref="Start"/> から始まり、手で進めるまで動かない）。</summary>
    public static FakeTimeProvider Clock() => new(Start);

    /// <param name="fleetPlanner">全台の経路の計画。省略したら本物。輪になる計画を返す代わりなどに差し替える。</param>
    public static TrafficService Create(
        IMapStore mapStore,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        ICommandNumberStore? commandNumbers = null,
        TrafficPlanningOptions? planning = null,
        IControlStatusStore? controlStatuses = null,
        IAgvAutoRegistrationStore? autoRegistrations = null,
        IPathPlanner? fleetPlanner = null,
        IAgvTravelStore? travels = null,
        IRoutePlanner? routePlanner = null) =>
        new(mapStore, publisher, timeProvider, routePlanner ?? new RoutePlanner(), fleetPlanner ?? new PrioritizedPlanner(timeProvider), commandNumbers, planning, controlStatuses, autoRegistrations, travels);

    /// <summary>パネルと接続から、公開したマップを作る。</summary>
    public static IMapEditor MapOf(IEnumerable<Panel> panels, IEnumerable<Connection> connections)
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(panels, connections).Snapshot!);
        return store;
    }

    /// <summary>
    /// 十字路。N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。どれも通常パネルで、接続は 800mm。
    /// </summary>
    public static IMapEditor Crossroads()
    {
        static PanelId P(string id) => new(id);
        return MapOf(
            CrossroadsPanels.Select(id => new Panel(P(id), PanelType.Normal, false)),
            [
                new Connection(P("N"), P("M"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(180), OneWay: false),
                new Connection(P("E"), P("M"), 800, new Heading(270), OneWay: false),
                new Connection(P("M"), P("W"), 800, new Heading(270), OneWay: false),
            ]);
    }

    /// <summary>
    /// 待機パネルのある通路。N →(180度) M →(180度) S で、M の東（90度）に待機パネル P。接続は 800mm。
    /// </summary>
    public static IMapEditor CorridorWithStandby()
    {
        static PanelId P(string id) => new(id);
        return MapOf(
            [
                new Panel(P("N"), PanelType.Normal, false),
                new Panel(P("M"), PanelType.Normal, false),
                new Panel(P("S"), PanelType.Normal, false),
                new Panel(P("P"), PanelType.Standby, false),
            ],
            [
                new Connection(P("N"), P("M"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("P"), 800, new Heading(90), OneWay: false),
            ]);
    }

    /// <summary>
    /// 特殊消耗品受け渡しパネルのある一本道。A →(90度) X →(90度) B で、X は特殊消耗品受け渡しパネル（キャリアを下ろす角度は 45度）。接続は 800mm。
    /// </summary>
    public static IMapEditor SpecialTransferLine()
    {
        static PanelId P(string id) => new(id);
        return MapOf(
            [
                new Panel(P("A"), PanelType.Normal, false),
                new Panel(P("X"), PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(45)) },
                new Panel(P("B"), PanelType.Normal, false),
            ],
            [
                new Connection(P("A"), P("X"), 800, new Heading(90), OneWay: false),
                new Connection(P("X"), P("B"), 800, new Heading(90), OneWay: false),
            ]);
    }

    /// <summary>
    /// 位置が決まった AGV を用意する：登録し、位置リセットを頼み、AGV がコマンドを取りに来て、位置リセットの完了を知らせるところまで。
    /// </summary>
    /// <param name="control">位置が決まったあとに切り替えるコントロールステータス。省略したら切り替えない（オートのまま）。</param>
    /// <exception cref="InvalidOperationException">位置リセットを受け付けなかったとき（ほかの AGV が予約しているパネルなど）。</exception>
    public static async Task ReadyAgvAsync(
        this TrafficService service, AgvSerialNumber agv, Pose pose, bool canTravelSpecialTransfer = false, ControlStatus? control = null)
    {
        service.RegisterAgv(agv, Motion, canTravelSpecialTransfer);
        if (!await service.ResetPositionAsync(agv, new KnownAgvPosition(new PanelId(pose.NodeId), new Heading(pose.Heading)), CancellationToken.None))
        {
            throw new InvalidOperationException($"{agv} を {pose} に位置リセットできません（テストの準備の誤り）。");
        }

        var reset = (await service.HandleCommandRequestAsync(agv, -1, CancellationToken.None)).OfType<PositionResetCommand>().Single();
        await service.HandlePositionResetCompletedAsync(agv, reset.Number, CancellationToken.None);
        if (control is { } status)
        {
            await service.ChangeControlStatusAsync(agv, status, PositionReset.None, CancellationToken.None);
        }
    }
}
