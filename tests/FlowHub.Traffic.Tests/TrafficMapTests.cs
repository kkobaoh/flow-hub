using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 交通整理が使うマップの写し（マップの版ごとに1回だけ作って持つもの）のテスト。
/// </summary>
public class TrafficMapTests
{
    private static readonly RoutePlanner Planner = new();

    /// <summary>グラフの上で、A から goal へ行けるか（グラフにないノードなら、行けない）。</summary>
    private static bool Reaches(RouteGraph graph, string goal) =>
        Planner.Plan(new RouteRequest(graph, new Pose("A", 0), goal, GoalHeading.Any, new MotionProfile(500, 250, 90))).Found;

    private static MapSnapshot Corridor(string extra) => MapSnapshot.Create(
        [new Panel(new PanelId("A"), PanelType.Normal, false), new Panel(new PanelId(extra), PanelType.SpecialTransfer, false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(45)) }],
        [new Connection(new PanelId("A"), new PanelId(extra), 800, new Heading(0), OneWay: false)]).Snapshot!;

    [Fact]
    public void 経路のグラフはマップの版と特殊消耗品受け渡しパネルを走れるかごとに1回だけ作る()
    {
        var store = TrafficFactory.MapOf(Corridor("B").Panels, Corridor("B").Connections);
        var map = new TrafficMap(store);

        var special = map.RouteGraphFor(canTravelSpecialTransfer: true);
        var normal = map.RouteGraphFor(canTravelSpecialTransfer: false);

        Assert.Same(special, map.RouteGraphFor(canTravelSpecialTransfer: true));
        Assert.Same(normal, map.RouteGraphFor(canTravelSpecialTransfer: false));
        Assert.NotSame(special, normal);
        Assert.True(Reaches(special, "B"));
        Assert.False(Reaches(normal, "B")); // 走れない AGV のグラフには、特殊消耗品受け渡しパネルを入れない
    }

    [Fact]
    public async Task 新しいマップの版を公開したら経路のグラフを作り直す()
    {
        var store = TrafficFactory.MapOf(Corridor("B").Panels, Corridor("B").Connections);
        var map = new TrafficMap(store);
        var before = map.RouteGraphFor(canTravelSpecialTransfer: true);

        await store.PublishAsync(Corridor("C"), TestContext.Current.CancellationToken);

        var after = map.RouteGraphFor(canTravelSpecialTransfer: true);
        Assert.NotSame(before, after);
        Assert.True(Reaches(after, "C"));
        Assert.False(Reaches(after, "B"));
    }

    [Fact]
    public async Task 計画用のマップと特殊消耗品受け渡しパネルの一覧はマップの版ごとに1回だけ作る()
    {
        var store = TrafficFactory.MapOf(Corridor("B").Panels, Corridor("B").Connections);
        var map = new TrafficMap(store);

        var planning = map.PlanningMap();
        var headings = map.SpecialPanelHeadings();
        var special = map.SpecialTransferPanels();

        Assert.Same(planning, map.PlanningMap());
        Assert.Same(headings, map.SpecialPanelHeadings());
        Assert.Same(special, map.SpecialTransferPanels());
        Assert.Equal(["A", "B"], planning.Nodes.Select(n => n.Id).Order(StringComparer.Ordinal));
        Assert.Equal(45, headings["B"]);
        Assert.Equal(["B"], special);

        await store.PublishAsync(Corridor("C"), TestContext.Current.CancellationToken);

        Assert.NotSame(planning, map.PlanningMap());
        Assert.Equal(["A", "C"], map.PlanningMap().Nodes.Select(n => n.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["C"], map.SpecialTransferPanels());
        Assert.Equal(45, map.SpecialPanelHeadings()["C"]);
    }
}
