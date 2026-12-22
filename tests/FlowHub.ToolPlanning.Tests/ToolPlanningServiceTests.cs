using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.ToolPlanning.Tests;

public class ToolPlanningServiceTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");

    /// <summary>ロックを持ったまま通信する誤りが入ったとき、止まり続けずに落ちるための上限（実時間）。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static readonly ProcessTypeId Process = new("P");
    private static readonly CarrierTypeId Carrier = new("X");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly VarietyId VarietyZ = new("Z");
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMinutes(5);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// 装置 D1（ストッカー1つ、スロット3つ）と、ステーション S1。品種 A、B、Z は加工の種類 P（キャリアの種類 X）。
    /// </summary>
    private static ToolPlanningFixture Setup(int carrierCapacity = 2, IEventPublisher? publisher = null, IEventPublisher? consumablesPublisher = null)
    {
        var f = ToolPlanningFixture.Create(T0, publisher, consumablesPublisher);
        var consumables = f.Consumables;
        consumables.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        consumables.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        consumables.RegisterProcessType(Process);
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(Carrier, carrierCapacity)));
        consumables.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        consumables.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        consumables.RegisterVariety(VarietyZ, ConsumableKind.GrinderWheel);
        return f;
    }

    private static void AtStation(ToolPlanningFixture f, string id, VarietyId variety) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));

    private static void InStocker(ToolPlanningFixture f, string id, VarietyId variety, int slot, ConsumableCondition condition = ConsumableCondition.New) =>
        f.Consumables.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.GrinderWheel, condition, new InStocker(Device, new SlotRef(1, slot)));

    private static Task<StockerSettingResult> SetAsync(ToolPlanningFixture f, params (VarietyId Variety, int Count)[] counts) =>
        f.Consumables.SetStockerSettingAsync(Device, counts.ToDictionary(c => c.Variety, c => c.Count), None);

    /// <summary>品種ごとの個数と、装置ごとの優先度（null なら設定しない）でストッカーの設定をする。</summary>
    private static Task<StockerSettingResult> SetWithPrioritiesAsync(ToolPlanningFixture f, (VarietyId Variety, int Count, int? Rank)[] rows) =>
        f.Consumables.SetStockerSettingAsync(
            Device,
            rows.ToDictionary(r => r.Variety, r => r.Count),
            rows.Where(r => r.Rank is not null).ToDictionary(r => r.Variety, r => DevicePriority.Rank(r.Rank!.Value)),
            None);

    /// <summary>取りやめずに残っている要求の荷（頼んだ順）。例："A-1,A-2"。</summary>
    private static string[] ActiveCargo(ToolPlanningFixture f) =>
        f.Dispatching.ActiveOrders.Select(o => string.Join(",", o.CargoRefs)).ToArray();

    // ---- 配車に頼めなかったとき ----

    [Fact]
    public async Task 予約したあと配車に頼めなければ届ける予約を戻し次の判断でまた頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        f.Dispatching.FailRequests = true; // 配車が受け付けない

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None));

        Assert.Equal([new StationStock(new ConsumableId("A-1"), Station)], f.Consumables.GetStationStock(VarietyA)); // 予約を戻したので、届けられる在庫に戻る
        f.Dispatching.FailRequests = false;
        await f.Planning.ReplanAsync(None);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 二つめの往復を配車に頼めなければ先に頼めた往復は残し二つめの予約だけを戻して次の判断で二つめだけ頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA); // 届ける
        InStocker(f, "Z-1", VarietyZ, 1); // 設定にない品種（回収する）
        await SetAsync(f, (VarietyA, 1));
        var requests = 0;
        f.Dispatching.FailWhen = _ => ++requests == 2; // 2つめの頼みだけ受け付けない

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None));

        var first = Assert.Single(ActiveCargo(f));
        f.Dispatching.FailWhen = null;
        await f.Planning.ReplanAsync(None);
        Assert.Equal(2, ActiveCargo(f).Length);
        Assert.Equal(first, ActiveCargo(f)[0]); // 先に頼めた往復は、頼み直さない
        Assert.Equal(["A-1", "Z-1"], ActiveCargo(f).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 届ける予約が失敗したら配車に頼まず例外を伝え次の判断でまた頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        f.Intercept.Override(nameof(IConsumablesPlanning.ReserveForDelivery), _ => throw new InvalidOperationException("予約を残せない"));

        Assert.Equal("予約を残せない", (await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None))).Message);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Equal([new StationStock(new ConsumableId("A-1"), Station)], f.Consumables.GetStationStock(VarietyA)); // 予約は付いていない
        f.Intercept.Clear();
        await f.Planning.ReplanAsync(None);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 予約したあと配車に頼めなければ回収の予約を戻し次の判断でまた頼む()
    {
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1); // 設定にない品種（回収する）
        await SetAsync(f, (VarietyA, 0));
        f.Dispatching.FailRequests = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Planning.ReplanAsync(None));

        f.Dispatching.FailRequests = false;
        await f.Planning.ReplanAsync(None);
        Assert.Equal(["Z-1"], ActiveCargo(f));
    }

    // ---- 頼んだ搬送の中身（画面の搬送の一覧に出す） ----

    [Fact]
    public async Task 頼んだ搬送ごとに届けるか回収するかと品種ごとの数を出す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        InStocker(f, "Z-1", VarietyZ, 1); // 設定にない品種
        await SetAsync(f, (VarietyA, 2));
        await f.Planning.ReplanAsync(None);
        var delivery = f.Dispatching.Orders.Single(o => o.Order.CargoRefs.Contains("A-1")).Id;
        var recovery = f.Dispatching.Orders.Single(o => o.Order.CargoRefs.Contains("Z-1")).Id;

        var descriptions = f.Planning.DescribeTransports();

        Assert.Equal(2, descriptions.Count);
        Assert.Equal(new TransportDescription(TransportPurpose.Delivery, TransportMethod.Kanban, [new CargoCount(ConsumableVariety.Of(VarietyA), 2)], [new ConsumableId("A-1"), new ConsumableId("A-2")]), descriptions[delivery]);
        Assert.Equal(new TransportDescription(TransportPurpose.Recovery, TransportMethod.Kanban, [new CargoCount(ConsumableVariety.Of(VarietyZ), 1)], [new ConsumableId("Z-1")]), descriptions[recovery]);
    }

    [Fact]
    public async Task プレート搬送の消耗品の種類はまだ届けも回収も頼まない()
    {
        var f = Setup();
        var dicingBlade = new VarietyId("C");
        f.Consumables.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 4));
        f.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))));
        f.Consumables.RegisterVariety(dicingBlade, ConsumableKind.DicingBlade);
        f.Consumables.RegisterConsumable(new ConsumableId("C-1"), dicingBlade, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(Station));
        f.Consumables.RegisterConsumable(new ConsumableId("C-9"), dicingBlade, ConsumableKind.DicingBlade, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 3)));
        AtStation(f, "A-1", VarietyA);
        await f.Consumables.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [3], PlatePlaces: 1), new HashSet<PanelId> { new("D") }, None);
        var places = new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [dicingBlade] = 2 }) }; // 置き場所が空いている
        await f.Consumables.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, new Dictionary<VarietyId, DevicePriority>(), places, None);

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-1"], ActiveCargo(f)); // スロットにある設定にないダイシングブレードも、回収しない
    }

    [Fact]
    public async Task 品種のわからない消耗品は品種なしで数え終わった搬送は出さない()
    {
        var f = Setup();
        InStocker(f, "A-1", VarietyA, 1);
        await SetAsync(f, (VarietyA, 1));
        await f.Consumables.ReportIdMismatchAsync(Device, new SlotRef(1, 1), new ConsumableId("X-9"), None); // 未登録の ID は品種がわからない
        await f.Planning.ReplanAsync(None);
        var recovery = f.Dispatching.Orders.Single(o => o.Order.CargoRefs.Contains("X-9")).Id;

        Assert.Equal(new TransportDescription(TransportPurpose.Recovery, TransportMethod.AbnormalRecovery, [new CargoCount(ConsumableVariety.Unknown, 1)], [new ConsumableId("X-9")]), f.Planning.DescribeTransports()[recovery]);

        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(EventMetadata.CreateRoot("test", f.Time), recovery, ConsumablesService.Requester), None);
        Assert.False(f.Planning.DescribeTransports().ContainsKey(recovery));
    }

    // ---- 運転状態 ----

    [Fact]
    public async Task 停止中は不足と回収を判断せず補充も頼まない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 2));
        f.Dispatching.IsRunning = false;

        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Replenishment.Requests);
    }

    [Fact]
    public async Task 停止中は出庫の指示と手入力と指名と指名の取り消しでも判断しない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        AtStation(f, "A-3", VarietyA);
        InStocker(f, "Z-1", VarietyZ, 1);
        await SetAsync(f, (VarietyA, 3));
        f.Dispatching.IsRunning = false;
        var by = new OperatorName("tester");

        Assert.Equal(DesignationResult.Designated, await f.Planning.DesignateAsync(Device, new ConsumableId("A-1"), by, None));
        Assert.Equal(DesignationCancelResult.Canceled, await f.Planning.CancelDesignationAsync(new ConsumableId("A-1"), by, None));
        await f.Planning.EditManuallyAsync(new ConsumableId("Z-1"), VarietyZ, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 2)), by, None);
        Assert.Equal(ShipmentResult.Requested, await f.Planning.RequestShipmentAsync(new ConsumableId("A-3"), by, None));

        Assert.Empty(f.Dispatching.Orders);
        Assert.Empty(f.Replenishment.Requests);
    }

    // ---- 届ける ----

    [Fact]
    public async Task 不足をステーションから装置へ届ける要求を出す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 2));

        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.Orders).Order;
        Assert.Equal(ConsumablesService.Requester, order.Requester);
        Assert.Equal(["A-1", "A-2"], order.CargoRefs);
        Assert.Equal((new PanelId("S"), Endpoint.Station("S1")), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("D"), Endpoint.Device("D1")), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(Carrier, order.Carrier);
        Assert.Equal(T0, order.NeededBy);
    }

    [Fact]
    public async Task キャリアに入る個数ごとに往復を分ける()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        AtStation(f, "A-3", VarietyA);
        await SetAsync(f, (VarietyA, 3));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-1,A-2", "A-3"], ActiveCargo(f));
    }

    [Fact]
    public async Task 不足を見つけた時刻の順に積み同じなら品種のIDの順に積む()
    {
        // B は T0 に不足（ステーションになく補充待ち）。T1 に B が入庫し、A と Z の設定が加わる
        var f = Setup(carrierCapacity: 1);
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "Z-1", VarietyZ);
        await SetAsync(f, (VarietyB, 1));
        await f.Planning.ReplanAsync(None);

        f.Time.SetUtcNow(T1);
        f.Consumables.RegisterExpectedArrival(new ConsumableId("B-1"), VarietyB);
        await f.Consumables.ReportReadAtStationAsync(Station, new ConsumableId("B-1"), None);
        await SetAsync(f, (VarietyZ, 1), (VarietyA, 1), (VarietyB, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal(["B-1", "A-1", "Z-1"], ActiveCargo(f));
        Assert.Equal([T0, T1, T1], f.Dispatching.ActiveOrders.Select(o => o.NeededBy));
    }

    [Fact]
    public async Task 装置ごとの優先度の順に積み設定していない品種はそのあとにする()
    {
        // B は T0 に不足していたが、装置ごとの優先度は A（2）と Z（1）だけに設定してある
        var f = Setup(carrierCapacity: 2);
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "Z-1", VarietyZ);
        await SetAsync(f, (VarietyB, 1));
        await f.Planning.ReplanAsync(None);

        f.Time.SetUtcNow(T1);
        f.Consumables.RegisterExpectedArrival(new ConsumableId("B-1"), VarietyB);
        await f.Consumables.ReportReadAtStationAsync(Station, new ConsumableId("B-1"), None);
        await SetWithPrioritiesAsync(f, [(VarietyZ, 1, 1), (VarietyA, 1, 2), (VarietyB, 1, null)]);
        await f.Planning.ReplanAsync(None);

        // キャリアに入るのは2個まで。B は先に不足していたが、優先度を設定した Z と A を先に積む
        Assert.Equal(["B-1", "Z-1,A-1"], ActiveCargo(f).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 届ける要求の優先度は装置ごとの優先度でまとめたときは一番先のもの()
    {
        var f = Setup(carrierCapacity: 2);
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "Z-1", VarietyZ);
        AtStation(f, "B-1", VarietyB);
        await SetWithPrioritiesAsync(f, [(VarietyZ, 1, 3), (VarietyA, 1, 2), (VarietyB, 1, null)]);

        await f.Planning.ReplanAsync(None);

        Assert.Equal(
            [("A-1,Z-1", TransportPriority.Rank(2)), ("B-1", TransportPriority.Unranked)],
            f.Dispatching.ActiveOrders.Select(o => (string.Join(",", o.CargoRefs), o.Priority)).OrderBy(o => o.Item1, StringComparer.Ordinal));
    }

    [Fact]
    public async Task 回収の優先度は設定にある品種ならその優先度で設定にない品種は順位なしで不整合は一番先()
    {
        var f = Setup(carrierCapacity: 1);
        InStocker(f, "A-1", VarietyA, 1, ConsumableCondition.Used);
        InStocker(f, "Z-1", VarietyZ, 2);
        InStocker(f, "B-1", VarietyB, 3);
        AtStation(f, "B-9", VarietyB);
        await f.Consumables.RequestDiscardAsync(Device, new ConsumableId("A-1"), None);
        await SetWithPrioritiesAsync(f, [(VarietyA, 1, 2), (VarietyB, 1, 1)]);
        await f.Consumables.ReportIdMismatchAsync(Device, new SlotRef(1, 3), new ConsumableId("B-9"), None);

        await f.Planning.ReplanAsync(None);

        var priorities = f.Dispatching.ActiveOrders.ToDictionary(o => string.Join(",", o.CargoRefs), o => o.Priority);
        Assert.Equal(TransportPriority.Rank(2), priorities["A-1"]); // 廃棄。設定にある A の優先度
        Assert.Equal(TransportPriority.Unranked, priorities["Z-1"]); // 設定にない品種
        Assert.Equal(TransportPriority.First, priorities["B-9"]); // 不整合
    }

    [Fact]
    public async Task まとめた要求の必要時刻は一番早い時刻にする()
    {
        // A は T0 から不足が続き、B は T1 に不足
        var f = Setup();
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        f.Time.SetUtcNow(T1);
        f.Consumables.RegisterExpectedArrival(new ConsumableId("A-1"), VarietyA);
        await f.Consumables.ReportReadAtStationAsync(Station, new ConsumableId("A-1"), None);
        AtStation(f, "B-1", VarietyB);
        await SetAsync(f, (VarietyA, 1), (VarietyB, 1));
        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.ActiveOrders);
        Assert.Equal(["A-1", "B-1"], order.CargoRefs);
        Assert.Equal(T0, order.NeededBy);
    }

    [Fact]
    public async Task 空いているスロットの数までしか届けない()
    {
        // スロット3つのうち、中古品が2つふさいでいる
        var f = Setup();
        InStocker(f, "U-1", VarietyA, 1, ConsumableCondition.Used);
        InStocker(f, "U-2", VarietyA, 2, ConsumableCondition.Used);
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 2));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task ステーションに一部しかなければあるぶんを届けて残りの補充を頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 3));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-1"], ActiveCargo(f));
        Assert.Equal([(VarietyA, 2)], f.Replenishment.Requests);
    }

    [Fact]
    public async Task 届ける搬送を頼んだら届ける元を選んだわけと往復のまとめ方を公開する()
    {
        var publisher = new RecordingPublisher();
        var f = Setup(publisher: publisher);
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));

        await f.Planning.ReplanAsync(None);

        var decided = Assert.Single(publisher.Published.OfType<PlanningDecided>());
        Assert.Equal($"transport:{Assert.Single(f.Dispatching.Orders).Id}", decided.Metadata.CorrelationId);
        Assert.EndsWith("から device:D1 へ 1個を届ける", decided.Decision, StringComparison.Ordinal);
        Assert.StartsWith("A：S1 から（選び方は近い順。", decided.Reason, StringComparison.Ordinal);
        Assert.Contains("キャリアに 2個までまとめた（1往復で 1個）", decided.Reason, StringComparison.Ordinal);
    }

    // ---- ステーションが出す消耗品を選ぶ（plan.md SP-2） ----

    [Fact]
    public async Task 届けるときはステーションに品種ごとの個数と指名を頼み返ったIDで搬送を頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        AtStation(f, "A-3", VarietyA);
        f.Consumables.Designate(Device, new ConsumableId("A-3"), new OperatorName("tester"));
        f.Stations.Answer = [new ConsumableId("A-3"), new ConsumableId("A-2")]; // ステーションは A-2 を選んだ
        await SetAsync(f, (VarietyA, 2));

        await f.Planning.ReplanAsync(None);

        var (station, order) = Assert.Single(f.Stations.Picks);
        Assert.Equal(Station, station);
        Assert.Equal(new StationPickOrder([new PickCount(VarietyA, 2)], [new ConsumableId("A-3")]), order);
        Assert.Equal(["A-3,A-2"], ActiveCargo(f));
        Assert.Equal(TransportMethod.OneTimeKanban, f.Planning.DescribeTransports().Values.Single().Method);
    }

    [Fact]
    public async Task ステーションに頼む順は装置ごとの優先度が先で同じなら必要時刻の順()
    {
        var f = Setup();
        var other = new DeviceSerialNumber("D2");
        f.Consumables.RegisterDevice(new DeviceLayout(other, new PanelId("D2"), SlotsPerStocker: [3]));
        await SetWithPrioritiesAsync(f, [(VarietyA, 1, 2)]); // D1 は優先度2。不足を先に見つける
        await f.Planning.ReplanAsync(None);
        f.Time.SetUtcNow(T1);
        await f.Consumables.SetStockerSettingAsync(
            other, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(1) }, None);
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([Endpoint.Device("D2"), Endpoint.Device("D1")], f.Dispatching.Orders.Select(o => o.Order.DestinationEndpoint)); // 必要時刻は D1 が早いが、優先度は D2 が先
    }

    [Fact]
    public async Task ステーションが返したあとにほかの往復が予約したものはこの回は届けない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        f.Stations.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replanning = f.Planning.ReplanAsync(None);
        await f.Stations.PickReceived.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);

        f.Consumables.ReserveForDelivery(Device, [new ConsumableId("A-1")]); // 返るまでのあいだに、ほかが予約した
        f.Stations.Answer = [new ConsumableId("A-1")];
        f.Stations.Hold.SetResult();
        await replanning;

        Assert.Empty(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 届けられるものが返らなければその往復は頼まず次の判断でまた頼む()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        f.Stations.Answer = [];
        await SetAsync(f, (VarietyA, 1));

        await f.Planning.ReplanAsync(None);
        Assert.Empty(f.Dispatching.Orders);

        f.Stations.Answer = null; // 在庫から先入れ先出しで答える
        await f.Planning.ReplanAsync(None);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task ステーションの返事を待つあいだはロックを外し同じ不足に二重に頼まない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        f.Stations.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = f.Planning.ReplanAsync(None);
        await f.Stations.PickReceived.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await f.Planning.ReplanAsync(None).WaitAsync(Limit, TestContext.Current.CancellationToken); // ロックは空いている

        Assert.Single(f.Stations.Picks); // 2回目の判断は、頼んでいる途中のぶんを引いて数える
        f.Stations.Hold.SetResult();
        await first;
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 補充を頼む通信はロックを外してから行う()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 3));
        f.Replenishment.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var replanning = f.Planning.ReplanAsync(None);
        await f.Replenishment.Received.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);

        // 補充の応答を待っているあいだも、搬送計画のロックは空いている
        await Task.Run(f.Planning.DescribeTransports, TestContext.Current.CancellationToken).WaitAsync(Limit, TestContext.Current.CancellationToken);
        f.Replenishment.Hold.SetResult();
        await replanning;
        Assert.Single(f.Planning.DescribeTransports());
    }

    [Fact]
    public async Task 割り当てた要求は届ける途中として数え同じ不足に重ねて頼まない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();

        await f.Planning.ReplanAsync(None);

        Assert.Single(f.Dispatching.Orders);
        Assert.Empty(f.Dispatching.Cancelled);
    }

    [Fact]
    public async Task ステーションがIDを返した届ける要求は割り当て前でもやり直しのときに出し直さずステーションへ頼み直さない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.Cancelled);
        Assert.Single(f.Stations.Picks); // 同じ不足で、ステーションへ2回は頼まない（原則3。plan.md PR-17）
        Assert.Equal(["A-1"], ActiveCargo(f));
        Assert.Equal(T0, f.Dispatching.ActiveOrders.Single().NeededBy);
    }

    [Fact]
    public async Task 割り当て前の回収の要求はやり直しのときに取りやめて作り直す()
    {
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1);
        await SetAsync(f, (VarietyA, 0));
        await f.Planning.ReplanAsync(None);

        await f.Planning.ReplanAsync(None);

        Assert.Equal([new TransportId(1)], f.Dispatching.Cancelled);
        Assert.Equal(["Z-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 要らなくなった割り当て前の要求は取りやめて予約を解く()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        await SetAsync(f, (VarietyA, 0));
        await f.Planning.ReplanAsync(None);

        Assert.Empty(ActiveCargo(f));
        Assert.Equal([new ConsumableId("A-1")], f.Consumables.GetStationStock(VarietyA).Select(s => s.Consumable));
    }

    [Fact]
    public async Task 完了した搬送はもう取りやめようとしない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();

        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(Meta(), new TransportId(1), ConsumablesService.Requester), None);
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.Cancelled);
        Assert.Equal(0, f.Dispatching.CancelCalls);
    }

    [Fact]
    public async Task ほかの要求元の搬送の完了は扱わない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        await f.Planning.OnTransportCompletedAsync(new TransportCompleted(Meta(), new TransportId(1), "work"), None);
        await f.Planning.ReplanAsync(None);

        Assert.True(f.Planning.DescribeTransports().ContainsKey(new TransportId(1))); // まだ自分の要求として持っている
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    // ---- 回収する ----

    [Fact]
    public async Task 設定にない品種の新品を装置からステーションへ回収する要求を出す()
    {
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1);
        await SetAsync(f, (VarietyA, 0));

        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.Orders).Order;
        Assert.Equal(["Z-1"], order.CargoRefs);
        Assert.Equal((new PanelId("D"), Endpoint.Device("D1")), (order.SourcePanel, order.SourceEndpoint));
        Assert.Equal((new PanelId("S"), Endpoint.Station("S1")), (order.DestinationPanel, order.DestinationEndpoint));
        Assert.Equal(T0, order.NeededBy);
    }

    [Fact]
    public async Task 回収するものの種類を扱うステーションがなければ頼まずに扱うステーションがないと知らせる()
    {
        var events = new RecordingPublisher();
        var f = Setup(consumablesPublisher: events);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Consumables.UpdateStationAsync(new StationLayout(Station, new PanelId("S"), [ConsumableKind.DicingBlade]), new HashSet<PanelId> { new("D"), new("S") }, None)); // グラインダーホイールを扱うステーションがない
        InStocker(f, "Z-1", VarietyZ, 1);
        await SetAsync(f, (VarietyA, 0));

        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Dispatching.Orders);
        var waiting = Assert.Single(events.Published.OfType<ConsumableTransportWaiting>());
        Assert.Equal([new ConsumableId("Z-1")], waiting.Consumables);
        Assert.Equal(TransportWaitReason.NoStationForKind, waiting.Reason);
    }

    [Fact]
    public async Task 回収は設定にない品種を廃棄より先に積む()
    {
        // ID の順なら 0-U が先だが、理由の順で Z-1 を先に積む
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1);
        InStocker(f, "0-U", VarietyA, 2, ConsumableCondition.Used);
        await f.Consumables.RequestDiscardAsync(Device, new ConsumableId("0-U"), None);
        await SetAsync(f, (VarietyA, 0));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["Z-1,0-U"], ActiveCargo(f));
    }

    [Fact]
    public async Task 回収は設定より多い品種を廃棄より先に積む()
    {
        // スロット3つが A×2（設定は1）と廃棄の中古品でふさがり、B の不足を補う空きがないので、A の1つを回収する
        var f = Setup();
        InStocker(f, "A-8", VarietyA, 1);
        InStocker(f, "A-9", VarietyA, 2);
        InStocker(f, "0-U", VarietyA, 3, ConsumableCondition.Used);
        await f.Consumables.RequestDiscardAsync(Device, new ConsumableId("0-U"), None);
        await SetAsync(f, (VarietyA, 1), (VarietyB, 1));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-8,0-U"], ActiveCargo(f));
    }

    [Fact]
    public async Task 不整合の消耗品はほかの回収より先に積む()
    {
        // スロット1の照合が合わず、読み取ったのは Z-9。ID の順なら Z-1 が先だが、不整合の Z-9 を先に積む
        var f = Setup();
        InStocker(f, "A-1", VarietyA, 1);
        InStocker(f, "Z-1", VarietyZ, 2);
        AtStation(f, "Z-9", VarietyZ);
        await SetAsync(f, (VarietyA, 0));
        await f.Consumables.ReportIdMismatchAsync(Device, new SlotRef(1, 1), new ConsumableId("Z-9"), None);

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["Z-9,Z-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 品種がわからない不整合の消耗品も加工の種類のキャリアで回収する()
    {
        var f = Setup();
        InStocker(f, "A-1", VarietyA, 1);
        await f.Consumables.ReportIdMismatchAsync(Device, new SlotRef(1, 1), new ConsumableId("X-1"), None);

        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.ActiveOrders);
        Assert.Equal(["X-1"], order.CargoRefs);
        Assert.Equal(Carrier, order.Carrier);
    }

    [Fact]
    public async Task 届けるものと回収するものは別々の往復にする()
    {
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1);
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));

        await f.Planning.ReplanAsync(None);

        Assert.Equal(["Z-1", "A-1"], ActiveCargo(f)); // 回収はすぐ頼み、届けるものはステーションが出す ID を返してから頼む
    }

    [Fact]
    public async Task 回収の必要時刻は回収が必要だと判断した時刻で続くあいだ保つ()
    {
        var f = Setup();
        InStocker(f, "Z-1", VarietyZ, 1);
        await SetAsync(f, (VarietyA, 0));
        await f.Planning.ReplanAsync(None);

        f.Time.SetUtcNow(T1);
        await f.Planning.ReplanAsync(None);

        Assert.Equal([T0], f.Dispatching.ActiveOrders.Select(o => o.NeededBy));
    }

    // ---- 届ける消耗品の指名 ----

    [Fact]
    public async Task 指名があれば先入れ先出しより先に指名された消耗品を届ける()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 1));

        await f.Planning.DesignateAsync(Device, new ConsumableId("A-2"), new OperatorName("tester"), None);

        Assert.Equal(["A-2"], ActiveCargo(f));
        Assert.Equal(TransportMethod.OneTimeKanban, Assert.Single(f.Planning.DescribeTransports().Values).Method); // 指名は1回きりのカンバン
    }

    [Fact]
    public async Task 指名した品種が不足していなければ不足が出るまで待つ()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 0));
        await f.Planning.DesignateAsync(Device, new ConsumableId("A-2"), new OperatorName("tester"), None);

        Assert.Empty(ActiveCargo(f));

        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal(["A-2"], ActiveCargo(f));
    }

    [Fact]
    public async Task 割り当て前なら指名を取り消せて先入れ先出しに戻る()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        Assert.Equal(DesignationResult.Designated, await f.Planning.DesignateAsync(Device, new ConsumableId("A-2"), new OperatorName("tester"), None));

        var cancelled = await f.Planning.CancelDesignationAsync(new ConsumableId("A-2"), new OperatorName("tester"), None);

        Assert.Equal(DesignationCancelResult.Canceled, cancelled);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 割り当て済みなら指名は取り消せない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.DesignateAsync(Device, new ConsumableId("A-2"), new OperatorName("tester"), None);
        f.Dispatching.AssignAll();

        var cancelled = await f.Planning.CancelDesignationAsync(new ConsumableId("A-2"), new OperatorName("tester"), None);

        Assert.Equal(DesignationCancelResult.InAssignedTransport, cancelled);
        Assert.Equal(["A-2"], ActiveCargo(f));
    }

    // ---- 在庫の手入力 ----

    [Fact]
    public async Task 割り当て前の要求に入っている消耗品を直すと要求を取りやめて直し残りを出し直す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 2));
        await f.Planning.ReplanAsync(None);

        var result = await f.Planning.EditManuallyAsync(new ConsumableId("A-1"), VarietyB, ConsumableCondition.New, new AtStation(Station), new OperatorName("tester"), None);

        Assert.Equal(ManualEntryResult.Saved, result);
        Assert.Equal(VarietyB, f.Consumables.GetConsumable(new ConsumableId("A-1")).Variety);
        Assert.Equal(["A-2"], ActiveCargo(f));
    }

    [Fact]
    public async Task 割り当て済みの要求に入っている消耗品は直すも消すも断る()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();

        Assert.Equal(ManualEntryResult.InAssignedTransport, await f.Planning.EditManuallyAsync(new ConsumableId("A-1"), VarietyB, ConsumableCondition.New, new AtStation(Station), new OperatorName("tester"), None));
        Assert.Equal(ManualEntryResult.InAssignedTransport, await f.Planning.DeleteManuallyAsync(new ConsumableId("A-1"), new OperatorName("tester"), None));
        Assert.Equal(VarietyA, f.Consumables.GetConsumable(new ConsumableId("A-1")).Variety);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    [Fact]
    public async Task 割り当て前の要求に入っている消耗品を消すと要求を取りやめて消す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal(ManualEntryResult.Saved, await f.Planning.DeleteManuallyAsync(new ConsumableId("A-1"), new OperatorName("tester"), None));

        Assert.False(f.Consumables.TryGetConsumable(new ConsumableId("A-1"), out _));
        Assert.Empty(ActiveCargo(f));
    }

    // ---- 上位システムの出庫の指示 ----

    [Fact]
    public async Task 予約のない消耗品の出庫の指示はそのまま出す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);

        var result = await f.Planning.RequestShipmentAsync(new ConsumableId("A-1"), new OperatorName("tester"), None);

        Assert.Equal(ShipmentResult.Requested, result);
        Assert.Equal([new ConsumableId("A-1")], f.Stations.Shipments);
    }

    [Fact]
    public async Task 割り当て前の要求に入っている消耗品の出庫の指示は要求を取りやめて出し残りを出し直す()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        AtStation(f, "A-2", VarietyA);
        await SetAsync(f, (VarietyA, 2));
        await f.Planning.ReplanAsync(None);

        var result = await f.Planning.RequestShipmentAsync(new ConsumableId("A-1"), new OperatorName("tester"), None);

        Assert.Equal(ShipmentResult.Requested, result);
        Assert.Equal([new ConsumableId("A-1")], f.Stations.Shipments);
        Assert.Equal(["A-2"], ActiveCargo(f));
    }

    [Fact]
    public async Task 割り当て済みの要求に入っている消耗品の出庫の指示は受け付けない()
    {
        var f = Setup();
        AtStation(f, "A-1", VarietyA);
        await SetAsync(f, (VarietyA, 1));
        await f.Planning.ReplanAsync(None);
        f.Dispatching.AssignAll();

        var result = await f.Planning.RequestShipmentAsync(new ConsumableId("A-1"), new OperatorName("tester"), None);

        Assert.Equal(ShipmentResult.InAssignedTransport, result);
        Assert.Empty(f.Stations.Shipments);
        Assert.Equal(["A-1"], ActiveCargo(f));
    }

    // ---- ステーション ----

    private static EventMetadata Meta() => EventMetadata.CreateRoot("test", new FakeTimeProvider(T0));

    // ---- ストッカーの詰まり（plan.md ST0002） ----

    [Fact]
    public async Task 不足があるのに空きがなく空きを作る回収もなければ届けられない品種を添えて1回知らせる()
    {
        var events = new RecordingPublisher();
        var f = Setup(consumablesPublisher: events);
        AtStation(f, "A-9", VarietyA);
        InStocker(f, "U-1", VarietyA, 1, ConsumableCondition.Used);
        InStocker(f, "U-2", VarietyA, 2, ConsumableCondition.Used);
        InStocker(f, "U-3", VarietyA, 3, ConsumableCondition.Used);
        await SetAsync(f, (VarietyA, 2));

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        var jammed = Assert.Single(events.Published.OfType<StockerJammed>());
        Assert.Equal([new LackingVariety(VarietyA, 2)], jammed.Lacking);
        Assert.Empty(f.Dispatching.Orders);
    }

    [Fact]
    public async Task 廃棄リクエストで空きを作る回収があれば知らせない()
    {
        var events = new RecordingPublisher();
        var f = Setup(consumablesPublisher: events);
        InStocker(f, "U-1", VarietyA, 1, ConsumableCondition.Used);
        InStocker(f, "U-2", VarietyA, 2, ConsumableCondition.Used);
        InStocker(f, "U-3", VarietyA, 3, ConsumableCondition.Used);
        await SetAsync(f, (VarietyA, 2));
        await f.Consumables.RequestDiscardAsync(Device, new ConsumableId("U-1"), None);

        await f.Planning.ReplanAsync(None);

        Assert.Empty(events.Published.OfType<StockerJammed>());
    }
}
