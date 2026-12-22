using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 搬送計画が使う口（判断、ステーションの在庫、予約、補充、変化の知らせ）のテスト。
/// </summary>
public class ConsumablesPlanningTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly VarietyId VarietyZ = new("Z");
    private static readonly TransportId Transport1 = new(1);
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DateTimeOffset FixedNow = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    private sealed record Fixture(ConsumablesService Service, RecordingUpstream Replenishment, RecordingPublisher Publisher);

    /// <summary>
    /// 装置 D1（ストッカー1つ、スロット3つ）と、ステーション S1。品種 A、B、Z は加工の種類 P。設定はまだない。
    /// </summary>
    private static Fixture Setup()
    {
        var replenishment = new RecordingUpstream();
        var publisher = new RecordingPublisher();
        var service = ConsumablesFixture.Create(upstream: replenishment, publisher: publisher, time: new FakeTimeProvider(FixedNow));
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyZ, ConsumableKind.GrinderWheel);
        return new Fixture(service, replenishment, publisher);
    }

    private static ConsumableId InStocker(Fixture f, string id, VarietyId variety, int slot, ConsumableCondition condition = ConsumableCondition.New)
    {
        var consumable = new ConsumableId(id);
        f.Service.RegisterConsumable(consumable, variety, ConsumableKind.GrinderWheel, condition, new InStocker(Device, new SlotRef(1, slot)));
        return consumable;
    }

    private static ConsumableId AtStation(Fixture f, string id, VarietyId variety)
    {
        var consumable = new ConsumableId(id);
        f.Service.RegisterConsumable(consumable, variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        return consumable;
    }

    private static TransferPermissionRequested Permission(TransportId transport, string endpoint, TransferSide side, params ConsumableId[] cargo) =>
        new(EventMetadata.CreateRoot("test", new FakeTimeProvider(FixedNow)), transport, ConsumablesService.Requester, cargo.Select(c => c.Value).ToArray(), endpoint, side);

    // ---- AGV が積んだまま止まっているもの ----

    [Fact]
    public void 取りやめた搬送で積んだままのものを届けられるかと予約と一緒に返す()
    {
        var f = Setup();
        f.Service.RegisterConsumable(new ConsumableId("A-1"), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(Transport1));
        f.Service.RegisterConsumable(new ConsumableId("A-2"), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.Used, new OnAgv(Transport1));
        f.Service.RegisterConsumable(new ConsumableId("B-1"), VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(Transport1));
        f.Service.RegisterConsumable(new ConsumableId("B-2"), VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(2)));
        AtStation(f, "B-3", VarietyB);
        f.Service.ReserveForDelivery(Device, [new ConsumableId("B-1")]);

        var carried = f.Service.GetCarried(Transport1);

        Assert.Equal(
            [
                new CarriedConsumable(new ConsumableId("A-1"), ConsumableVariety.Of(VarietyA), Deliverable: true, ReservedFor: DeviceTarget.None),
                new CarriedConsumable(new ConsumableId("A-2"), ConsumableVariety.Of(VarietyA), Deliverable: false, ReservedFor: DeviceTarget.None), // 中古品は届けない
                new CarriedConsumable(new ConsumableId("B-1"), ConsumableVariety.Of(VarietyB), Deliverable: true, ReservedFor: DeviceTarget.To(Device)),
            ],
            carried);
    }

    // ---- 判断 ----

    [Fact]
    public async Task 装置ごとの優先度は設定の品種ごとに持ち設定していないか設定にない品種は順位なし()
    {
        var f = Setup();

        await f.Service.SetStockerSettingAsync(
            Device,
            new Dictionary<VarietyId, int> { [VarietyA] = 1, [VarietyB] = 1 },
            new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(1) },
            None);

        Assert.Equal(DevicePriority.Rank(1), f.Service.PriorityOf(Device, VarietyA));
        Assert.Equal(DevicePriority.Unranked, f.Service.PriorityOf(Device, VarietyB));
        Assert.Equal(DevicePriority.Unranked, f.Service.PriorityOf(Device, new VarietyId("Q")));
    }

    [Fact]
    public async Task 設定にない品種に優先度を付けるのは呼ぶ側の誤り()
    {
        var f = Setup();

        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.SetStockerSettingAsync(
            Device,
            new Dictionary<VarietyId, int> { [VarietyA] = 1 },
            new Dictionary<VarietyId, DevicePriority> { [VarietyB] = DevicePriority.Rank(1) },
            None));
    }

    [Fact]
    public void 装置ごとの優先度の順位は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DevicePriority.Rank(0));
    }

    [Fact]
    public async Task 設定と在庫を比べて不足を返す()
    {
        var f = Setup();
        InStocker(f, "C-1", VarietyA, 1);

        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 2, [VarietyB] = 1 }, None);
        var needs = f.Service.EvaluateDevice(Device);

        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 1, [VarietyB] = 1 }, needs.Shortages);
        Assert.Empty(needs.Recoveries);
    }

    [Fact]
    public void 設定がまだない装置は不足も回収もない()
    {
        var f = Setup();
        InStocker(f, "C-1", VarietyA, 1);

        var needs = f.Service.EvaluateDevice(Device);

        Assert.Empty(needs.Shortages);
        Assert.Empty(needs.Recoveries);
    }

    [Fact]
    public async Task 設定にない品種の新品は回収として品種と加工の種類を付けて返す()
    {
        var f = Setup();
        var z = InStocker(f, "C-Z", VarietyZ, 1);

        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);

        Assert.Equal([new DeviceRecovery(z, ConsumableVariety.Of(VarietyZ), ConsumableKind.GrinderWheel, RecoveryReason.NotInSetting)], f.Service.EvaluateDevice(Device).Recoveries);
    }

    [Fact]
    public async Task 届ける予約をした消耗品は届ける途中として不足に数える()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);

        f.Service.ReserveForDelivery(Device, [a]);

        Assert.Empty(f.Service.EvaluateDevice(Device).Shortages);
    }

    [Fact]
    public async Task 予約を解いたら不足に戻る()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.ReserveForDelivery(Device, [a]);

        f.Service.ReleaseReservations([a]);

        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 1 }, f.Service.EvaluateDevice(Device).Shortages);
    }

    [Fact]
    public async Task 判断に要る様子を1回で写す()
    {
        // 装置ごとの受け渡し口・不足と回収・優先度、ステーション、種類と品種、回収するものを出したステーション（R1。もと #89）
        var f = Setup();
        AtStation(f, "C-1", VarietyA);
        var z = InStocker(f, "C-Z", VarietyZ, 1);
        await f.Service.SetStockerSettingAsync(
            Device,
            new Dictionary<VarietyId, int> { [VarietyA] = 2 },
            new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(1) },
            None);

        var snapshot = f.Service.ReadPlanningSnapshot();

        var device = Assert.Single(snapshot.Devices);
        Assert.Equal(Device, device.Device);
        Assert.Equal(f.Service.DeviceEndpoint(Device), device.Endpoint);
        Assert.Equal(f.Service.EvaluateDevice(Device), device.Needs, new NeedsComparer());
        Assert.Equal(DevicePriority.Rank(1), device.PriorityOf(VarietyA));
        Assert.Equal(DevicePriority.Unranked, device.PriorityOf(VarietyB));
        Assert.Equal([Station], snapshot.Stations);
        Assert.Equal(f.Service.StationEndpoint(Station), snapshot.StationEndpoint(Station));
        Assert.Equal([Station], snapshot.StationsHandling(ConsumableKind.GrinderWheel));
        Assert.Empty(snapshot.StationsHandling(ConsumableKind.DicingBlade));
        Assert.Equal(ConsumableKind.GrinderWheel, snapshot.KindOf(VarietyA));
        Assert.Equal(f.Service.SettingsOf(ConsumableKind.GrinderWheel), snapshot.SettingsOf(ConsumableKind.GrinderWheel));
        Assert.Equal(ConsumableOrigin.Unknown, snapshot.OriginOf(z));
        Assert.Throws<InvalidOperationException>(() => snapshot.KindOf(new VarietyId("Q")));
        Assert.Throws<InvalidOperationException>(() => snapshot.SettingsOf(ConsumableKind.DicingBlade));
        Assert.Throws<InvalidOperationException>(() => snapshot.StationEndpoint(new StationSerialNumber("S9")));
    }

    /// <summary>判断の結果の比べ方（中のリストと辞書を、中身で比べる）。</summary>
    private sealed class NeedsComparer : IEqualityComparer<DeviceNeeds>
    {
        public bool Equals(DeviceNeeds? x, DeviceNeeds? y) =>
            x is not null && y is not null
            && x.FreeSlots == y.FreeSlots
            && x.StockerJammed == y.StockerJammed
            && x.Shortages.OrderBy(s => s.Key.Value).SequenceEqual(y.Shortages.OrderBy(s => s.Key.Value))
            && x.Recoveries.SequenceEqual(y.Recoveries);

        public int GetHashCode(DeviceNeeds obj) => obj.FreeSlots;
    }

    [Fact]
    public async Task 要求のぶんの予約を外して判断し運ぶものの所在と品種と一緒に返して予約は元に戻す()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.ReserveForDelivery(Device, [a]);

        var view = f.Service.EvaluateWithoutRequest(Device, [a]);

        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 1 }, view.Needs.Shortages);
        var cargo = Assert.Single(view.Cargo);
        Assert.Equal(a, cargo.Id);
        Assert.IsType<AtStation>(cargo.Location);
        Assert.Equal(ConsumableVariety.Of(VarietyA), cargo.Variety);
        Assert.Empty(f.Service.EvaluateDevice(Device).Shortages);
    }

    [Fact]
    public async Task 回収の要求のぶんの予約を外して判断し予約は元に戻す()
    {
        var f = Setup();
        var z = InStocker(f, "C-Z", VarietyZ, 1);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.ReserveForRecovery([z]);

        var view = f.Service.EvaluateWithoutRequest(Device, [z]);

        Assert.Equal([z], view.Needs.Recoveries.Select(r => r.Consumable));
        Assert.Empty(f.Service.EvaluateDevice(Device).Recoveries);
    }

    [Fact]
    public async Task 要求のぶんを外す判断で登録されていない消耗品があれば予約を変えずに例外()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.ReserveForDelivery(Device, [a]);

        Assert.Throws<InvalidOperationException>(() => f.Service.EvaluateWithoutRequest(Device, [a, new ConsumableId("C-NONE")]));
        Assert.Empty(f.Service.EvaluateDevice(Device).Shortages);
    }

    [Fact]
    public async Task 回収の予約をした消耗品はもう一度回収を頼まない()
    {
        var f = Setup();
        var z = InStocker(f, "C-Z", VarietyZ, 1);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);

        f.Service.ReserveForRecovery([z]);

        Assert.Empty(f.Service.EvaluateDevice(Device).Recoveries);
    }

    [Fact]
    public async Task 廃棄リクエストを受けた中古品は廃棄として回収を返す()
    {
        var f = Setup();
        var used = InStocker(f, "C-U", VarietyA, 1, ConsumableCondition.Used);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 0 }, None);

        await f.Service.RequestDiscardAsync(Device, used, None);

        Assert.Equal([new DeviceRecovery(used, ConsumableVariety.Of(VarietyA), ConsumableKind.GrinderWheel, RecoveryReason.Discard)], f.Service.EvaluateDevice(Device).Recoveries);
    }

    [Fact]
    public async Task ストッカーにない消耗品の廃棄リクエストは受け付けない()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.RequestDiscardAsync(Device, a, None));
    }

    // ---- 空き ----

    [Fact]
    public async Task 空きは今空いているスロットから届ける途中の数を引いた数()
    {
        // スロット3つのうち、C-1 が1つふさぎ、C-2 を届ける途中
        var f = Setup();
        InStocker(f, "C-1", VarietyA, 1);
        var b = AtStation(f, "C-2", VarietyB);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1, [VarietyB] = 2 }, None);

        f.Service.ReserveForDelivery(Device, [b]);

        Assert.Equal(1, f.Service.EvaluateDevice(Device).FreeSlots);
    }

    [Fact]
    public async Task 回収を頼んだだけでまだ取り出していない消耗品はスロットをふさぐ()
    {
        var f = Setup();
        var z = InStocker(f, "C-Z", VarietyZ, 1);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);

        f.Service.ReserveForRecovery([z]);

        Assert.Equal(2, f.Service.EvaluateDevice(Device).FreeSlots);
    }

    [Fact]
    public async Task 降ろした消耗品は届ける途中から外れて受け渡し部の分としてスロットをふさぐ()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.ReserveForDelivery(Device, [a]);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, a), None);

        await f.Service.ReportTransferCompletedAsync(Transport1, [a], None);
        f.Service.ReleaseReservations([a]); // 予約はもうないので、解いても変わらない

        var needs = f.Service.EvaluateDevice(Device);
        Assert.Empty(needs.Shortages);
        Assert.Equal(2, needs.FreeSlots);
    }

    // ---- ステーションの在庫 ----

    [Fact]
    public void ステーションの在庫は入庫した順に予約していない新品だけを返す()
    {
        var f = Setup();
        var first = AtStation(f, "C-9", VarietyA);
        var second = AtStation(f, "C-1", VarietyA);
        var reserved = AtStation(f, "C-5", VarietyA);
        AtStation(f, "C-B", VarietyB);
        f.Service.ReserveForDelivery(Device, [reserved]);

        Assert.Equal([new StationStock(first, Station), new StationStock(second, Station)], f.Service.GetStationStock(VarietyA));
    }

    [Fact]
    public async Task ステーションに返した消耗品はそのときに入庫したものとして後ろに並ぶ()
    {
        var f = Setup();
        var z = InStocker(f, "C-Z", VarietyA, 1);
        var a = AtStation(f, "C-1", VarietyA);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, z), None);
        await f.Service.ReportTransferCompletedAsync(Transport1, [z], None);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Unload, z), None);

        await f.Service.ReportTransferCompletedAsync(Transport1, [z], None);

        Assert.Equal([a, z], f.Service.GetStationStock(VarietyA).Select(s => s.Consumable));
    }

    [Fact]
    public async Task 入庫した消耗品はステーションの在庫に入る()
    {
        var f = Setup();
        var a = new ConsumableId("C-1");

        f.Service.RegisterExpectedArrival(a, VarietyA);

        await f.Service.ReportReadAtStationAsync(Station, a, None);

        Assert.Equal([new StationStock(a, Station)], f.Service.GetStationStock(VarietyA));
        Assert.Equal(ConsumableKind.GrinderWheel, f.Service.GetConsumable(a).Kind);
    }

    // ---- 補充 ----

    [Fact]
    public async Task 補充を頼むと上位システムに頼む()
    {
        var f = Setup();

        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal([(VarietyA, 2)], f.Replenishment.Replenishments);
    }

    [Fact]
    public async Task 頼んでまだ届いていない数を引いたぶんだけ頼む()
    {
        // A は2個頼んだあと、足りない数が3個に増えたので1個だけ足す。足りない数が2個に戻っても頼まない
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        await f.Service.RequestReplenishmentAsync(VarietyA, 3, None);
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await f.Service.RequestReplenishmentAsync(VarietyB, 1, None);

        Assert.Equal([(VarietyA, 2), (VarietyA, 1), (VarietyB, 1)], f.Replenishment.Replenishments);
    }

    [Fact]
    public async Task 入庫したらその品種の届いていない数を減らす()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        f.Service.RegisterExpectedArrival(new ConsumableId("C-1"), VarietyA);
        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("C-1"), None);

        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal([(VarietyA, 2), (VarietyA, 1)], f.Replenishment.Replenishments);
    }

    [Fact]
    public async Task 未登録のIDとして入庫した消耗品を新品と直したら入庫に数える()
    {
        // 品種の対応を登録しないまま届いた補充とみなす
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("X-1"), None);
        await f.Service.CorrectAtStationAsync(new ConsumableId("X-1"), VarietyA, ConsumableCondition.New, new OperatorName("tester"), None);

        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal([(VarietyA, 2), (VarietyA, 1)], f.Replenishment.Replenishments);
    }

    [Fact]
    public async Task 登録済みだった消耗品を直しても入庫に数えない()
    {
        // 所在不明だった C-9 がステーションで見つかった。前からあった消耗品なので、補充ではない
        var f = Setup();
        var c9 = new ConsumableId("C-9");
        f.Service.RegisterConsumable(c9, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new LostLocation());
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await f.Service.ReportReadAtStationAsync(Station, c9, None);
        await f.Service.CorrectAtStationAsync(c9, VarietyA, ConsumableCondition.New, new OperatorName("tester"), None);

        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal([(VarietyA, 2)], f.Replenishment.Replenishments);
    }

    [Fact]
    public async Task 未登録のIDとして入庫した消耗品でも中古品と直したら入庫に数えない()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("X-1"), None);
        await f.Service.CorrectAtStationAsync(new ConsumableId("X-1"), VarietyA, ConsumableCondition.Used, new OperatorName("tester"), None);

        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal([(VarietyA, 2)], f.Replenishment.Replenishments);
    }

    // ---- 変化の知らせ ----

    [Fact]
    public async Task 設定の変更と入庫と廃棄リクエストと受け渡しの完了で在庫が変わったと知らせる()
    {
        var f = Setup();
        var used = InStocker(f, "C-U", VarietyA, 1, ConsumableCondition.Used);
        var a = AtStation(f, "C-1", VarietyA);

        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Service.RegisterExpectedArrival(new ConsumableId("C-2"), VarietyA);
        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("C-2"), None);
        await f.Service.RequestDiscardAsync(Device, used, None);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, a), None);
        await f.Service.ReportTransferCompletedAsync(Transport1, [a], None);

        Assert.Equal(4, f.Publisher.Published.OfType<StockChanged>().Count());
    }

    [Fact]
    public void 予約と予約の解除では知らせない()
    {
        var f = Setup();
        var a = AtStation(f, "C-1", VarietyA);

        f.Service.ReserveForDelivery(Device, [a]);
        f.Service.ReleaseReservations([a]);

        Assert.Empty(f.Publisher.Published);
    }

    // ---- 搬送計画が使う情報 ----

    [Fact]
    public void 装置とステーションの受け渡しの相手と品種の加工の種類を返す()
    {
        var f = Setup();

        Assert.Equal([Device], f.Service.Devices);
        Assert.Equal([Station], f.Service.Stations);
        Assert.Equal(new TransferEndpoint(new PanelId("D"), Endpoints.Device(Device)), f.Service.DeviceEndpoint(Device));
        Assert.Equal(new TransferEndpoint(new PanelId("S"), Endpoints.Station(Station)), f.Service.StationEndpoint(Station));
        Assert.Equal(ConsumableKind.GrinderWheel, f.Service.KindOf(VarietyA));
        Assert.Equal(Process, f.Service.SettingsOf(ConsumableKind.GrinderWheel).ProcessType);
    }

    [Fact]
    public async Task 登録されていない品種は設定に使えない()
    {
        var f = Setup();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [new VarietyId("Q")] = 1 }, None));
    }
}
