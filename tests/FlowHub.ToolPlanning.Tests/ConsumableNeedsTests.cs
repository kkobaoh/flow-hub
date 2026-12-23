using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>専用 AGV で運ぶ消耗品の、不足と回収の判断（<see cref="ConsumableNeeds"/>）のテスト。写した様子と距離だけを渡して確かめる。</summary>
public class ConsumableNeedsTests
{
    private static readonly DeviceSerialNumber D1 = new("D1");
    private static readonly DeviceSerialNumber D2 = new("D2");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly VarietyId Wheel = new("WHEEL");
    private static readonly CarrierLoad Load = new(ConsumableKind.GrinderWheel, new CarrierCarriage(new CarrierTypeId("C"), 4));
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static DevicePlanningView Device(DeviceSerialNumber id, int lacking = 0, int freeSlots = 5, bool jammed = false, params DeviceRecovery[] recoveries) =>
        new(
            id,
            new TransferEndpoint(new PanelId($"panel-{id}"), Endpoint.Device(id.Value)),
            new DeviceNeeds(new Dictionary<VarietyId, int> { [Wheel] = lacking }, recoveries, freeSlots) { StockerJammed = jammed },
            new Dictionary<VarietyId, DevicePriority>());

    private static DeviceRecovery Discarded(string id) => new(new ConsumableId(id), ConsumableVariety.Of(Wheel), ConsumableKind.GrinderWheel, RecoveryReason.Discard);

    /// <param name="stations">グラインダーホイールを扱うステーション。</param>
    /// <param name="origins">消耗品を出したステーション。</param>
    private static PlanningSnapshot Snapshot(IReadOnlyList<DevicePlanningView> devices, IReadOnlyList<StationSerialNumber> stations, params (string Consumable, StationSerialNumber Station)[] origins) =>
        new(
            devices,
            [.. stations.Select(s => new StationLayout(s, new PanelId($"panel-{s}"), [ConsumableKind.GrinderWheel]))],
            new Dictionary<ConsumableKind, ConsumableKindSettings> { [ConsumableKind.GrinderWheel] = new(ConsumableKind.GrinderWheel, new ProcessTypeId("GRINDER"), Load.Carriage) },
            new Dictionary<VarietyId, ConsumableKind> { [Wheel] = ConsumableKind.GrinderWheel },
            origins.ToDictionary(o => new ConsumableId(o.Consumable), o => o.Station));

    private static Trip Picking(DeviceSerialNumber device, params string[] cargo) =>
        new(TripKind.Delivery, device, S1, Load, [.. cargo.Select(id => new ConsumableId(id))], TransportPriority.Unranked, T0) { PickCounts = [new PickCount(Wheel, cargo.Length)] };

    // ---- 不足 ----

    [Fact]
    public void 不足から頼んでいる途中の往復のぶんを引き時刻は最初に見つけたものを保つ()
    {
        var clock = new NeedClock();
        var snapshot = Snapshot([Device(D1, lacking: 3), Device(D2, lacking: 1)], [S1]);

        var first = ConsumableNeeds.Shortages(snapshot, picking: [], clock, T0);
        var later = ConsumableNeeds.Shortages(snapshot, [Picking(D1, "A-1", "A-2"), Picking(D2, "A-3")], clock, T0.AddMinutes(5));

        Assert.Equal([(D1, 3), (D2, 1)], first.Select(s => (s.Device, s.Count)));
        var remaining = Assert.Single(later); // D2 のぶんは、もう手当てした
        Assert.Equal((D1, 1, T0), (remaining.Device, remaining.Count, remaining.Since));
    }

    [Fact]
    public void 装置の空きから頼んでいる途中の往復で届けるぶんを引く()
    {
        var free = ConsumableNeeds.FreeSlots(Snapshot([Device(D1, freeSlots: 5), Device(D2, freeSlots: 2)], [S1]), [Picking(D1, "A-1", "A-2")]);

        Assert.Equal((3, 2), (free[D1], free[D2]));
    }

    [Fact]
    public void 詰まっている装置だけを足りない品種と一緒に挙げる()
    {
        var jam = Assert.Single(ConsumableNeeds.StockerJams(Snapshot([Device(D1, lacking: 2, jammed: true), Device(D2, lacking: 1)], [S1])));

        Assert.Equal(D1, jam.Device);
        Assert.Equal([new LackingVariety(Wheel, 2)], jam.Lacking);
    }

    [Fact]
    public void 届ける元の距離はその種類を扱うステーションだけに聞き扱わないステーションは行けないとする()
    {
        var snapshot = Snapshot([Device(D1, lacking: 1)], [S1]);
        var shortage = Assert.Single(ConsumableNeeds.Shortages(snapshot, [], new NeedClock(), T0));

        var asked = Assert.Single(ConsumableNeeds.SupplyDistances([shortage], snapshot));

        Assert.Equal((new PanelId("panel-S1"), new PanelId("panel-D1")), (((DistanceFromPanel)asked.From).Panel, asked.To));
        Assert.Equal(1200, ConsumableNeeds.SupplyDistance(S1, shortage, snapshot, _ => 1200));
        Assert.Null(ConsumableNeeds.SupplyDistance(S2, shortage, snapshot, _ => 1200));
    }

