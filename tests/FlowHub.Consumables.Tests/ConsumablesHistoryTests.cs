using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品のこれまでの動きを残すテスト（何を、いつ、だれが）。
/// </summary>
public class ConsumablesHistoryTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly OperatorName Alice = new("alice");
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class SettableTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>メモリーに残す。読むときは新しい順。</summary>
    private sealed class MemoryHistory : IConsumableHistoryStore
    {
        public List<ConsumableHistoryEntry> Entries { get; } = [];

        public void Append(IReadOnlyList<ConsumableHistoryEntry> entries) => Entries.AddRange(entries);

        public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take)
        {
            var mine = Entries.Where(e => e.Consumable == consumable).Reverse().ToArray();
            return new ConsumableHistoryPage(mine.Skip(skip).Take(take).ToArray(), mine.Length > skip + take);
        }

        public void DeleteOlderThan(DateTimeOffset cutoff) => Entries.RemoveAll(e => e.At < cutoff);
    }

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

        public Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoStations : IStationGateway
    {
        public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record Fixture(ConsumablesService Service, MemoryHistory History, SettableTimeProvider Clock)
    {
        public HistoryChange[] Changes() => [.. History.Entries.Select(e => e.Change)];
    }

    /// <summary>装置 D1（スロット3つ）と、ステーション S1。品種 A と B は加工の種類 P。</summary>
    private static Fixture Setup()
    {
        var history = new MemoryHistory();
        var clock = new SettableTimeProvider();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), new IgnoringPublisher(), clock, history: history);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.Peeler);
        service.RegisterVariety(VarietyB, ConsumableKind.Peeler);
        return new Fixture(service, history, clock);
    }

    [Fact]
    public async Task 入庫と出庫をシステムの外からと外へとして残す()
    {
        var f = Setup();
        f.Service.RegisterExpectedArrival(C1, VarietyA);

        await f.Service.ReportReadAtStationAsync(Station, C1, None);
        await f.Service.ReportShippedFromStationAsync(Station, C1, None);

        Assert.Equal<HistoryChange>(
            [new Moved(new OutsideSystem(), new InSystem(new AtStation(Station))), new Moved(new InSystem(new AtStation(Station)), new OutsideSystem())],
            f.Changes());
        Assert.All(f.History.Entries, e => Assert.Equal((C1, Start), (e.Consumable, e.At)));
    }

    [Fact]
    public async Task 加工部に取り込んだら所在と新品中古品の変化を残す()
    {
        var f = Setup();
        f.Service.RegisterConsumable(C1, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 2)));
        f.History.Entries.Clear();

        await f.Service.ReportTakenIntoProcessingAsync(Device, C1, None);

        Assert.Equal<HistoryChange>(
            [
                new Moved(new InSystem(new InStocker(Device, new SlotRef(1, 2))), new InSystem(new InProcessing(Device, ProcessingHome.AtSlot(new SlotRef(1, 2))))),
                new ConditionChanged(ConsumableCondition.New, ConsumableCondition.Used),
            ],
            f.Changes());
    }

    [Fact]
    public async Task 手入力の登録と修正と削除は操作した利用者と中身を残し修正で要確認が解けたことも残す()
    {
        var f = Setup();
        var slot = new InStocker(Device, new SlotRef(1, 1));
        await f.Service.ReportReadAtStationAsync(Station, C1, None); // 品種のわからない要確認として入庫
        f.History.Entries.Clear();

        await f.Service.EditManuallyAsync(C1, VarietyB, ConsumableCondition.Used, slot, Alice, None);
        await f.Service.DeleteManuallyAsync(C1, Alice, None);
        await f.Service.RegisterManuallyAsync(C1, VarietyA, ConsumableCondition.New, new AtStation(Station), Alice, None);

        Assert.Equal<HistoryChange>(
            [
                new ManuallyEdited(Alice, VarietyB, ConsumableCondition.Used, slot),
                new CheckResolved(),
                new ManuallyDeleted(Alice),
                new ManuallyRegistered(Alice, VarietyA, ConsumableCondition.New, new AtStation(Station)),
            ],
            f.Changes());
    }

    [Fact]
    public async Task ステーションでの修正と出庫の頼みは操作した利用者と一緒に残す()
    {
        var f = Setup();
        await f.Service.ReportReadAtStationAsync(Station, C1, None); // 品種のわからない要確認として入庫
        f.History.Entries.Clear();

        await f.Service.CorrectAtStationAsync(C1, VarietyA, ConsumableCondition.New, Alice, None);
        await f.Service.RequestShipmentAsync(C1, Alice, None);

        Assert.Equal<HistoryChange>(
            [new CorrectedAtStation(Alice, VarietyA, ConsumableCondition.New), new CheckResolved(), new ShipmentRequested(Alice)],
            f.Changes());
    }

    [Fact]
    public void 指名と指名の取り消しは装置と操作した利用者を残し取り消す指名がなければ残さない()
    {
        var f = Setup();
        f.Service.RegisterConsumable(C1, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        f.History.Entries.Clear();

        f.Service.Designate(Device, C1, Alice);
        f.Service.CancelDesignation(C1, Alice);
        f.Service.CancelDesignation(C1, Alice);

        Assert.Equal<HistoryChange>([new Designated(Alice, Device), new DesignationCanceled(Alice, Device)], f.Changes());
    }

    [Fact]
    public void 読むときは新しい順で残す期間より古い記録は消す()
    {
        var f = Setup();
        f.Service.RegisterConsumable(C1, VarietyA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(Station));
        f.Clock.Now = Start.AddDays(10);
        f.Service.Designate(Device, C1, Alice);
        f.Clock.Now = Start.AddDays(400);

        var before = f.Service.ReadHistory(C1, skip: 0, take: 1);
        f.Service.PurgeHistory(TimeSpan.FromDays(395));
        var after = f.Service.ReadHistory(C1, skip: 0, take: 10);

        Assert.Equal(new Designated(Alice, Device), Assert.Single(before.Entries).Change);
        Assert.True(before.HasMore);
        Assert.Equal(new Designated(Alice, Device), Assert.Single(after.Entries).Change); // 入庫（400日前）は消え、指名（390日前）は残る
    }
}
