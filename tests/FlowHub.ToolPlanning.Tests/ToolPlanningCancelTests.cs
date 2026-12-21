using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 割り当てたあとの搬送の取りやめ（取りやめの知らせを受けたときと、まるごと要らなくなった要求を取りやめること）のテスト。
/// </summary>
public class ToolPlanningCancelTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly CarrierTypeId Carrier = new("X");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly VarietyId VarietyZ = new("Z");
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly TransportId Held = new(900);
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// 装置 D1（ストッカー1つ、スロット3つ）と、ステーション S1。品種 A、B、Z は加工の種類 P（キャリアに2つ入る）。
    /// </summary>
    private static ToolPlanningFixture Setup(IEventPublisher? publisher = null)
    {
        var f = ToolPlanningFixture.Create(T0, consumablesPublisher: publisher);
        var consumables = f.Consumables;
        consumables.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        consumables.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        consumables.RegisterProcessType(Process);
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(Carrier, 2)));
        consumables.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        consumables.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        consumables.RegisterVariety(VarietyZ, ConsumableKind.GrinderWheel);
        return f;
    }

    private static void AtStation(ToolPlanningFixture f, string id, VarietyId variety) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));

    private static void Carried(ToolPlanningFixture f, string id, VarietyId variety, ConsumableCondition condition = ConsumableCondition.New) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.GrinderWheel, condition, new OnAgv(Held));

    private static Task<StockerSettingResult> SetAsync(ToolPlanningFixture f, params (VarietyId Variety, int Count)[] counts) =>
        f.Consumables.SetStockerSettingAsync(Device, counts.ToDictionary(c => c.Variety, c => c.Count), None);

    private static Task CanceledAsync(ToolPlanningFixture f, TransportId transport, bool loaded) =>
        f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), transport, ConsumablesService.Requester, Agv, loaded), None);

    private static string[] CargoOf(AgvTransportOrder order) => order.CargoRefs.ToArray();

    // ---- 頼んだ搬送の中身（画面の搬送の一覧に出す） ----

    [Fact]
    public async Task AGVから装置へ届ける搬送の中身を出す()
    {
        var f = Setup();
        await SetAsync(f, (VarietyA, 1));
        Carried(f, "A-1", VarietyA);

        await CanceledAsync(f, Held, loaded: true);
        var deliver = Assert.Single(f.Dispatching.FromAgvOrders).Id;

        Assert.Equal(new TransportDescription(TransportPurpose.DeliveryFromAgv, TransportMethod.OneTimeKanban, [new CargoCount(ConsumableVariety.Of(VarietyA), 1)], [new ConsumableId("A-1")]), f.Planning.DescribeTransports()[deliver]);
    }

    [Fact]
    public async Task AGVからステーションへ返す搬送の中身を出す()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);
        Carried(f, "B-1", VarietyB);
        Carried(f, "A-2", VarietyA);

        await CanceledAsync(f, Held, loaded: true); // どの装置でも要らないので返す
        var back = Assert.Single(f.Dispatching.FromAgvOrders).Id;

        Assert.Equal(new TransportDescription(TransportPurpose.ReturnFromAgv, TransportMethod.OneTimeKanban, [new CargoCount(ConsumableVariety.Of(VarietyA), 2), new CargoCount(ConsumableVariety.Of(VarietyB), 1)], [new ConsumableId("A-1"), new ConsumableId("A-2"), new ConsumableId("B-1")]), f.Planning.DescribeTransports()[back]);
    }

    // ---- 取りやめの知らせ ----

    // ---- 割り当て前の取りやめの知らせ（画面で取りやめた、など。この窓口が頼んだ取りやめではない） ----

    private static Task CanceledBeforeAssignmentAsync(ToolPlanningFixture f, TransportId transport, string requester = ConsumablesService.Requester) =>
        f.Planning.OnTransportCanceledBeforeAssignmentAsync(new TransportCanceledBeforeAssignment(EventMetadata.CreateRoot("test", f.Time), transport, requester), None);

    [Fact]
    public async Task 割り当て前に取りやめたと知らされたら頼んだ搬送の覚えを消し予約を解いて要求を出し直す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        var first = Assert.Single(f.Dispatching.Orders).Id; // まだ割り当てていない

        await CanceledBeforeAssignmentAsync(f, first);

        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Equal(["A-1"], f.Dispatching.Orders[^1].Order.CargoRefs); // 予約を解いたので、また届けられる
        Assert.Equal([f.Dispatching.Orders[^1].Id], f.Planning.DescribeTransports().Keys); // 取りやめた搬送は、もう覚えていない
        Assert.Equal(0, f.Dispatching.CancelCalls); // 配車が取りやめたあとなので、配車へは取りやめを頼まない
    }

    [Fact]
    public async Task 割り当て前の取りやめの知らせはほかの要求元のものと覚えていない搬送のものと2回目を扱わない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        var first = Assert.Single(f.Dispatching.Orders).Id;

        await CanceledBeforeAssignmentAsync(f, first, requester: "work"); // ほかの要求元（搬送の番号は、たまたま同じ）
        await CanceledBeforeAssignmentAsync(f, new TransportId(999)); // この窓口が取りやめを頼んで、もう覚えを消した搬送など
        Assert.Single(f.Dispatching.Orders);
        Assert.Equal([first], f.Planning.DescribeTransports().Keys);

        await CanceledBeforeAssignmentAsync(f, first);
        await CanceledBeforeAssignmentAsync(f, first); // 同じ知らせが、もう一度届いた
        Assert.Equal(2, f.Dispatching.Orders.Count); // 出し直すのは1回だけ
    }

    [Fact]
    public async Task 何も積まずに取りやめたら予約を解いて要求を出し直す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var first = Assert.Single(f.Dispatching.Orders).Id;

        await CanceledAsync(f, first, loaded: false);

        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Equal(["A-1"], f.Dispatching.Orders[^1].Order.CargoRefs); // 予約を解いたので、また届けられる
    }

    [Fact]
    public async Task 受け渡しの途中で中断して取りやめたら消耗品の管理より先に知らせを受けても所在不明にして頼み直さない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var first = Assert.Single(f.Dispatching.Orders).Id;
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), first, ConsumablesService.Requester, ["A-1"], Endpoint.Station("S1"), TransferSide.Load), None);
        await bus.FlushAsync(None);

        // 搬送計画が先に受ける（消耗品の管理の購読は、まだ届いていない）
        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), first, ConsumablesService.Requester, Agv, Loaded: false, CargoLost: true), None);

        Assert.Single(f.Dispatching.Orders); // システムからは、また届けに行かない
        Assert.Equal(new LostLocation(), f.Consumables.GetConsumable(new ConsumableId("A-1")).Location);
    }

    [Fact]
    public async Task ほかの要求元の取りやめは扱わない()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("test", f.Time), Held, "work", Agv, Loaded: true), None);

        Assert.Empty(f.Dispatching.FromAgvOrders);
    }

    [Fact]
    public async Task 積んだまま取りやめたものが装置で必要ならAGVからその装置へ届ける()
    {
        var f = Setup();
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None); // 不足を見つけた時刻は T0
        f.Time.SetUtcNow(T0.AddMinutes(5));
        Carried(f, "A-1", VarietyA);

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal((Held, new PanelId("D"), Endpoint.Device("D1"), T0, false), (order.LoadedBy, order.DestinationPanel, order.DestinationEndpoint, order.NeededBy, order.CargoRemains));
        Assert.Equal(["A-1"], CargoOf(order));
    }

    [Fact]
    public async Task 積んだまま止まったAGVがどこで止まるかわからないと配車に断られたら届ける予約を戻しわけを知らせて待つ()
    {
        var events = new RecordingEvents();
        var f = Setup(events);
        await SetAsync(f, (VarietyA, 1));
        Carried(f, "A-1", VarietyA);
        f.Dispatching.RefuseFromAgvRequests = true;

        await CanceledAsync(f, Held, loaded: true);

        Assert.Empty(f.Dispatching.ActiveFromAgvOrders);
        var waiting = Assert.Single(events.Published.OfType<ConsumableTransportWaiting>());
        Assert.Equal([new ConsumableId("A-1")], waiting.Consumables);
        Assert.Equal(TransportWaitReason.HoldingAgvStopUnknown, waiting.Reason);

        f.Dispatching.RefuseFromAgvRequests = false; // どこで止まるかわかった。予約を戻してあるので、また頼める
        await f.Planning.ReplanAsync(None);
        Assert.Equal(["A-1"], CargoOf(Assert.Single(f.Dispatching.ActiveFromAgvOrders)));
    }

    [Fact]
    public async Task AGVが持っているものをステーションの在庫より先に使う()
    {
        var f = Setup();
        AtStation(f, "A-2", VarietyA);
        Carried(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));

        await CanceledAsync(f, Held, loaded: true);

        Assert.Equal(["A-1"], CargoOf(Assert.Single(f.Dispatching.ActiveFromAgvOrders)));
        Assert.Empty(f.Dispatching.ActiveOrders); // ステーションからは届けない
    }

    [Fact]
    public async Task 一部だけ必要なら必要なものだけを届けて積んだままと伝える()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);
        Carried(f, "B-1", VarietyB);
        await SetAsync(f, (VarietyA, 1));

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal(["A-1"], CargoOf(order));
        Assert.True(order.CargoRemains);
    }

    [Fact]
    public async Task 複数の装置で必要なら不足の必要時刻が一番早い装置にだけ届ける()
    {
        var f = Setup();
        var device2 = new DeviceSerialNumber("D2");
        f.Consumables.RegisterDevice(new DeviceLayout(device2, new PanelId("D2"), SlotsPerStocker: [3]));
        await f.Consumables.SetStockerSettingAsync(device2, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        await f.Planning.ReplanAsync(None); // D2 の不足は T0
        f.Time.SetUtcNow(T0.AddMinutes(5));
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None); // D1 の不足は 5分後
        Carried(f, "A-1", VarietyA);
        Carried(f, "A-2", VarietyA);

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal(new PanelId("D2"), order.DestinationPanel);
        Assert.Equal(["A-1"], CargoOf(order));
        Assert.True(order.CargoRemains);
    }

    [Fact]
    public async Task 積んだままのものを返すステーションへ行けなければ積んだまま待ち待っていることを1回知らせる()
    {
        var publisher = new RecordingEvents();
        var f = Setup(publisher);
        Carried(f, "A-1", VarietyA);
        var here = new PanelId("X");
        f.Dispatching.AgvPanels[Held] = here;
        f.Dispatching.Distances[(here, new PanelId("S"))] = null;

        await CanceledAsync(f, Held, loaded: true);
        await f.Planning.ReplanAsync(None); // 2回判断しても、知らせるのは1回

        Assert.Empty(f.Dispatching.FromAgvOrders);
        var waiting = Assert.Single(publisher.Published.OfType<ConsumableTransportWaiting>());
        Assert.Equal(TransportWaitReason.ReturnStationUnreachable, waiting.Reason);
        Assert.Equal([new ConsumableId("A-1")], waiting.Consumables);

        // 行けるようになったら、次の判断で返す
        f.Dispatching.Distances[(here, new PanelId("S"))] = 300;
        await f.Planning.ReplanAsync(None);
        Assert.Equal(Endpoint.Station("S1"), Assert.Single(f.Dispatching.FromAgvOrders).Order.DestinationEndpoint);
    }

    [Fact]
    public async Task どの装置でも要らなければすぐにステーションへ返す()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);
        Carried(f, "Z-1", VarietyZ, ConsumableCondition.Used); // 回収の途中で取りやめた中古品
        f.Time.SetUtcNow(T0.AddMinutes(3));

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal((new PanelId("S"), Endpoint.Station("S1"), T0.AddMinutes(3), false), (order.DestinationPanel, order.DestinationEndpoint, order.NeededBy, order.CargoRemains));
        Assert.Equal(["A-1", "Z-1"], CargoOf(order));
    }

    [Fact]
    public async Task キャリアの種類を決めていない種類のものを積んだままでもそのAGVで返す先を決める()
    {
        // ダイシングブレードはプレートで運ぶ種類で、キャリアの種類の設定がない。前は「運ぶキャリアがわからない」として、積んだまま待っていた。
        // 運ぶのは積んでいる AGV なので、キャリアの種類を推し量らずに、返す先を決める（docs/domain/dispatching.md「搬送の流れ」の、返すステーション）
        var f = Setup();
        var dicingBladeStation = new StationSerialNumber("S2");
        var plate = new PlateTypeId("PL");
        f.Consumables.RegisterStation(new StationLayout(dicingBladeStation, new PanelId("S2"), [ConsumableKind.DicingBlade]));
        f.Consumables.RegisterPlateType(new PlateTypeSettings(plate, 5));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(plate)));
        f.Consumables.RegisterVariety(new VarietyId("CT"), ConsumableKind.DicingBlade);
        f.Consumables.RegisterConsumable(new ConsumableId("DB-1"), new VarietyId("CT"), ConsumableKind.DicingBlade, ConsumableCondition.New, new OnAgv(Held));

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal((new PanelId("S2"), Endpoint.Station("S2")), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(["DB-1"], CargoOf(order));
    }

    /// <summary>
    /// ダイシングブレードとプリカットボードを積んだまま止まった AGV。S2 はダイシングブレードだけ、S3 はダイシングブレードとプリカットボードを扱う。AGV からは S2 が S3 より近い。
    /// </summary>
    private static ToolPlanningFixture SetupMixedCarried(IEventPublisher? publisher = null, bool bothHandled = true)
    {
        var f = Setup(publisher);
        var plate = new PlateTypeId("PL");
        f.Consumables.RegisterStation(new StationLayout(new StationSerialNumber("S2"), new PanelId("S2"), [ConsumableKind.DicingBlade]));
        f.Consumables.RegisterStation(new StationLayout(new StationSerialNumber("S3"), new PanelId("S3"), bothHandled ? [ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard] : [ConsumableKind.PrecutBoard]));
        f.Consumables.RegisterPlateType(new PlateTypeSettings(plate, 5));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(plate)));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.PrecutBoard, Process, new PlateCarriage(plate)));
        f.Consumables.RegisterVariety(new VarietyId("CT"), ConsumableKind.DicingBlade);
        f.Consumables.RegisterVariety(new VarietyId("GS"), ConsumableKind.PrecutBoard);
        f.Consumables.RegisterConsumable(new ConsumableId("DB-1"), new VarietyId("CT"), ConsumableKind.DicingBlade, ConsumableCondition.New, new OnAgv(Held));
        f.Consumables.RegisterConsumable(new ConsumableId("PB-1"), new VarietyId("GS"), ConsumableKind.PrecutBoard, ConsumableCondition.New, new OnAgv(Held));
        var here = new PanelId("X");
        f.Dispatching.AgvPanels[Held] = here;
        f.Dispatching.Distances[(here, new PanelId("S2"))] = 100;
        f.Dispatching.Distances[(here, new PanelId("S3"))] = 900;
        return f;
    }

    [Fact]
    public async Task 積んだままのものは積んでいる種類をすべて扱うステーションへ返す()
    {
        // 前は、種類のわかる最初のもの（ダイシングブレード）の種類だけで返す先を決め、プリカットボードを扱わない S2（一番近い）へ返していた
        var f = SetupMixedCarried();

        await CanceledAsync(f, Held, loaded: true);

        var order = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal(Endpoint.Station("S3"), order.DestinationEndpoint);
        Assert.Equal(["DB-1", "PB-1"], CargoOf(order));
    }

    [Fact]
    public async Task 積んでいる種類をすべて扱うステーションがなければ積んだまま待ち待っていることを1回知らせる()
    {
        var publisher = new RecordingEvents();
        var f = SetupMixedCarried(publisher, bothHandled: false);

        await CanceledAsync(f, Held, loaded: true);
        await f.Planning.ReplanAsync(None); // 2回判断しても、知らせるのは1回

        Assert.Empty(f.Dispatching.FromAgvOrders);
        var waiting = Assert.Single(publisher.Published.OfType<ConsumableTransportWaiting>());
        Assert.Equal(TransportWaitReason.NoStationForAllKinds, waiting.Reason);
        Assert.Equal([new ConsumableId("DB-1"), new ConsumableId("PB-1")], waiting.Consumables);
    }

    [Fact]
    public async Task 積んでいるものが1種類でもその種類を扱うステーションがなければ積んだまま待ち種類をすべて扱うステーションがないと知らせる()
    {
        // 前は「返すステーションに、どこも行けない」と知らせていた（FX-8。推奨で決定。2026-12-10）。S1 はグラインダーホイールだけを扱う
        var publisher = new RecordingEvents();
        var f = Setup(publisher);
        var plate = new PlateTypeId("PL");
        f.Consumables.RegisterPlateType(new PlateTypeSettings(plate, 5));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(plate)));
        f.Consumables.RegisterVariety(new VarietyId("CT"), ConsumableKind.DicingBlade);
        f.Consumables.RegisterConsumable(new ConsumableId("DB-1"), new VarietyId("CT"), ConsumableKind.DicingBlade, ConsumableCondition.New, new OnAgv(Held));

        await CanceledAsync(f, Held, loaded: true);
        await f.Planning.ReplanAsync(None); // 2回判断しても、知らせるのは1回

        Assert.Empty(f.Dispatching.FromAgvOrders);
        var waiting = Assert.Single(publisher.Published.OfType<ConsumableTransportWaiting>());
        Assert.Equal(TransportWaitReason.NoStationForAllKinds, waiting.Reason);
        Assert.Equal([new ConsumableId("DB-1")], waiting.Consumables);
    }

    [Fact]
    public async Task 積んだまま止まったものを出したステーションが複数あって出した数が同じならAGVから近いほうへ返す()
    {
        // 回収の途中で取りやめた AGV に、S2 が出した Z-1 と S1 が出した Z-2 が載っている。AGV からは S1 が近い。
        // 前は、出したステーションのわかる最初のもの（Z-1）の出した S2 へ返していた（FX-9。推奨で決定。2026-12-10）
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        var f = Setup(bus);
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        var s2 = new StationSerialNumber("S2");
        f.Consumables.RegisterStation(new StationLayout(s2, new PanelId("S2"), [ConsumableKind.GrinderWheel]));
        f.Dispatching.Distances[(new PanelId("D"), new PanelId("S"))] = null; // 装置からは S1 へ行けないので、回収はどちらも S2 へ返す
        f.Consumables.RegisterConsumable(new ConsumableId("Z-1"), VarietyZ, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(s2));
        f.Consumables.RegisterConsumable(new ConsumableId("Z-2"), VarietyZ, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        var tester = new OperatorName("tester");
        await f.Consumables.EditManuallyAsync(new ConsumableId("Z-1"), VarietyZ, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)), tester, None);
        await f.Consumables.EditManuallyAsync(new ConsumableId("Z-2"), VarietyZ, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 2)), tester, None);
        await SetAsync(f, (VarietyA, 0)); // Z は設定にないので回収する
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var recovery = Assert.Single(f.Dispatching.Orders);
        Assert.Equal(["Z-1", "Z-2"], recovery.Order.CargoRefs);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), recovery.Id, ConsumablesService.Requester, ["Z-1", "Z-2"], Endpoint.Device("D1"), TransferSide.Load), None);
        await bus.FlushAsync(None);
        await f.Consumables.ReportTransferCompletedAsync(recovery.Id, [new ConsumableId("Z-1"), new ConsumableId("Z-2")], None);
        var here = new PanelId("X");
        f.Dispatching.AgvPanels[recovery.Id] = here;
        f.Dispatching.Distances[(here, new PanelId("S"))] = 100;
        f.Dispatching.Distances[(here, new PanelId("S2"))] = 500;

        await CanceledAsync(f, recovery.Id, loaded: true);

        var back = Assert.Single(f.Dispatching.ActiveFromAgvOrders);
        Assert.Equal(Endpoint.Station("S1"), back.DestinationEndpoint);
        Assert.Equal(["Z-1", "Z-2"], CargoOf(back));
    }

    [Fact]
    public async Task 一部を届けたあとは残りをステーションへ返す()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);
        Carried(f, "B-1", VarietyB);
        await SetAsync(f, (VarietyA, 1));
        await CanceledAsync(f, Held, loaded: true);
        var delivery = Assert.Single(f.Dispatching.FromAgvOrders).Id;

        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("test", f.Time), delivery, ConsumablesService.Requester), None);
        await f.Planning.ReplanAsync(None);

        var back = f.Dispatching.ActiveFromAgvOrders.Last();
        Assert.Equal(new PanelId("S"), back.DestinationPanel);
        Assert.Equal(["B-1"], CargoOf(back)); // 届けたもの（届ける予約をしたもの）は返さない
    }

    [Fact]
    public async Task 全部を返し終えたらその搬送で積んだものはもう扱わない()
    {
        var f = Setup();
        Carried(f, "A-1", VarietyA);
        await CanceledAsync(f, Held, loaded: true);
        var back = Assert.Single(f.Dispatching.FromAgvOrders).Id;

        // 記録の上では、まだ AGV の中に残っている（受け渡しの完了の通知と食い違った）
        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("test", f.Time), back, ConsumablesService.Requester), None);
        await f.Planning.ReplanAsync(None);

        Assert.Single(f.Dispatching.FromAgvOrders); // もう返すよう頼まない（配車は、その AGV を積んだままとは扱わないため）
    }

    // ---- まるごと要らなくなった割り当て済みの要求 ----

    [Fact]
    public async Task 割り当て済みの届ける要求がまるごと要らなくなったら取りやめる()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var id = Assert.Single(f.Dispatching.Orders).Id;

        await SetAsync(f, (VarietyA, 0));
        await f.Planning.ReplanAsync(None);

        Assert.Equal([id], f.Dispatching.CancelRequests);
    }

    [Fact]
    public async Task 判断に要る装置ごとの様子は1回で写し装置ごとに聞き直さない()
    {
        // 1回の判断で、消耗品の管理のロックを何十回も取り直さないため（R1。もと #89）。届ける・回収する・積んだままのものを返す、のどれもあるとき
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        f.Consumables.RegisterConsumable(new ConsumableId("Z-1"), VarietyZ, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        Carried(f, "B-1", VarietyB);
        await SetAsync(f, (VarietyA, 1));
        var asked = new List<string>();
        foreach (var name in new[]
        {
            nameof(IConsumablesPlanning.EvaluateDevice), nameof(IConsumablesPlanning.PriorityOf), nameof(IConsumablesPlanning.KindOf),
            nameof(IConsumablesPlanning.SettingsOf), nameof(IConsumablesPlanning.StationsHandling), nameof(IConsumablesPlanning.OriginOf),
            "get_" + nameof(IConsumablesPlanning.Devices), "get_" + nameof(IConsumablesPlanning.Stations),
        })
        {
            f.Intercept.Override(name, _ =>
            {
                asked.Add(name);
                throw new InvalidOperationException($"{name} を聞かない");
            });
        }

        await CanceledAsync(f, Held, loaded: true); // 積んだまま止まったので、判断をやり直す

        Assert.Empty(asked);
        Assert.Single(f.Dispatching.ActiveOrders, o => o.CargoRefs.SequenceEqual(["A-1"]));
        Assert.Single(f.Dispatching.ActiveOrders, o => o.CargoRefs.SequenceEqual(["Z-1"]));
        Assert.Single(f.Dispatching.ActiveFromAgvOrders);
    }

    [Fact]
    public async Task まだ要るかの判断では予約を解いて付け直さず1回で写して判断する()
    {
        // 予約を解いてから付け直すまでのあいだに、予約のない在庫がほかから見えないように（R1。もと #57）
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var released = new List<ConsumableId>();
        f.Intercept.Override(nameof(IConsumablesPlanning.ReleaseReservations), args =>
        {
            var ids = (IReadOnlyList<ConsumableId>)args[0]!;
            released.AddRange(ids);
            f.Consumables.ReleaseReservations(ids);
            return null;
        });

        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.CancelRequests);
        Assert.Empty(released);
        Assert.Equal(new DeliveryReservation(Device), Assert.Single(f.Consumables.ReadConsumables()).Reservation);
    }

    [Fact]
    public async Task 割り当て済みの届ける要求が一部だけ要らなくなっても取りやめない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 2));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();

        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.CancelRequests);
    }

    [Fact]
    public async Task 割り当て済みの回収の要求がまるごと要らなくなったら取りやめる()
    {
        var f = Setup();
        f.Consumables.RegisterConsumable(new ConsumableId("Z-1"), VarietyZ, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        await SetAsync(f, (VarietyA, 0)); // Z は設定にないので回収する
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var id = Assert.Single(f.Dispatching.Orders).Id;

        await SetAsync(f, (VarietyZ, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal([id], f.Dispatching.CancelRequests);
    }

    [Fact]
    public async Task 装置で降ろし終えた届ける要求は取りやめず届いた消耗品に届ける予約を付け直さない()
    {
        // 降ろし終えてから搬送が終わる（キャリアを上げる）までの間に、判断をやり直す（降ろし終えた知らせで在庫が変わるため）。
        // このとき、届いた消耗品に予約を付け直すと、受け渡し部にあるぶんと予約のぶんで2重に数えてしまう（plan.md AS-9）
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        var f = Setup(bus);
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        f.Consumables.RegisterConsumable(new ConsumableId("A-1"), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var id = Assert.Single(f.Dispatching.Orders).Id;
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), id, ConsumablesService.Requester, ["A-1"], Endpoint.Station("S1"), TransferSide.Load), None);
        await bus.FlushAsync(None);
        await f.Consumables.ReportTransferCompletedAsync(id, [new ConsumableId("A-1")], None);
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), id, ConsumablesService.Requester, ["A-1"], Endpoint.Device("D1"), TransferSide.Unload), None);
        await bus.FlushAsync(None);
        await f.Consumables.ReportTransferCompletedAsync(id, [new ConsumableId("A-1")], None);

        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.CancelRequests);
        Assert.IsType<NoReservation>(Assert.Single(f.Consumables.ReadConsumables()).Reservation);
        Assert.Equal(1, Assert.Single(f.Consumables.ReadStatuses().Devices).Stocker.Single().Have); // 2個あるとは数えない
    }

    [Fact]
    public async Task 積み込んだあとの回収の要求は取りやめない()
    {
        // 消耗品の管理が、配車の「搬送の許可を出してほしい」を受けて、受け渡しの完了で所在を AGV の中にする
        var bus = new InProcessEvents();
        var subscriptions = bus.Subscriptions;
        var f = Setup(bus);
        ConsumablesSubscriptions.Register(subscriptions, f.Consumables);
        f.Consumables.RegisterConsumable(new ConsumableId("Z-1"), VarietyZ, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        await SetAsync(f, (VarietyA, 0));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();
        var id = Assert.Single(f.Dispatching.Orders).Id;
        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), id, ConsumablesService.Requester, ["Z-1"], Endpoint.Device("D1"), TransferSide.Load), None);
        await bus.FlushAsync(None);
        await f.Consumables.ReportTransferCompletedAsync(id, [new ConsumableId("Z-1")], None);

        await SetAsync(f, (VarietyZ, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.CancelRequests);
    }
}
