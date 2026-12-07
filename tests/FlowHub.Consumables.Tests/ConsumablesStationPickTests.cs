using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ステーションに出す消耗品を頼み、返った ID を確かめるテスト（docs/domain.md「搬送の優先度」。plan.md SP-1）。
/// </summary>
public class ConsumablesStationPickTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceSerialNumber OtherDevice = new("D2");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly StationSerialNumber OtherStation = new("S2");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");
    private static readonly ConsumableId B1 = new("B-1");
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class NoDispatching : IDispatchingService
    {
        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken) =>
            Task.FromResult(TravelDistance.Unreachable);

        public bool IsRunning => true;

        public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoDevices : IDeviceGateway
    {
        public Task GrantPlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>出す消耗品の頼みに、決めておいた ID を返す（Hang なら返さない、Fail なら失敗する）。</summary>
    private sealed class PickingStations : IStationGateway
    {
        public List<(StationSerialNumber Station, StationPickOrder Order)> Picks { get; } = [];

        public IReadOnlyList<ConsumableId> Answer { get; set; } = [];

        public bool Hang { get; set; }

        public bool Fail { get; set; }

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
        {
            Picks.Add((station, order));
            return Fail ? throw new TimeoutException("ステーションにつながらない")
                : Hang ? WaitForeverAsync(cancellationToken)
                : Task.FromResult(Answer);
        }

        private static async Task<IReadOnlyList<ConsumableId>> WaitForeverAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return [];
        }

        public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record Fixture(ConsumablesService Service, PickingStations Stations, EventRecorder Events, ManualTimeProvider Time);

    /// <summary>装置 D1・D2、ステーション S1・S2。S1 に A-1、A-2、A-3（品種 A）と B-1（品種 B）。</summary>
    private static Fixture Setup()
    {
        var stations = new PickingStations();
        var events = new EventRecorder();
        var time = new ManualTimeProvider(T0);
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), stations, new IgnoringReplenishment(), events, time);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterDevice(new DeviceLayout(OtherDevice, new PanelId("D2"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.Peeler]));
        service.RegisterStation(new StationLayout(OtherStation, new PanelId("S2"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("X"), 4)));
        service.RegisterVariety(VarietyA, ConsumableKind.Peeler);
        service.RegisterVariety(VarietyB, ConsumableKind.Peeler);
        foreach (var id in new[] { A1, A2, A3 })
        {
            service.RegisterConsumable(id, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        }

        service.RegisterConsumable(B1, VarietyB, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        return new Fixture(service, stations, events, time);
    }

    private static StationPickOrder Order(params (VarietyId Variety, int Count)[] counts) => new([.. counts.Select(c => new PickCount(c.Variety, c.Count))], []);

    [Fact]
    public async Task 品種ごとの個数と指名したものを頼み返った届けられるIDを返す()
    {
        var f = Setup();
        f.Service.Designate(Device, A3, new OperatorName("tester"));
        f.Stations.Answer = [A3, A1, B1];
        var order = new StationPickOrder([new PickCount(VarietyA, 2), new PickCount(VarietyB, 1)], [A3]);

        var result = await f.Service.PickAtStationAsync(Station, Device, order, None);

        Assert.Equal([(Station, order)], f.Stations.Picks);
        Assert.Equal(new StationPickResult([A3, A1, B1], []), result);
        Assert.Empty(f.Events.Published.OfType<StationPickFailed>());
    }

    [Fact]
    public async Task 届けられないIDか数が合わない品種はこの回は届けず知らせる()
    {
        var f = Setup();
        f.Service.ReserveForDelivery(OtherDevice, [A2]); // A-2 は、もう予約済み
        f.Stations.Answer = [A1, A2, B1];

        var result = await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 2), (VarietyB, 1)), None);

        Assert.Equal(new StationPickResult([B1], [VarietyA]), result);
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal((Station, StationPickProblem.Undeliverable, true), (failed.Station, failed.Problem, failed.FirstTime));
        Assert.Equal([VarietyA], failed.Varieties);
        Assert.Equal([A1, A2, B1], failed.Returned);

        f.Stations.Answer = [A1];
        Assert.Equal(new StationPickResult([], [VarietyA]), await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 2)), None)); // 数が合わない
        Assert.False(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime); // 画面で知らせるのは、うまくいくまで1回
    }

    [Fact]
    public async Task ほかのステーションのものや要確認のものや指名がほかの装置のものは届けられない()
    {
        var f = Setup();
        f.Service.RegisterConsumable(new ConsumableId("A-9"), VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(OtherStation));
        f.Service.Designate(OtherDevice, A3, new OperatorName("tester"));

        f.Stations.Answer = [new ConsumableId("A-9")];
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
        f.Stations.Answer = [A3];
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
        f.Stations.Answer = [new ConsumableId("X-1")]; // 記録にない
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
    }

    [Fact]
    public async Task 決まった時間のうちに返ってこなければすべての品種をこの回は届けず知らせ届いたらまた知らせられる()
    {
        var f = Setup();
        f.Stations.Hang = true;

        var picking = f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1), (VarietyB, 1)), None);
        Assert.False(picking.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(30));
        var result = await picking;

        Assert.Equal(new StationPickResult([], [VarietyA, VarietyB]), result);
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal((StationPickProblem.NoAnswer, true), (failed.Problem, failed.FirstTime));
        Assert.Empty(failed.Returned);

        f.Stations.Hang = false;
        f.Stations.Fail = true; // つながらないときも同じ
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        Assert.False(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime);

        f.Stations.Fail = false;
        f.Stations.Answer = [A1];
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None); // うまくいった
        f.Stations.Fail = true;
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        Assert.True(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime);
    }

    [Fact]
    public void 出してもらう個数は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PickCount(VarietyA, 0));
    }

    [Fact]
    public async Task 頼むときはそのステーションのもうほかの往復に予約した消耗品を除いてほしいIDとして添える()
    {
        var f = Setup();
        f.Service.ReserveForDelivery(OtherDevice, [A2, A1]);
        f.Stations.Answer = [A3];

        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);

        Assert.Equal([A1, A2], Assert.Single(f.Stations.Picks).Order.Excluded);
    }

    [Fact]
    public async Task 返ったIDを確かめ直して届けられる品種に予約を付け届けられなくなった品種は知らせる()
    {
        var f = Setup();
        var order = Order((VarietyA, 1), (VarietyB, 1));
        f.Service.ReserveForDelivery(OtherDevice, [B1]); // 返ったあとに、ほかが予約した

        var result = await f.Service.ReservePickedAsync(Station, Device, order, [A1, B1], None);

        Assert.Equal(new StationPickResult([A1], [VarietyB]), result);
        Assert.True(f.Service.GetStationStock(VarietyA).All(s => s.Consumable != A1)); // A-1 は予約した
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal(StationPickProblem.Undeliverable, failed.Problem);
        Assert.Equal([VarietyB], failed.Varieties);
    }
}
