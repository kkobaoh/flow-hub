using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ステーションの扱える消耗品の種類のテスト（docs/domain.md「ステーション」）。
/// </summary>
public class ConsumablesStationKindTests
{
    private static readonly StationSerialNumber CutterStation = new("SC");
    private static readonly StationSerialNumber PeelerStation = new("SP");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly ProcessTypeId Peel = new("ピール");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly VarietyId StoneA = new("GA");
    private static readonly VarietyId PeelerA = new("PA");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("PSC"), new("PSP") };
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

    private sealed class NoStations : IStationGateway
    {
        public Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>カッターと砥石を扱うステーション SC と、ピーラーを扱うステーション SP。品種 CA はカッター、GA は砥石、PA はピーラー。</summary>
    private static ConsumablesService Setup()
    {
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), new IgnoringPublisher(), TimeProvider.System);
        service.RegisterStation(new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Grindstone, ConsumableKind.Cutter]));
        service.RegisterStation(new StationLayout(PeelerStation, new PanelId("PSP"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Cut);
        service.RegisterProcessType(Peel);
        service.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 5));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, Cut, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Grindstone, Cut, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Peel, new CarrierCarriage(new CarrierTypeId("X"), 1)));
        service.RegisterVariety(CutterA, ConsumableKind.Cutter);
        service.RegisterVariety(StoneA, ConsumableKind.Grindstone);
        service.RegisterVariety(PeelerA, ConsumableKind.Peeler);
        return service;
    }

    [Fact]
    public void 扱える消耗品の種類は1つ以上で運び方が同じものだけをコードで決めた順に持つ()
    {
        Assert.Throws<ArgumentException>(() => new StationLayout(CutterStation, new PanelId("PSC"), []));
        Assert.Throws<ArgumentException>(() => new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Cutter, ConsumableKind.Peeler]));

        var layout = new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Grindstone, ConsumableKind.Cutter, ConsumableKind.Grindstone]);

        Assert.Equal([ConsumableKind.Cutter, ConsumableKind.Grindstone], layout.Kinds);
        Assert.True(layout.Handles(ConsumableKind.Grindstone));
        Assert.False(layout.Handles(ConsumableKind.Peeler));
        Assert.Equal(new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Cutter, ConsumableKind.Grindstone]), layout);
    }

    [Fact]
    public void 構成に扱える消耗品の種類を出す()
    {
        var service = Setup();

        var stations = service.ReadConfiguration().Stations;

        Assert.Equal([ConsumableKind.Cutter, ConsumableKind.Grindstone], stations.Single(s => s.Station == CutterStation).Kinds);
        Assert.Equal([ConsumableKind.Peeler], stations.Single(s => s.Station == PeelerStation).Kinds);
    }

    [Fact]
    public async Task 外す種類のものがステーションにあれば変更を断りなければ変えられる()
    {
        var service = Setup();
        service.RegisterConsumable(new ConsumableId("C-1"), CutterA, ConsumableKind.Cutter, ConsumableCondition.New, new AtStation(CutterStation));

        var withoutCutter = await service.UpdateStationAsync(new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Grindstone]), Panels, None);
        var withoutStone = await service.UpdateStationAsync(new StationLayout(CutterStation, new PanelId("PSC"), [ConsumableKind.Cutter]), Panels, None);

        Assert.Equal(ConfigurationChangeResult.InUse, withoutCutter);
        Assert.Equal(ConfigurationChangeResult.Saved, withoutStone);
        Assert.Equal([ConsumableKind.Cutter], service.ReadConfiguration().Stations.Single(s => s.Station == CutterStation).Kinds);
    }

    [Fact]
    public async Task 扱えない種類の消耗品を読み取ったら受け付けて要確認にする()
    {
        var service = Setup();
        service.RegisterExpectedArrival(new ConsumableId("P-1"), PeelerA);
        service.RegisterExpectedArrival(new ConsumableId("C-1"), CutterA);
        service.RegisterConsumable(new ConsumableId("P-2"), PeelerA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(PeelerStation));

        await service.ReportReadAtStationAsync(CutterStation, new ConsumableId("P-1"), None);
        await service.ReportReadAtStationAsync(CutterStation, new ConsumableId("C-1"), None);
        await service.ReportReadAtStationAsync(CutterStation, new ConsumableId("P-2"), None);

        var p1 = service.GetConsumable(new ConsumableId("P-1"));
        Assert.Equal((new AtStation(CutterStation), NeedsCheckReason.UnhandledKind), (p1.Location, p1.Check));
        Assert.Equal(NeedsCheckReason.NotNeeded, service.GetConsumable(new ConsumableId("C-1")).Check);
        Assert.Equal(NeedsCheckReason.UnhandledKind, service.GetConsumable(new ConsumableId("P-2")).Check);
    }

    [Fact]
    public async Task ステーションの選び方は既定で装置から近い順で変えると構成に出る()
    {
        var service = Setup();
        Assert.Equal(StationSelectionRule.Nearest, service.ReadConfiguration().StationSelection);

        var result = await service.SetStationSelectionAsync(StationSelectionRule.Oldest, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(StationSelectionRule.Oldest, service.StationSelection);
        Assert.Equal(StationSelectionRule.Oldest, service.ReadConfiguration().StationSelection);
    }

    [Fact]
    public async Task 消耗品を出したステーションを覚えステーションにあるあいだと記録にないものはわからない()
    {
        var service = Setup();
        service.RegisterConsumable(new ConsumableId("P-1"), PeelerA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(PeelerStation));
        service.RegisterConsumable(new ConsumableId("P-2"), PeelerA, ConsumableKind.Peeler, ConsumableCondition.New, new AtStation(PeelerStation));
        var transport = new TransportId(1);
        await service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(EventMetadata.Start("test", TimeProvider.System), transport, ConsumablesService.Requester, ["P-1"], Endpoints.Station(PeelerStation), TransferSide.Load),
            None);

        await service.ReportTransferCompletedAsync(transport, [new ConsumableId("P-1")], None);

        Assert.Equal(ConsumableOrigin.From(PeelerStation), service.OriginOf(new ConsumableId("P-1")));
        Assert.Equal(ConsumableOrigin.Unknown, service.OriginOf(new ConsumableId("P-2")));
        Assert.Equal(ConsumableOrigin.Unknown, service.OriginOf(new ConsumableId("Z-9")));
    }

    [Fact]
    public async Task プレートを運ぶキャリアの種類は決めるまでなく決めたらキャリアの種類の候補にも入る()
    {
        var service = Setup();
        Assert.Equal(PlateCarrier.NotSet, service.ReadConfiguration().PlateCarrier);

        var result = await service.SetPlateCarrierAsync(new CarrierTypeId("plate-carrier"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("plate-carrier")), service.ReadConfiguration().PlateCarrier);
        Assert.Equal([new CarrierTypeId("X"), new CarrierTypeId("plate-carrier")], service.CarrierTypes);
    }

    [Fact]
    public async Task 空のプレートの枚数はステーションの知らせを正としプレートの種類ごとに出す()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");

        await service.ReportEmptyPlatesAsync(CutterStation, plate, 3, ReportNumbers.Next(), None);
        await service.ReportEmptyPlatesAsync(CutterStation, plate, 2, ReportNumbers.Next(), None);

        Assert.Equal(2, service.EmptyPlates(CutterStation, plate));
        Assert.Equal(0, service.EmptyPlates(PeelerStation, plate));
        Assert.Equal([new EmptyPlateCount(CutterStation, 2)], service.ReadConfiguration().PlateTypes.Single().EmptyPlates);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.ReportEmptyPlatesAsync(CutterStation, plate, -1, ReportNumbers.Next(), None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReportEmptyPlatesAsync(CutterStation, new PlateTypeId("NONE"), 1, ReportNumbers.Next(), None));
    }

    // ---- 空のプレートの知らせの番号 ----

    [Fact]
    public async Task 最後に受け入れた番号以下の空のプレートの知らせは捨てて何も変えない()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(CutterStation, plate, 3, EmptyPlatesReportNumber.From(5), None));
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(CutterStation, plate, 1, EmptyPlatesReportNumber.From(5), None)); // 重なった
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(CutterStation, plate, 1, EmptyPlatesReportNumber.From(4), None)); // 古い
        Assert.Equal(3, service.EmptyPlates(CutterStation, plate));

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(CutterStation, plate, 2, EmptyPlatesReportNumber.From(7), None)); // 飛んでもよい
        Assert.Equal(2, service.EmptyPlates(CutterStation, plate));
    }

    [Fact]
    public async Task 空のプレートの知らせの番号はステーションごとに数えプレートの種類はまたぐ()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");
        var other = new PlateTypeId("PL2");
        service.RegisterPlateType(new PlateTypeSettings(other, 5));
        await service.ReportEmptyPlatesAsync(CutterStation, plate, 3, EmptyPlatesReportNumber.From(5), None);

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(PeelerStation, plate, 1, EmptyPlatesReportNumber.From(1), None)); // 記録がなければ何番でも
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(CutterStation, other, 1, EmptyPlatesReportNumber.From(3), None));
        Assert.Equal(0, service.EmptyPlates(CutterStation, other));
    }

    [Fact]
    public async Task 振り直しの印の知らせはいつでも受け入れて次は何番でも受け入れる()
    {
        var service = Setup();
        var plate = new PlateTypeId("PL");
        await service.ReportEmptyPlatesAsync(CutterStation, plate, 3, EmptyPlatesReportNumber.From(5), None);

        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(CutterStation, plate, 1, EmptyPlatesReportNumber.Restart, None));
        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(CutterStation, plate, 2, EmptyPlatesReportNumber.From(1), None));
        Assert.Equal(EmptyPlatesReportResult.Accepted, await service.ReportEmptyPlatesAsync(CutterStation, plate, 4, EmptyPlatesReportNumber.Restart, None)); // 続いても受け入れる
        Assert.Equal(4, service.EmptyPlates(CutterStation, plate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void 空のプレートの知らせの番号は1以上か振り直しの印にする(long value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EmptyPlatesReportNumber.From(value));

    [Fact]
    public void 通信の負の1は振り直しの印にする() =>
        Assert.Same(EmptyPlatesReportNumber.Restart, EmptyPlatesReportNumber.From(-1));
}
