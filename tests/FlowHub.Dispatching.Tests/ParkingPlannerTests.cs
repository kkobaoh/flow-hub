using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 停止にしたときに止める先の決め方と、割り当ての候補の決め方のテスト（docs/domain/dispatching.md「スタートから停止にしたとき」「配車」）。
/// </summary>
public class ParkingPlannerTests
{
    private static readonly ChargingPolicy Policy = new(20, 80);
    private static readonly IReadOnlySet<PanelId> Corridor = new HashSet<PanelId> { new("A"), new("B") };

    private static AgvDispatch Agv(string id, int? battery = null)
    {
        var agvSerialNumber = new AgvSerialNumber(id);
        var agv = new AgvDispatch(agvSerialNumber, new CarrierTypeId("CT"), Policy, new AgvCharging(agvSerialNumber, Policy));
        if (battery is { } percent)
        {
            agv.Charging.OnBatteryChanged(percent, new AgvSituation(false, false));
        }

        return agv;
    }

    /// <summary>充電残量が少なくなり、充電ポートへ向かっている AGV。</summary>
    private static AgvDispatch GoingToPort(string id, string port)
    {
        var agv = Agv(id, battery: 10);
        agv.Charging.GoTo(new PanelId(port));
        return agv;
    }

    private static AgvView View(AgvDispatch agv, string at, AgvState state = AgvState.Idle, ControlStatus control = ControlStatus.Auto, string? stopsAt = null, bool carrierRaised = true) =>
        new(agv.Id, AgvPosition.At(new PanelId(at), new Heading(0)), state, carrierRaised, CumulativeDistanceMm: 0, control)
        {
            StopsAt = AgvPosition.At(new PanelId(stopsAt ?? at), new Heading(0)),
        };

    private static PanelId[] Panels(params string[] ids) => [.. ids.Select(id => new PanelId(id))];

    // ---- 止める AGV ----

    [Fact]
    public void 通路で待機中か走行中のシステムが動かすAGVを待機パネルへ動かす()
    {
        var agv = Agv("AG0001");

        Assert.True(ParkingPlanner.ShouldPark(agv, View(agv, "A"), Corridor));
        Assert.True(ParkingPlanner.ShouldPark(agv, View(agv, "S", AgvState.Moving, stopsAt: "B"), Corridor)); // 止まれる最初の位置が通路
        Assert.True(ParkingPlanner.ShouldPark(agv, View(agv, "A", control: ControlStatus.AssignmentPaused), Corridor));
        Assert.False(ParkingPlanner.ShouldPark(agv, View(agv, "S"), Corridor)); // 通路にいない
        Assert.False(ParkingPlanner.ShouldPark(agv, View(agv, "A", control: ControlStatus.Manual), Corridor));
        Assert.False(ParkingPlanner.ShouldPark(agv, View(agv, "A", AgvState.EmergencyStopped), Corridor));
    }

    [Fact]
    public void 充電ポートへ向かっているAGVは動かさない()
    {
        var agv = GoingToPort("AG0001", "P");

        Assert.False(ParkingPlanner.ShouldPark(agv, View(agv, "A", AgvState.Moving), Corridor));
        Assert.False(ParkingPlanner.IsStoppedInCorridor(agv, View(agv, "A", AgvState.EmergencyStopped), Corridor));
    }

    [Fact]
    public void 通路で緊急停止中のAGVはその場を行き先にする()
    {
        var agv = Agv("AG0001");

        Assert.True(ParkingPlanner.IsStoppedInCorridor(agv, View(agv, "A", AgvState.EmergencyStopped), Corridor));
        Assert.False(ParkingPlanner.IsStoppedInCorridor(agv, View(agv, "A"), Corridor));
        Assert.False(ParkingPlanner.IsStoppedInCorridor(agv, View(agv, "S", AgvState.EmergencyStopped), Corridor));
    }

    [Fact]
    public void AGVがいるところと止まるところと向かっている充電ポートは空いていない()
    {
        var moving = Agv("AG0001");
        var charging = GoingToPort("AG0002", "P");

        var taken = ParkingPlanner.TakenBy([(moving, View(moving, "A", AgvState.Moving, stopsAt: "B")), (charging, View(charging, "C"))]);

        Assert.Equal(Panels("A", "B", "C", "P"), taken.OrderBy(p => p.Value, StringComparer.Ordinal));
    }

    // ---- 止める先 ----