    // ---- 回収 ----

    [Fact]
    public void 回収するものは行ける出したステーションへ返す()
    {
        var snapshot = Snapshot([Device(D1, recoveries: Discarded("U-1"))], [S1, S2], ("U-1", S2));

        var plan = ConsumableNeeds.Recoveries(snapshot, request => request.To == new PanelId("panel-S2") ? 9000 : 100, StationTraffic.None, new NeedClock(), T0);

        var recovery = Assert.Single(plan.Recoveries);
        Assert.Equal((D1, S2, T0), (recovery.Device, recovery.Station.Station, recovery.Since));
        Assert.Empty(plan.Unreachable);
        Assert.Empty(plan.NoStation);
    }

    [Fact]
    public void 出したステーションが混んでいたら混んでいない一番近いステーションへ返し同じ装置のぶんはまとめる()
    {
        var (d3, d4) = (new DeviceSerialNumber("D3"), new DeviceSerialNumber("D4"));
        StationSerialNumber[] stations = [S1, S2, new("S3")];
        // どれも S2 から出したもの。S3 が装置に一番近く、S1 が次に近い
        var snapshot = Snapshot(
            [Device(D1, recoveries: Discarded("U-1")), Device(D2, recoveries: [Discarded("U-2"), Discarded("U-3")]), Device(d3, recoveries: [Discarded("U-4"), Discarded("U-5")])],
            stations,
            ("U-1", S2), ("U-2", S2), ("U-3", S2), ("U-4", S2), ("U-5", S2));
        int? Distance(DistanceRequest request) => request.To.Value switch { "panel-S1" => 500, "panel-S2" => 900, _ => 100 };

        // ほかの装置のぶんが1件：D1 は S2 へ。そのあとは2件になるので、D2 と D3 は S3 へ（S3 は、まだ2件にならない）
        var plan = ConsumableNeeds.Recoveries(snapshot, Distance, new StationTraffic([(S2, d4)]), new NeedClock(), T0);

        Assert.Equal(["U-1 S2", "U-2 S3", "U-3 S3", "U-4 S3", "U-5 S3"], plan.Recoveries.Select(r => $"{r.Item.Consumable} {r.Station.Station}"));
        Assert.Contains("出したステーション S2 は混んでいる", plan.Recoveries[1].Station.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 返す先に行けないものと扱うステーションがないものは頼まずに分けて挙げる()
    {
        DevicePlanningView[] devices = [Device(D1, recoveries: Discarded("U-1"))];

        var unreachable = ConsumableNeeds.Recoveries(Snapshot(devices, [S1]), _ => null, StationTraffic.None, new NeedClock(), T0);
        var noStation = ConsumableNeeds.Recoveries(Snapshot(devices, []), _ => throw new InvalidOperationException("聞くステーションはない"), StationTraffic.None, new NeedClock(), T0);

        Assert.Equal((0, 1, 0), (unreachable.Recoveries.Count, unreachable.Unreachable.Count, unreachable.NoStation.Count));
        Assert.Equal((0, 0, 1), (noStation.Recoveries.Count, noStation.Unreachable.Count, noStation.NoStation.Count));
        Assert.Equal([new ConsumableId("U-1")], noStation.Needed);
    }

    [Fact]
    public void 回収の必要時刻は続いているあいだ保ち要らなくなったら忘れる()
    {
        var clock = new NeedClock();
        DateTimeOffset? SinceAt(DateTimeOffset now, params DeviceRecovery[] recoveries) =>
            ConsumableNeeds.Recoveries(Snapshot([Device(D1, recoveries: recoveries)], [S1]), _ => 100, StationTraffic.None, clock, now).Recoveries.SingleOrDefault()?.Since;

        Assert.Equal(T0, SinceAt(T0, Discarded("U-1")));
        Assert.Equal(T0, SinceAt(T0.AddMinutes(1), Discarded("U-1")));
        Assert.Null(SinceAt(T0.AddMinutes(2)));
        Assert.Equal(T0.AddMinutes(3), SinceAt(T0.AddMinutes(3), Discarded("U-1")));
    }

    [Fact]
    public void 回収の判断が聞く距離はどれも先に挙げた組に入っている()
    {
        var snapshot = Snapshot([Device(D1, recoveries: Discarded("U-1")), Device(D2, recoveries: Discarded("U-2"))], [S1, S2]);
        var prepared = ConsumableNeeds.ReturnDistances(snapshot).ToHashSet();

        ConsumableNeeds.Recoveries(snapshot, request =>
        {
            Assert.Contains(request, prepared);
            return 100;
        }, StationTraffic.None, new NeedClock(), T0);

        Assert.Equal(4, prepared.Count);
    }
}
