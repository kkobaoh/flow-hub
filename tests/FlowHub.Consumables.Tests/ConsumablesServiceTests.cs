using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

public class ConsumablesServiceTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly ConsumableId C2 = new("C-2");
    private static readonly ConsumableId C3 = new("C-3");
    private static readonly ConsumableId C9 = new("C-9");
    private static readonly TransportId Transport1 = new(1);
    private static readonly TransportId Transport2 = new(2);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);
    }

    private sealed class FakeDispatching : IDispatchingService
    {
        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken) =>
            Task.FromResult(TravelDistance.Unreachable);

        public bool IsRunning => true;

        /// <summary>受け渡しの許可をいま出してよいか（頼み直しのテストで変える）。</summary>
        public TransferReadiness Readiness { get; set; } = TransferReadiness.Ready;

        public TransferReadiness TransferReadinessOf(TransportId id) => Readiness;

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public List<TransportId> TransferCompleted { get; } = [];

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken)
        {
            TransferCompleted.Add(id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDeviceGateway : IDeviceGateway
    {
        public Task GrantPlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public List<(DeviceSerialNumber Device, TransportId Transport, TransferSide Side, IReadOnlyList<CargoSlot> Cargo)> Grants { get; } = [];

        public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken)
        {
            Grants.Add((device, transport, side, cargo));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStationGateway : IStationGateway
    {
        public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;

        public List<(StationSerialNumber Station, TransportId Transport, TransferSide Side, IReadOnlyList<ConsumableId> Cargo)> Grants { get; } = [];

        public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken)
        {
            Grants.Add((station, transport, side, cargo));
            return Task.CompletedTask;
        }

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record Fixture(ConsumablesService Service, FakeDispatching Dispatching, FakeDeviceGateway Devices, FakeStationGateway Stations, EventRecorder Events);

    /// <summary>
    /// 装置 D1（ストッカー2つ、スロット2つずつ）と、ステーション S1。C-1、C-2 はステーションに、C-9 は装置のストッカー1のスロット1にある。
    /// </summary>
    private static Fixture Setup(IReadOnlyDictionary<SlotRef, int>? slotRanks = null)
    {
        var dispatching = new FakeDispatching();
        var devices = new FakeDeviceGateway();
        var stations = new FakeStationGateway();
        var events = new EventRecorder();
        var service = new ConsumablesService(dispatching, devices, stations, new IgnoringReplenishment(), events, new FixedTimeProvider());
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2, 2]) { SlotRanks = slotRanks ?? new Dictionary<SlotRef, int>() });
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterConsumable(C1, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        service.RegisterConsumable(C2, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        service.RegisterConsumable(C3, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        service.RegisterConsumable(C9, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1)));
        return new Fixture(service, dispatching, devices, stations, events);
    }

    private static TransferPermissionRequested Permission(
        TransportId transport, string endpoint, TransferSide side, params ConsumableId[] cargo) =>
        new(EventMetadata.Start("test", new FixedTimeProvider()), transport, ConsumablesService.Requester,
            cargo.Select(c => c.Value).ToArray(), endpoint, side);

    // ---- 搬送の許可 ----

    [Fact]
    public async Task ステーションで積み込む許可をステーションに出す()
    {
        var f = Setup();

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1, C2), None);

        var grant = Assert.Single(f.Stations.Grants);
        Assert.Equal((Station, Transport1, TransferSide.Load), (grant.Station, grant.Transport, grant.Side));
        Assert.Equal([C1, C2], grant.Cargo);
    }

    [Fact]
    public async Task 装置で降ろす許可には空いているうち番号が一番小さいスロットを入れる()
    {
        // ストッカー1のスロット1は C-9 がふさいでいる
        var f = Setup();

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, C1, C2), None);

        var grant = Assert.Single(f.Devices.Grants);
        Assert.Equal([new CargoSlot(C1, new SlotRef(1, 2)), new CargoSlot(C2, new SlotRef(2, 1))], grant.Cargo);
    }

    [Fact]
    public async Task 入れるスロットは優先順位の順にし設定していないスロットはそのあとにする()
    {
        // ストッカー1のスロット1は C-9 がふさいでいる。空きは 1-2、2-1、2-2
        var f = Setup(new Dictionary<SlotRef, int> { [new SlotRef(2, 2)] = 1, [new SlotRef(1, 2)] = 2 });

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, C1, C2, C3), None);

        Assert.Equal(
            [new CargoSlot(C1, new SlotRef(2, 2)), new CargoSlot(C2, new SlotRef(1, 2)), new CargoSlot(C3, new SlotRef(2, 1))],
            Assert.Single(f.Devices.Grants).Cargo);
    }

    [Theory]
    [InlineData(1, 3, 1)] // ないスロット
    [InlineData(3, 1, 1)] // ないストッカー
    [InlineData(1, 1, 0)] // 順位が 1 より小さい
    public void 入れるスロットの優先順位はあるスロットに1以上で付ける(int stocker, int slot, int rank)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2, 2]) { SlotRanks = new Dictionary<SlotRef, int> { [new SlotRef(stocker, slot)] = rank } });
    }

    [Fact]
    public async Task 入れ先に決めたスロットは次の割り当てで使わない()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, C1), None);

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport2, Endpoints.Device(Device), TransferSide.Unload, C2), None);

        Assert.Equal([new CargoSlot(C2, new SlotRef(2, 1))], f.Devices.Grants[^1].Cargo);
    }

    [Fact]
    public async Task 装置で回収する許可には取り出すスロットを入れる()
    {
        var f = Setup();

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, C9), None);

        Assert.Equal([new CargoSlot(C9, new SlotRef(1, 1))], Assert.Single(f.Devices.Grants).Cargo);
    }

    [Fact]
    public async Task 要求元が違う搬送の許可は扱わない()
    {
        var f = Setup();
        var other = Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1) with { Requester = "work" };

        await f.Service.OnTransferPermissionRequestedAsync(other, None);

        Assert.Empty(f.Stations.Grants);
    }

    [Fact]
    public async Task 空いているスロットが足りなければ許可を出さない()
    {
        var f = Setup();
        var many = Enumerable.Range(1, 4).Select(i => new ConsumableId($"N-{i}")).ToArray();
        foreach (var id in many)
        {
            f.Service.RegisterConsumable(id, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        }

        // 空いているのは 3 スロット
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, many), None);

        Assert.Empty(f.Devices.Grants);
        var refused = Assert.Single(f.Events.Published.OfType<TransferPermissionRefused>());
        Assert.Equal((Transport1, Device, TransferRefusalReason.NotEnoughFreeSlots), (refused.Transport, refused.Device, refused.Reason));
        Assert.Equal(many, refused.Consumables);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, many, None)); // 許可は出していない
    }

    [Fact]
    public async Task ストッカーにない消耗品は装置から回収できない()
    {
        var f = Setup();

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, C9, C1), None);

        Assert.Empty(f.Devices.Grants);
        var refused = Assert.Single(f.Events.Published.OfType<TransferPermissionRefused>());
        Assert.Equal((Transport1, Device, TransferRefusalReason.NotInStocker), (refused.Transport, refused.Device, refused.Reason));
        Assert.Equal([C1], refused.Consumables);
    }

    [Fact]
    public async Task 登録されていない消耗品は装置から回収できない()
    {
        var f = Setup();
        var unknown = new ConsumableId("C-X");

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, unknown), None);

        Assert.Empty(f.Devices.Grants);
        Assert.Equal([unknown], Assert.Single(f.Events.Published.OfType<TransferPermissionRefused>()).Consumables);
    }

    // ---- 許可を断ったあとの頼み直し（plan.md RP-1） ----

    [Fact]
    public async Task 断った許可は頼み直すと判断し直し許可できれば装置へ出して断った一覧から外す()
    {
        var f = Setup();
        var unknown = new ConsumableId("C-X");
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, unknown), None);
        var refused = Assert.Single(f.Service.RefusedTransfers());
        Assert.Equal((Transport1, Device, TransferRefusalReason.NotInStocker), (refused.Transport, refused.Device, refused.Reason));
        Assert.Equal([unknown], refused.Consumables);

        f.Service.RegisterConsumable(unknown, VarietyA, ConsumableKind.Peeler, ConsumableCondition.Used, new InStocker(Device, new SlotRef(2, 1))); // ユーザーが直した
        var result = await f.Service.RetryTransferPermissionAsync(Transport1, None);

        Assert.Equal(PermissionRetryResult.Granted, result);
        Assert.Single(f.Devices.Grants);
        Assert.Empty(f.Service.RefusedTransfers());
        Assert.Equal(PermissionRetryResult.NotRefused, await f.Service.RetryTransferPermissionAsync(Transport1, None)); // もう許可した
    }

    [Fact]
    public async Task 頼み直してまた断ったらわけを返し画面の通知は重ねない()
    {
        var f = Setup();
        var unknown = new ConsumableId("C-X");
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, unknown), None);

        var result = await f.Service.RetryTransferPermissionAsync(Transport1, None);

        var again = Assert.IsType<PermissionRefusedAgain>(result);
        Assert.Equal(TransferRefusalReason.NotInStocker, again.Reason);
        Assert.Equal([unknown], again.Consumables);
        Assert.Single(f.Events.Published.OfType<TransferPermissionRefused>());
        Assert.Empty(f.Devices.Grants);
        Assert.Single(f.Service.RefusedTransfers());
    }

    [Theory]
    [InlineData(TransferReadiness.SystemStopped)]
    [InlineData(TransferReadiness.Paused)]
    [InlineData(TransferReadiness.Interrupted)]
    public async Task 停止中と一時停止中と中断中は頼み直さずわけを返す(TransferReadiness readiness)
    {
        var f = Setup();
        var unknown = new ConsumableId("C-X");
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, unknown), None);
        f.Service.RegisterConsumable(unknown, VarietyA, ConsumableKind.Peeler, ConsumableCondition.Used, new InStocker(Device, new SlotRef(2, 1)));
        f.Dispatching.Readiness = readiness;

        var result = await f.Service.RetryTransferPermissionAsync(Transport1, None);

        Assert.Equal(readiness, Assert.IsType<PermissionNotNow>(result).Readiness);
        Assert.Empty(f.Devices.Grants);
        Assert.Single(f.Service.RefusedTransfers()); // まだ頼み直せる
    }

    [Fact]
    public async Task 断っていない搬送と取りやめた搬送は頼み直せない()
    {
        var f = Setup();
        var unknown = new ConsumableId("C-X");
        Assert.Equal(PermissionRetryResult.NotRefused, await f.Service.RetryTransferPermissionAsync(Transport1, None));
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, unknown), None);

        await f.Service.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.Start("test", new FixedTimeProvider()), Transport1, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: false), None);

        Assert.Equal(PermissionRetryResult.NotRefused, await f.Service.RetryTransferPermissionAsync(Transport1, None));
        Assert.Empty(f.Service.RefusedTransfers());
    }

    [Fact]
    public void 登録されていない消耗品は参照できない()
    {
        var f = Setup();

        Assert.Throws<InvalidOperationException>(() => f.Service.GetConsumable(new ConsumableId("C-X")));
    }

    // ---- 受け渡しの途中で中断した搬送の取りやめ ----

    private static TransportCanceled Canceled(TransportId transport, bool cargoLost, string requester = ConsumablesService.Requester) =>
        new(EventMetadata.Start("test", new FixedTimeProvider()), transport, requester, new Traffic.Contracts.AgvSerialNumber("AG0001"), Loaded: false, cargoLost);

    [Fact]
    public async Task 受け渡しの途中で取りやめた搬送の消耗品は所在不明にして受け渡しの許可を打ち切る()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, C9), None);

        await f.Service.OnTransportCanceledAsync(Canceled(Transport1, cargoLost: true), None);

        Assert.Equal(new LostLocation(), f.Service.GetConsumable(C9).Location);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C9], None)); // 許可は打ち切った
    }

    [Fact]
    public async Task 所在がわかっている取りやめでは消耗品をそのままにする()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1), None);

        await f.Service.OnTransportCanceledAsync(Canceled(Transport1, cargoLost: false), None);
        await f.Service.OnTransportCanceledAsync(Canceled(Transport1, cargoLost: true, requester: "work"), None);

        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(C1).Location);
    }

    // ---- 受け渡しの完了 ----

    [Fact]
    public async Task 積み込みの完了で所在をAGV内部にして配車に伝える()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1), None);

        var report = await f.Service.ReportTransferCompletedAsync(Transport1, [C1], None);

        Assert.False(report.HasMismatch);
        Assert.Equal(new OnAgv(Transport1), f.Service.GetConsumable(C1).Location);
        Assert.Equal([Transport1], f.Dispatching.TransferCompleted);
    }

    [Fact]
    public async Task 装置で降ろした完了で所在を受け渡し部にして入れ先のスロットを覚える()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Unload, C1), None);

        await f.Service.ReportTransferCompletedAsync(Transport1, [C1], None);

        Assert.Equal(new AtTransferUnit(Device, SlotHint.At(new SlotRef(1, 2))), f.Service.GetConsumable(C1).Location);
    }

    [Fact]
    public async Task ステーションで降ろした完了で所在をステーションにする()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, C9), None);
        await f.Service.ReportTransferCompletedAsync(Transport1, [C9], None);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Unload, C9), None);

        await f.Service.ReportTransferCompletedAsync(Transport1, [C9], None);

        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(C9).Location);
    }

    [Fact]
    public async Task 回収で取り出したスロットは空く()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Device(Device), TransferSide.Load, C9), None);
        await f.Service.ReportTransferCompletedAsync(Transport1, [C9], None);

        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport2, Endpoints.Device(Device), TransferSide.Unload, C1), None);

        Assert.Equal([new CargoSlot(C1, new SlotRef(1, 1))], f.Devices.Grants[^1].Cargo);
    }

    [Fact]
    public async Task 通知のIDが頼んだものと違ったら通知を正として所在を更新し食い違いを返す()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1, C2), None);

        var report = await f.Service.ReportTransferCompletedAsync(Transport1, [C1, C3], None);

        Assert.True(report.HasMismatch);
        Assert.Equal([C2], report.Missing);
        Assert.Equal([C3], report.Unexpected);
        Assert.Equal(new OnAgv(Transport1), f.Service.GetConsumable(C3).Location);
        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(C2).Location);
        Assert.Equal([Transport1], f.Dispatching.TransferCompleted);
        var mismatched = Assert.Single(f.Events.Published.OfType<TransferMismatched>());
        Assert.Equal(Transport1, mismatched.Transport);
        Assert.Equal([C2], mismatched.Missing);
        Assert.Equal([C3], mismatched.Unexpected);
        Assert.Empty(mismatched.UnknownIds);
    }

    [Fact]
    public async Task 通知のIDが頼んだものと同じなら食い違いを知らせない()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1), None);

        await f.Service.ReportTransferCompletedAsync(Transport1, [C1], None);

        Assert.Empty(f.Events.Published.OfType<TransferMismatched>());
    }

    [Fact]
    public async Task 知らない消耗品のIDが通知されたら食い違いとして返す()
    {
        var f = Setup();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Transport1, Endpoints.Station(Station), TransferSide.Load, C1), None);

        var report = await f.Service.ReportTransferCompletedAsync(Transport1, [C1, new ConsumableId("C-X")], None);

        Assert.Equal([new ConsumableId("C-X")], report.UnknownIds);
        Assert.True(report.HasMismatch);
        Assert.Equal([new ConsumableId("C-X")], Assert.Single(f.Events.Published.OfType<TransferMismatched>()).UnknownIds);
    }

    [Fact]
    public async Task 許可を出していない搬送の完了は受け付けない()
    {
        var f = Setup();

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C1], None));
    }

    // ---- 登録 ----

    [Fact]
    public void 同じ消耗品は二重に登録できない()
    {
        var f = Setup();

        Assert.Throws<InvalidOperationException>(() =>
            f.Service.RegisterConsumable(C1, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station)));
    }

    [Fact]
    public void キャリアに入る個数とプレートに載る個数は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CarrierCarriage(new CarrierTypeId("X"), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlateTypeSettings(new PlateTypeId("PL"), 0));
    }

    [Fact]
    public void 装置のストッカーのスロットの数は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2, 0]));
    }

    [Fact]
    public void 装置とステーションと加工の種類のIDは空にできない()
    {
        Assert.Throws<ArgumentException>(() => new DeviceSerialNumber(" "));
        Assert.Throws<ArgumentException>(() => new StationSerialNumber(""));
        Assert.Throws<ArgumentException>(() => new ProcessTypeId(" "));
        Assert.Equal("D1", Device.ToString());
        Assert.Equal("S1", Station.ToString());
        Assert.Equal("P", Process.ToString());
    }
}
