using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// プレートに載ったまま置く装置の、置き場所の枚数と、置き場所ごとのストッカーの設定のテスト（docs/domain.md「装置のストッカー」）。
/// </summary>
public class ConsumablesPlatePlaceTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly ProcessTypeId Peel = new("ピール");
    private static readonly PlateTypeId CutterPlate = new("カッター用");
    private static readonly PlateTypeId SmallPlate = new("小さいプレート");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly VarietyId CutterB = new("CB");
    private static readonly VarietyId StoneA = new("GA");
    private static readonly VarietyId PeelerA = new("PA");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("PD1"), new("PD2") };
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

    private sealed class RecordingUpstream : IUpstreamGateway
    {
        public Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken) => Task.CompletedTask;

        public List<(DeviceSerialNumber Device, VarietyId Variety)> SetupErrors { get; } = [];

        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken)
        {
            SetupErrors.Add((device, variety));
            return Task.CompletedTask;
        }
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private sealed record Fixture(ConsumablesService Service, RecordingUpstream Upstream);

    /// <summary>
    /// 装置 D1（スロット2つのストッカー1つと、プレートの置き場所2枚）。カッターと砥石はカット（カッター用プレート、5個）、ピーラーはピール。
    /// 品種 CA と CB はカッター、GA は砥石、PA はピーラー。
    /// </summary>
    private static Fixture Setup()
    {
        var upstream = new RecordingUpstream();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), upstream, new IgnoringPublisher(), TimeProvider.System);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("PD1"), [2], PlatePlaces: 2));
        service.RegisterProcessType(Cut);
        service.RegisterProcessType(Peel);
        service.RegisterPlateType(new PlateTypeSettings(CutterPlate, 5));
        service.RegisterPlateType(new PlateTypeSettings(SmallPlate, 2));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, Cut, new PlateCarriage(CutterPlate)));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Grindstone, Cut, new PlateCarriage(CutterPlate)));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Peel, new CarrierCarriage(new CarrierTypeId("X"), 1)));
        service.RegisterVariety(CutterA, ConsumableKind.Cutter);
        service.RegisterVariety(CutterB, ConsumableKind.Cutter);
        service.RegisterVariety(StoneA, ConsumableKind.Grindstone);
        service.RegisterVariety(PeelerA, ConsumableKind.Peeler);
        return new Fixture(service, upstream);
    }

    private static PlatePlaceSetting Place(params (VarietyId Variety, int Count)[] counts) =>
        new(counts.ToDictionary(c => c.Variety, c => c.Count));

    private static Task<StockerSettingResult> SetAsync(Fixture f, IReadOnlyDictionary<VarietyId, int> slots, IReadOnlyDictionary<int, PlatePlaceSetting> places) =>
        f.Service.SetStockerSettingAsync(Device, slots, new Dictionary<VarietyId, DevicePriority>(), places, None);

    private static Dictionary<VarietyId, int> NoSlots => [];

    private static DeviceStatus Status(Fixture f) => f.Service.ReadStatuses().Devices.Single(d => d.Device == Device);

    // ---- 装置の構成 ----

    [Fact]
    public async Task プレートの置き場所だけの装置を加えられ構成に置き場所の枚数を出す()
    {
        var f = Setup();
        var only = new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("PD2"), [], PlatePlaces: 3);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddDeviceAsync(only, Panels, None));

        var view = f.Service.ReadConfiguration().Devices.Single(d => d.Device == only.Id);
        Assert.Equal(3, view.PlatePlaces);
        Assert.Empty(view.SlotsPerStocker);
    }

    [Fact]
    public async Task ストッカーも置き場所もない装置は頼みの誤りにする()
    {
        var f = Setup();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Service.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("PD2"), []), Panels, None));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("PD2"), [1], PlatePlaces: -1));
    }

    [Fact]
    public async Task 置き場所を減らすと減った置き場所の設定も消える()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 2)), [2] = Place((CutterB, 3)) });

        var result = await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("PD1"), [2], PlatePlaces: 1), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal([1], Status(f).PlatePlaces.Select(p => p.Place));
        Assert.Equal([new PlaceCount(CutterA, 2)], Status(f).PlatePlaces[0].Counts);
    }

    // ---- 置き場所ごとの設定 ----

    [Fact]
    public async Task 置き場所ごとに品種と個数と優先度を設定し同じ品種を複数の置き場所に設定できる()
    {
        var f = Setup();
        var places = new Dictionary<int, PlatePlaceSetting>
        {
            [1] = Place((CutterB, 2), (CutterA, 3)) with { Priority = DevicePriority.Rank(1) },
            [2] = Place((CutterA, 5)),
        };

        var result = await SetAsync(f, new Dictionary<VarietyId, int> { [PeelerA] = 1 }, places);

        Assert.Equal(StockerSettingResult.Saved, result);
        var status = Status(f);
        Assert.Equal([new StockerLine(PeelerA, 1, 0)], status.Stocker);
        Assert.Equal(
            [
                new PlatePlaceLine(1, [new PlaceCount(CutterA, 3), new PlaceCount(CutterB, 2)]) { Priority = DevicePriority.Rank(1) },
                new PlatePlaceLine(2, [new PlaceCount(CutterA, 5)]),
            ],
            status.PlatePlaces);
    }

    [Fact]
    public void 設定していない置き場所も空の行として出す()
    {
        var f = Setup();

        Assert.Equal([new PlatePlaceLine(1, []), new PlatePlaceLine(2, [])], Status(f).PlatePlaces);
    }

    [Fact]
    public async Task 運び方の合わない品種は断る()
    {
        var f = Setup();

        Assert.Equal(StockerSettingResult.WrongCarriage, await SetAsync(f, new Dictionary<VarietyId, int> { [CutterA] = 1 }, new Dictionary<int, PlatePlaceSetting>()));
        Assert.Equal(StockerSettingResult.WrongCarriage, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((PeelerA, 1)) }));
        Assert.Empty(Status(f).Stocker);
    }

    [Fact]
    public async Task 一つの置き場所に違う消耗品の種類を混ぜるのは断る()
    {
        var f = Setup();

        var result = await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 1), (StoneA, 1)) });

        Assert.Equal(StockerSettingResult.MixedKinds, result);
        Assert.All(Status(f).PlatePlaces, p => Assert.Empty(p.Counts));
    }

    [Fact]
    public async Task 置き場所の個数の合計が一枚に載る個数を超えるのとない置き場所は断る()
    {
        var f = Setup();

        Assert.Equal(StockerSettingResult.ExceedsPlateCapacity, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 4), (CutterB, 2)) }));
        Assert.Equal(StockerSettingResult.Saved, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 3), (CutterB, 2)) }));
        Assert.Equal(StockerSettingResult.NoSuchPlace, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [3] = Place((CutterA, 1)) }));
        Assert.Equal(StockerSettingResult.NoSuchPlace, await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [0] = Place((CutterA, 1)) }));
    }

    [Fact]
    public async Task スロットだけの設定を変えても置き場所の設定は残る()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 2)) });

        Assert.Equal(StockerSettingResult.Saved, await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [PeelerA] = 2 }, None));

        Assert.Equal([new PlaceCount(CutterA, 2)], Status(f).PlatePlaces[0].Counts);
    }

    // ---- 構成の変更とのかかわり ----

    [Fact]
    public async Task 置き場所の設定にある品種は使われているので消耗品の種類を変えられず消せない()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 1)) });

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(CutterA, ConsumableKind.Grindstone, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(CutterA, None));
    }

    [Fact]
    public async Task 品種を消すと置き場所の設定の0個の行も消える()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 0), (CutterB, 1)) });

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(CutterA, None));

        Assert.Equal([new PlaceCount(CutterB, 1)], Status(f).PlatePlaces[0].Counts);
    }

    [Fact]
    public async Task 置き場所の設定が載る個数を超えることになるプレートの種類と消耗品の種類の変更は断る()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [1] = Place((CutterA, 3)) });

        Assert.Equal(ConfigurationChangeResult.ExceedsStockerSetting, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(CutterPlate, 2), None));
        Assert.Equal(ConfigurationChangeResult.ExceedsStockerSetting, await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Cutter, Cut, new PlateCarriage(SmallPlate)), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(CutterPlate, 3), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Grindstone, Cut, new PlateCarriage(SmallPlate)), None));
    }

    [Fact]
    public async Task 段取り替えでは置き場所の設定に1個以上あれば含まれている()
    {
        var f = Setup();
        await SetAsync(f, NoSlots, new Dictionary<int, PlatePlaceSetting> { [2] = Place((CutterA, 1), (CutterB, 0)) });

        await f.Service.ReportSetupRequestedAsync(Device, CutterA, None);
        await f.Service.ReportSetupRequestedAsync(Device, CutterB, None);

        Assert.Equal([(Device, CutterB)], f.Upstream.SetupErrors);
    }
}
