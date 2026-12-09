using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 届ける元と返す先のステーションの選び方のテスト（docs/domain.md「ステーション」）。
/// </summary>
/// <remarks>
/// 装置 D1（受け渡しパネル D、スロット3つ）。ステーション S1（パネル P1）と S2（パネル P2）はピーラーを扱い、S3（パネル P3）はカッターだけを扱う。
/// 品種 A はピーラー（キャリア X に2個）。
/// </remarks>
public class ToolPlanningStationChoiceTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly PanelId DevicePanel = new("D");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly StationSerialNumber S3 = new("S3");
    private static readonly PanelId P1 = new("P1");
    private static readonly PanelId P2 = new("P2");
    private static readonly PanelId P3 = new("P3");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ToolPlanningService Planning, ConsumablesService Consumables, FakeDispatching Dispatching);

    private static Fixture Setup()
    {
        var time = new ManualTimeProvider(T0);
        var dispatching = new FakeDispatching();
        var stations = new NoStations();
        var consumables = new ConsumablesService(dispatching, new RecordingTransferDesk(), stations, new RecordingReplenishment(), new IgnoringPublisher(), time);
        stations.PickFrom(consumables);
        consumables.RegisterDevice(new DeviceLayout(Device, DevicePanel, SlotsPerStocker: [3]));
        consumables.RegisterStation(new StationLayout(S1, P1, [ConsumableKind.Peeler]));
        consumables.RegisterStation(new StationLayout(S2, P2, [ConsumableKind.Peeler]));
        consumables.RegisterStation(new StationLayout(S3, P3, [ConsumableKind.Cutter]));
        consumables.RegisterProcessType(new ProcessTypeId("P"));
        consumables.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 5));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, new ProcessTypeId("P"), new PlateCarriage(new PlateTypeId("PL"))));
        consumables.RegisterVariety(VarietyA, ConsumableKind.Peeler);
        consumables.RegisterVariety(VarietyB, ConsumableKind.Peeler);
        dispatching.Distances[(P1, DevicePanel)] = 500;
        dispatching.Distances[(P2, DevicePanel)] = 200;
        dispatching.Distances[(DevicePanel, P1)] = 500;
        dispatching.Distances[(DevicePanel, P2)] = 200;
        dispatching.Distances[(DevicePanel, P3)] = 50;
        return new Fixture(new ToolPlanningService(consumables, dispatching, new IgnoringPublisher(), time), consumables, dispatching);
    }

    private static void At(Fixture f, string id, StationSerialNumber station) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(station));

    private static Task<StockerSettingResult> SetAsync(Fixture f, int count) =>
        f.Consumables.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = count }, None);

    /// <summary>取りやめずに残っている要求の、搬送元のパネルと荷（頼んだ順）。</summary>
    /// <summary>A を設定から外す（装置にある A は、設定にないので回収する）。</summary>
    private static Task<StockerSettingResult> DropAAsync(Fixture f) =>
        f.Consumables.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyB] = 0 }, None);

    private static (PanelId Source, string Cargo)[] Deliveries(Fixture f) =>
        [.. f.Dispatching.ActiveOrders.Select(o => (o.SourcePanel, string.Join(",", o.CargoRefs)))];

    [Fact]
    public async Task 近い順なら必要なものがそろうステーションのうち装置に近いところから届ける()
    {
        var f = Setup();
        At(f, "A-1", S1);
        At(f, "A-2", S2);
        await SetAsync(f, 1);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(P2, "A-2")], Deliveries(f));
    }

    [Fact]
    public async Task 近いステーションにそろわなければそろう遠いステーションから届ける()
    {
        var f = Setup();
        At(f, "A-1", S1);
        At(f, "A-2", S1);
        At(f, "A-3", S2);
        await SetAsync(f, 2);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(P1, "A-1,A-2")], Deliveries(f));
    }

    [Fact]
    public async Task どこにもそろわなければ近い順に取りステーションごとに往復を分ける()
    {
        var f = Setup();
        At(f, "A-1", S1);
        At(f, "A-2", S2);
        await SetAsync(f, 2);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(P2, "A-2"), (P1, "A-1")], Deliveries(f));
    }

    [Fact]
    public async Task 古いものからなら一番古いものがあるステーションから届ける()
    {
        var f = Setup();
        At(f, "A-1", S1); // 先に入庫した
        At(f, "A-2", S2);
        await f.Consumables.SetStationSelectionAsync(StationSelectionRule.Oldest, None);
        await SetAsync(f, 1);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(P1, "A-1")], Deliveries(f));
    }

    [Fact]
    public async Task 行けないステーションからは届けない()
    {
        var f = Setup();
        f.Dispatching.Distances[(P2, DevicePanel)] = null;
        At(f, "A-1", S1);
        At(f, "A-2", S2);
        await SetAsync(f, 1);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(P1, "A-1")], Deliveries(f));
    }

    [Fact]
    public async Task 回収したものは出したステーションへ返す()
    {
        var f = Setup();
        At(f, "A-1", S1);
        // 人が S1 から装置のスロットへ持って行った（S1 を出たことを覚える）
        await f.Consumables.EditManuallyAsync(new ConsumableId("A-1"), VarietyA, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)), new OperatorName("tester"), None);
        await DropAAsync(f); // 設定にないので回収する

        await f.Planning.ReplanAsync(None);

        var recovery = Assert.Single(f.Dispatching.ActiveOrders);
        Assert.Equal((DevicePanel, P1), (recovery.SourcePanel, recovery.DestinationPanel)); // S2 のほうが近いが、出した S1 へ返す
    }

    [Fact]
    public async Task 出したステーションがわからなければその種類を扱うステーションのうち装置から近いところへ返す()
    {
        var f = Setup();
        f.Consumables.RegisterConsumable(new ConsumableId("A-9"), VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        await DropAAsync(f);

        await f.Planning.ReplanAsync(None);

        var recovery = Assert.Single(f.Dispatching.ActiveOrders);
        Assert.Equal((DevicePanel, P2), (recovery.SourcePanel, recovery.DestinationPanel)); // S3 は近いが、ピーラーを扱わない
    }
}
