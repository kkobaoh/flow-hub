using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 届ける元と返す先のステーションの選び方のテスト（docs/domain/consumables.md「ステーション」）。
/// </summary>
/// <remarks>
/// 装置 D1（受け渡しパネル D、スロット3つ）。ステーション S1（パネル P1）と S2（パネル P2）はグラインダーホイールを扱い、S3（パネル P3）はダイシングブレードだけを扱う。
/// 品種 A はグラインダーホイール（キャリア X に2個）。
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

    private static ToolPlanningFixture Setup()
    {
        var f = ToolPlanningFixture.Create(T0);
        var consumables = f.Consumables;
        var dispatching = f.Dispatching;
        consumables.RegisterDevice(new DeviceLayout(Device, DevicePanel, SlotsPerStocker: [3]));
        consumables.RegisterStation(new StationLayout(S1, P1, [ConsumableKind.GrinderWheel]));
        consumables.RegisterStation(new StationLayout(S2, P2, [ConsumableKind.GrinderWheel]));
        consumables.RegisterStation(new StationLayout(S3, P3, [ConsumableKind.DicingBlade]));
        consumables.RegisterProcessType(new ProcessTypeId("P"));
        consumables.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 5));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("P"), new PlateCarriage(new PlateTypeId("PL"))));
        consumables.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        consumables.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        dispatching.Distances[(P1, DevicePanel)] = 500;
        dispatching.Distances[(P2, DevicePanel)] = 200;
        dispatching.Distances[(DevicePanel, P1)] = 500;
        dispatching.Distances[(DevicePanel, P2)] = 200;
        dispatching.Distances[(DevicePanel, P3)] = 50;
        return f;
    }

    private static void At(ToolPlanningFixture f, string id, StationSerialNumber station) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(station));

    private static Task<StockerSettingResult> SetAsync(ToolPlanningFixture f, int count) =>
        f.Consumables.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = count }, None);

    /// <summary>取りやめずに残っている要求の、搬送元のパネルと荷（頼んだ順）。</summary>
    /// <summary>A を設定から外す（装置にある A は、設定にないので回収する）。</summary>
    private static Task<StockerSettingResult> DropAAsync(ToolPlanningFixture f) =>
        f.Consumables.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyB] = 0 }, None);

    private static (PanelId Source, string Cargo)[] Deliveries(ToolPlanningFixture f) =>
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
    public async Task 判断のあいだも画面は搬送の一覧をロックで待たずに読める()
    {
        // 判断は、配車の答えを待つあいだもロックを持つので、画面の読みは写しから返す（R17。もと #94）
        var f = Setup();
        At(f, "A-1", S1);
        await SetAsync(f, 1);
        await f.Planning.ReplanAsync(None);
        var id = Assert.Single(f.Dispatching.Orders).Id;
        IReadOnlyDictionary<TransportId, FlowHub.ToolPlanning.Contracts.TransportDescription>? seen = null;
        f.Dispatching.BeforeEstimate = async () => seen = await Task.Run(f.Planning.DescribeTransports, None).WaitAsync(TimeSpan.FromSeconds(5), None);
        At(f, "A-2", S2);
        await SetAsync(f, 2);

        await f.Planning.ReplanAsync(None);

        Assert.NotNull(seen);
        Assert.Equal([id], seen.Keys); // 判断の前の様子
        Assert.Equal(2, f.Planning.DescribeTransports().Count);
    }

    [Fact]
    public async Task 届ける元と返す先の距離はまとめて配車に頼む()
    {
        // 1件ずつ頼むと、そのたびに配車のロックを取るので、まとめて1回で頼む（R17。もと #94）
        var f = Setup();
        At(f, "A-1", S1);
        At(f, "A-2", S2);
        f.Consumables.RegisterConsumable(new ConsumableId("B-1"), VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        await SetAsync(f, 1); // B は設定にないので回収する。A は届ける

        await f.Planning.ReplanAsync(None);

        Assert.Equal(0, f.Dispatching.SingleDistanceRequests);
        Assert.Equal([2, 2], f.Dispatching.DistanceBatches); // 回収の返す先（S1・S2）と、届ける元（S1・S2）
        Assert.Equal([(DevicePanel, "B-1"), (P2, "A-2")], Deliveries(f));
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

    [Theory]
    [InlineData(false, "P2")]
    [InlineData(true, "P1")]
    public async Task 出したステーションでこれから積む搬送が2件あればほかへ返しもう積んで出ていれば出したステーションへ返す(bool loaded, string destination)
    {
        var f = Setup();
        At(f, "A-1", S1);
        await f.Consumables.EditManuallyAsync(new ConsumableId("A-1"), VarietyA, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)), new OperatorName("tester"), None);

        // ほかの2台の装置へ、S1 から1個ずつ届ける
        foreach (var number in new[] { 2, 3 })
        {
            var other = new DeviceSerialNumber($"D{number}");
            f.Consumables.RegisterDevice(new DeviceLayout(other, new PanelId($"D{number}"), SlotsPerStocker: [1]));
            f.Dispatching.Distances[(P1, new PanelId($"D{number}"))] = 500;
            At(f, $"A-{number}", S1);
            await f.Consumables.SetStockerSettingAsync(other, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        }

        await f.Planning.ReplanAsync(None);
        if (loaded)
        {
            f.Intercept.Override(nameof(IConsumablesStock.LocationOf), _ => new OnAgv(new TransportId(1)));
        }

        await DropAAsync(f); // D1 の A-1 は、設定にないので回収する
        await f.Planning.ReplanAsync(None);

        var recovery = Assert.Single(f.Dispatching.ActiveOrders, o => o.SourcePanel == DevicePanel);
        Assert.Equal(new PanelId(destination), recovery.DestinationPanel);
    }

    [Fact]
    public async Task 出したステーションがわからなければその種類を扱うステーションのうち装置から近いところへ返す()
    {
        var f = Setup();
        f.Consumables.RegisterConsumable(new ConsumableId("A-9"), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        await DropAAsync(f);

        await f.Planning.ReplanAsync(None);

        var recovery = Assert.Single(f.Dispatching.ActiveOrders);
        Assert.Equal((DevicePanel, P2), (recovery.SourcePanel, recovery.DestinationPanel)); // S3 は近いが、グラインダーホイールを扱わない
    }
}