    [Fact]
    public void 空いていて行ける候補のうち一番近いものを選び同じならIDの順()
    {
        var costs = new Dictionary<string, TimeSpan?> { ["S1"] = TimeSpan.FromSeconds(9), ["S2"] = TimeSpan.FromSeconds(5), ["S3"] = TimeSpan.FromSeconds(5), ["S4"] = null, ["S5"] = TimeSpan.FromSeconds(1) };

        var nearest = ParkingPlanner.Nearest(Panels("S1", "S3", "S2", "S4", "S5"), panel => panel.Value != "S5", panel => costs[panel.Value]);

        Assert.Equal((new PanelId("S2"), TimeSpan.FromSeconds(5)), nearest); // S5 は空いていない、S4 は行けない
        Assert.Null(ParkingPlanner.Nearest(Panels("S4"), _ => true, panel => costs[panel.Value]));
    }

    [Fact]
    public void 充電ピンのある待機パネルと待機パネルと受け渡しパネルの順に選ぶ()
    {
        var spots = new ParkingSpots(Panels("P1"), Panels("S1"), Panels("T1"));
        var near = new Dictionary<string, TimeSpan?> { ["P1"] = TimeSpan.FromSeconds(60), ["S1"] = TimeSpan.FromSeconds(1), ["T1"] = TimeSpan.FromSeconds(2) };
        TimeSpan? Cost(PanelId panel) => near[panel.Value];

        Assert.Equal(new PanelId("P1"), ParkingPlanner.Choose(spots, _ => true, Cost)); // 遠くても、充電ピンのある待機パネルが先
        Assert.Equal(new PanelId("S1"), ParkingPlanner.Choose(spots, panel => panel.Value != "P1", Cost));
        Assert.Equal(new PanelId("T1"), ParkingPlanner.Choose(spots, panel => panel.Value == "T1", Cost));
        Assert.Null(ParkingPlanner.Choose(spots, _ => false, Cost));
        Assert.Equal(Panels("P1", "S1", "T1"), spots.All);
    }

    [Fact]
    public void 取り合うときは充電残量が少ないAGVから決めわからなければ最後で同じなら候補に近いAGVから()
    {
        var low = Agv("AG0003", battery: 30);
        var high = Agv("AG0001", battery: 90);
        var unknown = Agv("AG0002");
        var far = Agv("AG0004", battery: 90);
        var costs = new Dictionary<string, TimeSpan?> { ["AG0001"] = TimeSpan.FromSeconds(5), ["AG0002"] = TimeSpan.FromSeconds(1), ["AG0003"] = null, ["AG0004"] = TimeSpan.FromSeconds(9) };

        var ordered = ParkingPlanner.Order([unknown, far, high, low], id => costs[id.Value]);

        Assert.Equal(["AG0003", "AG0001", "AG0004", "AG0002"], ordered.Select(id => id.Value));
    }

    // ---- 割り当ての候補 ----

    [Fact]
    public void 割り当ての候補は待機中でオートでキャリアを上げていて搬送も充電もないAGVだけを空いているとする()
    {
        var agv = Agv("AG0001", battery: 90);

        Assert.True(agv.CandidateFrom(View(agv, "A"))!.IsIdle);
        Assert.False(agv.CandidateFrom(View(agv, "A", AgvState.Moving))!.IsIdle);
        Assert.False(agv.CandidateFrom(View(agv, "A", control: ControlStatus.AssignmentPaused))!.IsIdle);
        Assert.False(agv.CandidateFrom(View(agv, "A", carrierRaised: false))!.IsIdle);
        Assert.False(GoingToPort("AG0002", "P").CandidateFrom(View(agv, "A"))!.IsIdle);
        Assert.False(Agv("AG0003").CandidateFrom(View(agv, "A"))!.IsIdle); // 充電残量の通知がまだなければ、割り当てない
    }

    [Fact]
    public void 位置がわからないAGVは候補にせず積んだまま止まっていることは候補に伝える()
    {
        var agv = Agv("AG0001", battery: 55);
        agv.FinishTransport(stillLoaded: true);
        var lost = new AgvView(agv.Id, AgvPosition.Unknown, AgvState.Idle, CarrierRaised: true, CumulativeDistanceMm: 0);

        Assert.Null(agv.CandidateFrom(lost));
        var candidate = agv.CandidateFrom(View(agv, "A"))!;
        Assert.True(candidate.Loaded);
        Assert.Equal(55, candidate.BatteryPercent);
    }
}
