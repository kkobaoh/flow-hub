using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の構成のうち、装置とステーションを、動いている間に加える・変える・消すテスト。
/// </summary>
public class ConsumablesEquipmentConfigurationTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>公開中のマップの受け渡しパネル。</summary>
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("PD1"), new("PS1"), new("PD2"), new("PS2") };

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

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>保存を頼まれたものを、文で残す。</summary>
    private sealed class RecordingPersistence : IConsumablesPersistence
    {
        public List<string> Calls { get; } = [];

        public void SaveStockerSetting(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, IReadOnlyDictionary<int, PlatePlaceSetting> places) => Calls.Add($"setting {device}");

        public void AddExpectedArrival(ConsumableId consumable, VarietyId variety) => Calls.Add($"arrival+ {consumable}");

        public void RemoveExpectedArrival(ConsumableId consumable) => Calls.Add($"arrival- {consumable}");

        public void SaveProcessType(ProcessTypeId processType) => Calls.Add($"process {processType}");

        public void DeleteProcessType(ProcessTypeId processType) => Calls.Add($"process- {processType}");

        public void SaveKind(ConsumableKindSettings settings) => Calls.Add($"kind {settings.Kind}");

        public void SavePlateType(PlateTypeSettings settings) => Calls.Add($"plate {settings.Id}");

        public void DeletePlateType(PlateTypeId plateType) => Calls.Add($"plate- {plateType}");

        public void SaveVariety(VarietyId variety, ConsumableKind kind) => Calls.Add($"variety {variety}");

        public void SaveStationSelection(StationSelectionRule rule) => Calls.Add($"selection {rule}");

        public void SavePlateCarrier(CarrierTypeId carrier) => Calls.Add($"plate-carrier {carrier}");

        public void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number) => Calls.Add($"empty {station} {plateType} {count}");

        public void SavePlateRequest(PlateRequestRecord request) => Calls.Add($"plate-request {request.Id}");

        public void DeletePlateRequest(PlateRequestId request) => Calls.Add($"plate-request- {request}");

        public void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType) => Calls.Add($"placed {device} {place}");

        public void DeletePlacedPlate(DeviceSerialNumber device, int place) => Calls.Add($"placed- {device} {place}");

        public void SaveConsumable(StoredConsumable record)
        {
        }

        public void DeleteConsumable(ConsumableId id)
        {
        }

        public void SaveOutstandingReplenishment(VarietyId variety, int count)
        {
        }

        public void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason) => Calls.Add($"recovery {device} {place}");

        public void DeletePlateRecovery(DeviceSerialNumber device, int place) => Calls.Add($"recovery- {device} {place}");

        public void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since) => Calls.Add($"since {device} {place}");

        public void DeletePlateNeededSince(DeviceSerialNumber device, int place) => Calls.Add($"since- {device} {place}");

        public void SaveRefusedStation(StationSerialNumber station) => Calls.Add($"refused {station}");

        public void DeleteRefusedStation(StationSerialNumber station) => Calls.Add($"refused- {station}");

        public void DeleteVariety(VarietyId variety) => Calls.Add($"variety- {variety}");

        /// <summary>装置の保存と削除を、失敗させる。</summary>
        public bool FailOnDevice { get; set; }

        public void SaveDevice(DeviceLayout layout)
        {
            if (FailOnDevice)
            {
                throw new InvalidOperationException("保存できません。");
            }

            Calls.Add($"device {layout.Id} {layout.TransferPanel} {string.Join(",", layout.SlotsPerStocker)}");
        }

        public void DeleteDevice(DeviceSerialNumber device) => Calls.Add($"device- {device}");

        /// <summary>ステーションの保存を、失敗させる。</summary>
        public bool FailOnStation { get; set; }

        public void SaveStation(StationLayout layout)
        {
            if (FailOnStation)
            {
                throw new InvalidOperationException("保存できません。");
            }

            Calls.Add($"station {layout.Id} {layout.TransferPanel}");
        }

        public void DeleteStation(StationSerialNumber station) => Calls.Add($"station- {station}");
    }

    private sealed record Fixture(ConsumablesService Service, RecordingPersistence Saved, RecordingPublisher Events);

    /// <summary>装置 D1（受け渡しパネル PD1、ストッカー2つ、スロット 2 と 2）、ステーション S1（PS1）。品種 A は加工の種類 P。</summary>
    private static Fixture Setup()
    {
        var saved = new RecordingPersistence();
        var events = new RecordingPublisher();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), events, TimeProvider.System, saved);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("PD1"), SlotsPerStocker: [2, 2]));
        service.RegisterStation(new StationLayout(Station, new PanelId("PS1"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.Peeler);
        return new Fixture(service, saved, events);
    }

    private static DeviceLayout Layout(string id, string panel, params int[] slots) => new(new DeviceSerialNumber(id), new PanelId(panel), slots);

    private static Task<ManualEntryResult> PutAsync(Fixture f, string id, ConsumableLocation location) =>
        f.Service.RegisterManuallyAsync(new ConsumableId(id), VarietyA, ConsumableCondition.New, location, new OperatorName("tester"), None);

    // ---- 装置 ----

    [Fact]
    public async Task 装置を加えると保存し判断の対象になる()
    {
        var f = Setup();

        var result = await f.Service.AddDeviceAsync(Layout("D2", "PD2", 3), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["device D2 PD2 3"], f.Saved.Calls);
        Assert.Contains(new DeviceSerialNumber("D2"), f.Service.Devices);
        Assert.Equal(3, f.Service.EvaluateDevice(new DeviceSerialNumber("D2")).FreeSlots);
        Assert.Single(f.Events.Published.OfType<StockChanged>());
    }

    [Fact]
    public async Task 同じIDの装置は加えるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddDeviceAsync(Layout("D1", "PD2", 3), Panels, None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task マップの受け渡しパネルでないかほかが使っているパネルは断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.PanelUnavailable, await f.Service.AddDeviceAsync(Layout("D2", "N1", 3), Panels, None));
        Assert.Equal(ConfigurationChangeResult.PanelUnavailable, await f.Service.AddDeviceAsync(Layout("D2", "PS1", 3), Panels, None));
        Assert.Equal(ConfigurationChangeResult.PanelUnavailable, await f.Service.UpdateStationAsync(new StationLayout(Station, new PanelId("PD1"), [ConsumableKind.Peeler]), Panels, None));
        Assert.Equal(ConfigurationChangeResult.PanelUnavailable, await f.Service.UpdateDeviceAsync(Layout("D1", "PS1", 2, 2), Panels, None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task ストッカーもプレートの置き場所もない装置も加えられる()
    {
        // ワークだけを扱う装置（docs/domain.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddDeviceAsync(Layout("D2", "PD2"), Panels, None));

        Assert.Empty(f.Service.ReadConfiguration().Devices.Single(d => d.Device.Value == "D2").SlotsPerStocker);
    }

    // ---- 装置の登録（Equipment）へ書く ----

    private static readonly DeviceSerialNumber Dr1 = new("DR0001");

    /// <summary>装置の登録（Equipment）につないだ消耗品の管理。登録には、まだ何もない。ステーション S1（PS1）がある。</summary>
    private static (ConsumablesService Service, IDeviceRegistry Registry, RecordingPersistence Saved) SetupWithRegistry()
    {
        var registry = InMemoryEquipment.Create();
        var saved = new RecordingPersistence();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), new RecordingPublisher(), TimeProvider.System, saved, deviceRegistry: registry);
        service.RegisterStation(new StationLayout(Station, new PanelId("PS1"), [ConsumableKind.Peeler]));
        return (service, registry, saved);
    }

    private static DeviceRegistration Registered(IDeviceRegistry registry, DeviceSerialNumber device) =>
        Assert.IsType<RegisteredDevice>(registry.Find(device)).Registration;

    [Fact]
    public async Task 装置を加えると登録にも書き装置の種類はシリアルナンバーの先頭の2文字にする()
    {
        var (service, registry, _) = SetupWithRegistry();

        var result = await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(new DeviceRegistration(Dr1, new PanelId("PD1"), new DeviceKind("DR")), Registered(registry, Dr1));
    }

    [Fact]
    public async Task 装置の種類を入れたらその種類で登録する()
    {
        var (service, registry, _) = SetupWithRegistry();

        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), new DeviceKind("ダイサー"), Panels, None);

        Assert.Equal(new DeviceKind("ダイサー"), Registered(registry, Dr1).Kind);
    }

    [Fact]
    public async Task 形が違うシリアルナンバーの装置は装置の種類を入れなければ加えられない()
    {
        var (service, registry, _) = SetupWithRegistry();
        var odd = new DeviceSerialNumber("1号機");

        Assert.Equal(ConfigurationChangeResult.KindRequired, await service.AddDeviceAsync(new DeviceLayout(odd, new PanelId("PD1"), [2]), Panels, None));
        Assert.IsType<UnknownDevice>(registry.Find(odd));
        Assert.Empty(service.ReadConfiguration().Devices);

        Assert.Equal(ConfigurationChangeResult.Saved, await service.AddDeviceAsync(new DeviceLayout(odd, new PanelId("PD1"), [2]), new DeviceKind("研削"), Panels, None));
        Assert.Equal(new DeviceKind("研削"), Registered(registry, odd).Kind);
    }

    [Fact]
    public async Task 装置を変えると登録の受け渡しパネルも変え装置の種類は入れなければそのままにする()
    {
        var (service, registry, _) = SetupWithRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), new DeviceKind("ダイサー"), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD2"), [3]), Panels, None));
        Assert.Equal(new DeviceRegistration(Dr1, new PanelId("PD2"), new DeviceKind("ダイサー")), Registered(registry, Dr1));

        Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD2"), [3]), new DeviceKind("研削"), Panels, None));
        Assert.Equal(new DeviceKind("研削"), Registered(registry, Dr1).Kind);
    }

    [Fact]
    public async Task 装置を消すと登録からも消す()
    {
        var (service, registry, _) = SetupWithRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteDeviceAsync(Dr1, None));

        Assert.IsType<UnknownDevice>(registry.Find(Dr1));
    }

    [Fact]
    public async Task ほかに使っている相手がいる装置は消すのを断り消耗品の設定も消さない()
    {
        var (service, registry, saved) = SetupWithRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);
        await registry.HoldAsync(Dr1, new EquipmentHolder("works"), None);

        Assert.Equal(ConfigurationChangeResult.InUse, await service.DeleteDeviceAsync(Dr1, None));

        Assert.Single(service.ReadConfiguration().Devices);
        Assert.DoesNotContain($"device- {Dr1}", saved.Calls);
        Assert.IsType<RegisteredDevice>(registry.Find(Dr1));
    }

    [Fact]
    public async Task 消耗品の設定を保存できなかったら登録を取り消して失敗を伝える()
    {
        var (service, registry, saved) = SetupWithRegistry();
        saved.FailOnDevice = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None));

        Assert.IsType<UnknownDevice>(registry.Find(Dr1));
        Assert.Empty(service.ReadConfiguration().Devices);
    }

    [Fact]
    public async Task 変えるときに消耗品の設定を保存できなかったら登録をもとに戻す()
    {
        var (service, registry, saved) = SetupWithRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);
        saved.FailOnDevice = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD2"), [3]), new DeviceKind("研削"), Panels, None));

        Assert.Equal(new DeviceRegistration(Dr1, new PanelId("PD1"), new DeviceKind("DR")), Registered(registry, Dr1));
        Assert.Equal(new PanelId("PD1"), service.ReadConfiguration().Devices.Single().TransferPanel);
    }

    /// <summary>装置の登録の窓口。決めた呼び出しから、失敗させる（取り消しの失敗を作るため）。</summary>
    private sealed class FailingRegistry(IDeviceRegistry inner) : IDeviceRegistry
    {
        public bool FailRemove { get; set; }

        /// <summary>この回数だけ変えたら、あとの変更を失敗させる。</summary>
        public int UpdatesBeforeFailure { get; set; } = int.MaxValue;

        public IReadOnlyList<DeviceRegistration> ListDevices() => inner.ListDevices();

        public DeviceLookup Find(DeviceSerialNumber device) => inner.Find(device);

        public Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) =>
            inner.AddAsync(device, availablePanels, cancellationToken);

        public Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
        {
            if (UpdatesBeforeFailure-- <= 0)
            {
                throw new IOException("登録を変えられません。");
            }

            return inner.UpdateAsync(device, availablePanels, cancellationToken);
        }

        public Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken) =>
            FailRemove ? throw new IOException("登録から消せません。") : inner.RemoveAsync(device, cancellationToken);

        public Task<RegistrationResult> HoldAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) =>
            inner.HoldAsync(device, holder, cancellationToken);

        public Task<RegistrationResult> ReleaseAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) =>
            inner.ReleaseAsync(device, holder, cancellationToken);

        public Task SetKindGroupsAsync(EquipmentHolder holder, IReadOnlyList<DeviceKindGroup> groups, CancellationToken cancellationToken) =>
            inner.SetKindGroupsAsync(holder, groups, cancellationToken);

        public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind) => inner.KindConflicts(device, kind);
    }

    private static (ConsumablesService Service, FailingRegistry Registry, RecordingPersistence Saved, RecordingPublisher Events) SetupWithFailingRegistry()
    {
        var registry = new FailingRegistry(InMemoryEquipment.Create());
        var saved = new RecordingPersistence();
        var events = new RecordingPublisher();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), events, TimeProvider.System, saved, deviceRegistry: registry);
        return (service, registry, saved, events);
    }

    [Fact]
    public async Task 加えるときに登録の取り消しにも失敗したら消耗品の設定のない装置として残ったことを知らせる()
    {
        var (service, registry, saved, events) = SetupWithFailingRegistry();
        saved.FailOnDevice = true;
        registry.FailRemove = true;

        var failure = await Assert.ThrowsAsync<AggregateException>(() => service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None));

        Assert.Collection(failure.InnerExceptions, e => Assert.IsType<InvalidOperationException>(e), e => Assert.IsType<IOException>(e));
        Assert.IsType<RegisteredDevice>(registry.Find(Dr1));
        var diverged = Assert.Single(events.Published.OfType<DeviceRegistrationDiverged>());
        Assert.Equal((Dr1, RegistrationDivergence.AddedWithoutSettings), (diverged.Device, diverged.Divergence));
    }

    [Fact]
    public async Task 変えるときに登録を戻すのにも失敗したら登録だけが変わったことを知らせる()
    {
        var (service, registry, saved, events) = SetupWithFailingRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);
        saved.FailOnDevice = true;
        registry.UpdatesBeforeFailure = 1;

        await Assert.ThrowsAsync<AggregateException>(() => service.UpdateDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD2"), [3]), Panels, None));

        var diverged = Assert.Single(events.Published.OfType<DeviceRegistrationDiverged>());
        Assert.Equal((Dr1, RegistrationDivergence.ChangedWithoutSettings), (diverged.Device, diverged.Divergence));
    }

    [Fact]
    public async Task 消すときに登録から消せなかったら登録だけが残ったことを知らせ在庫の判断もやり直す()
    {
        var (service, registry, _, events) = SetupWithFailingRegistry();
        await service.AddDeviceAsync(new DeviceLayout(Dr1, new PanelId("PD1"), [2]), Panels, None);
        registry.FailRemove = true;
        events.Published.Clear();

        await Assert.ThrowsAsync<IOException>(() => service.DeleteDeviceAsync(Dr1, None));

        Assert.Empty(service.ReadConfiguration().Devices);
        var diverged = Assert.Single(events.Published.OfType<DeviceRegistrationDiverged>());
        Assert.Equal((Dr1, RegistrationDivergence.RemovedSettingsOnly), (diverged.Device, diverged.Divergence));
        Assert.Single(events.Published.OfType<StockChanged>());
    }

    // ---- ステーションの登録（Equipment）へ書く ----

    private static readonly StationSerialNumber St1 = new("ST0001");

    /// <summary>ステーションの登録の窓口。決めた呼び出しから、失敗させる（取り消しの失敗を作るため）。</summary>
    private sealed class FailingStationRegistry(IStationRegistry inner) : IStationRegistry
    {
        public bool FailRemove { get; set; }

        /// <summary>この回数だけ変えたら、あとの変更を失敗させる。</summary>
        public int UpdatesBeforeFailure { get; set; } = int.MaxValue;

        public IReadOnlyList<StationRegistration> ListStations() => inner.ListStations();

        public StationLookup Find(StationSerialNumber station) => inner.Find(station);

        public Task<RegistrationResult> AddAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) =>
            inner.AddAsync(station, availablePanels, cancellationToken);

        public Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
        {
            if (UpdatesBeforeFailure-- <= 0)
            {
                throw new IOException("登録を変えられません。");
            }

            return inner.UpdateAsync(station, availablePanels, cancellationToken);
        }

        public Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken) =>
            FailRemove ? throw new IOException("登録から消せません。") : inner.RemoveAsync(station, cancellationToken);
    }

    /// <summary>ステーションの登録（Equipment）につないだ消耗品の管理。登録には、まだ何もない。</summary>
    private static (ConsumablesService Service, FailingStationRegistry Registry, RecordingPersistence Saved, RecordingPublisher Events) SetupWithStationRegistry()
    {
        var registry = new FailingStationRegistry(InMemoryEquipment.Create());
        var saved = new RecordingPersistence();
        var events = new RecordingPublisher();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), new IgnoringReplenishment(), events, TimeProvider.System, saved, stationRegistry: registry);
        return (service, registry, saved, events);
    }

    private static StationLayout StationAt(string panel) => new(St1, new PanelId(panel), [ConsumableKind.Peeler]);

    [Fact]
    public async Task ステーションを加える変える消すと登録にも書く()
    {
        var (service, registry, _, _) = SetupWithStationRegistry();

        Assert.Equal(ConfigurationChangeResult.Saved, await service.AddStationAsync(StationAt("PS1"), Panels, None));
        Assert.Equal(new StationRegistration(St1, new PanelId("PS1")), Assert.IsType<RegisteredStation>(registry.Find(St1)).Registration);

        Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateStationAsync(StationAt("PS2"), Panels, None));
        Assert.Equal(new StationRegistration(St1, new PanelId("PS2")), Assert.IsType<RegisteredStation>(registry.Find(St1)).Registration);

        Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteStationAsync(St1, None));
        Assert.IsType<UnknownStation>(registry.Find(St1));
    }

    [Fact]
    public async Task ステーションの消耗品の設定を保存できなかったら登録を取り消すかもとに戻す()
    {
        var (service, registry, saved, _) = SetupWithStationRegistry();
        saved.FailOnStation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddStationAsync(StationAt("PS1"), Panels, None));
        Assert.IsType<UnknownStation>(registry.Find(St1));

        saved.FailOnStation = false;
        await service.AddStationAsync(StationAt("PS1"), Panels, None);
        saved.FailOnStation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateStationAsync(StationAt("PS2"), Panels, None));
        Assert.Equal(new StationRegistration(St1, new PanelId("PS1")), Assert.IsType<RegisteredStation>(registry.Find(St1)).Registration);
        Assert.Equal(new PanelId("PS1"), service.ReadConfiguration().Stations.Single().TransferPanel);
    }

    [Fact]
    public async Task ステーションの登録を戻せなかったらずれ方を知らせる()
    {
        var (service, registry, saved, events) = SetupWithStationRegistry();
        saved.FailOnStation = true;
        registry.FailRemove = true;
        await Assert.ThrowsAsync<AggregateException>(() => service.AddStationAsync(StationAt("PS1"), Panels, None));

        registry.FailRemove = false;
        await registry.RemoveAsync(St1, None);
        saved.FailOnStation = false;
        await service.AddStationAsync(StationAt("PS1"), Panels, None);
        saved.FailOnStation = true;
        registry.UpdatesBeforeFailure = 1;
        await Assert.ThrowsAsync<AggregateException>(() => service.UpdateStationAsync(StationAt("PS2"), Panels, None));

        registry.FailRemove = true;
        await Assert.ThrowsAsync<IOException>(() => service.DeleteStationAsync(St1, None));

        Assert.Equal(
            [RegistrationDivergence.AddedWithoutSettings, RegistrationDivergence.ChangedWithoutSettings, RegistrationDivergence.RemovedSettingsOnly],
            events.Published.OfType<StationRegistrationDiverged>().Select(e => e.Divergence));
        Assert.All(events.Published.OfType<StationRegistrationDiverged>(), e => Assert.Equal(St1, e.Station));
    }

    [Fact]
    public async Task 使われていない装置は受け渡しパネルとスロットの数を変えられる()
    {
        var f = Setup();

        var result = await f.Service.UpdateDeviceAsync(Layout("D1", "PD2", 3), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["device D1 PD2 3"], f.Saved.Calls);
        Assert.Equal(new PanelId("PD2"), f.Service.DeviceEndpoint(Device).Panel);
    }

    [Fact]
    public async Task 登録していない装置は変えるのも消すのも断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateDeviceAsync(Layout("D9", "PD2", 1), Panels, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteDeviceAsync(new DeviceSerialNumber("D9"), None));
    }

    [Fact]
    public async Task 消耗品のある装置は受け渡しパネルを変えるのも消すのも断るがスロットは増やせる()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await PutAsync(f, "C1", new InStocker(Device, new SlotRef(1, 1))));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateDeviceAsync(Layout("D1", "PD2", 2, 2), Panels, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteDeviceAsync(Device, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 2, 3), Panels, None));
        Assert.Equal(["device D1 PD1 2,3"], f.Saved.Calls);
    }

    [Fact]
    public async Task 届ける予約か指名のある装置は使われているものとして消すのを断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await PutAsync(f, "C1", new AtStation(Station)));
        Assert.Equal(ManualEntryResult.Saved, await PutAsync(f, "C2", new AtStation(Station)));

        f.Service.ReserveForDelivery(Device, [new ConsumableId("C1")]);
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteDeviceAsync(Device, None));
        f.Service.ReleaseReservations([new ConsumableId("C1")]);

        Assert.Equal(DesignationResult.Designated, f.Service.Designate(Device, new ConsumableId("C2"), new OperatorName("tester")));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteDeviceAsync(Device, None));
        f.Service.CancelDesignation(new ConsumableId("C2"), new OperatorName("tester"));

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteDeviceAsync(Device, None));
    }

    [Fact]
    public async Task 加工中の消耗品の元のスロットがあるストッカーは減らせない()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await PutAsync(f, "C1", new InStocker(Device, new SlotRef(2, 2))));
        await f.Service.ReportTakenIntoProcessingAsync(Device, new ConsumableId("C1"), None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.SlotsOccupied, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 2, 1), Panels, None));
        Assert.Equal(ConfigurationChangeResult.SlotsOccupied, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 2), Panels, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 1, 2), Panels, None));
    }

    [Fact]
    public async Task スロットを減らしてストッカーの設定の合計を下回るときは断る()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 3 }, None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.ExceedsStockerSetting, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 2), Panels, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateDeviceAsync(Layout("D1", "PD1", 3), Panels, None));
    }

    [Fact]
    public async Task 装置を消すとストッカーの設定も消え判断の対象から外れる()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteDeviceAsync(Device, None));

        Assert.Equal(["device- D1"], f.Saved.Calls);
        Assert.Empty(f.Service.Devices);
        Assert.False(f.Service.ReadConfiguration().Varieties.Single().InUse);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddDeviceAsync(Layout("D2", "PD1", 1), Panels, None)); // パネルが空いた
    }

    // ---- ステーション ----

    [Fact]
    public async Task ステーションは何台でも加えられる()
    {
        var f = Setup();

        var result = await f.Service.AddStationAsync(new StationLayout(new StationSerialNumber("S2"), new PanelId("PS2"), [ConsumableKind.Peeler]), Panels, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal([Station, new StationSerialNumber("S2")], f.Service.Stations);
    }

    [Fact]
    public async Task 使われていないステーションは受け渡しパネルを変えて消して加え直せる()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateStationAsync(new StationLayout(Station, new PanelId("PS2"), [ConsumableKind.Peeler]), Panels, None));
        Assert.Equal(new PanelId("PS2"), f.Service.StationEndpoint(Station).Panel);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteStationAsync(Station, None));
        Assert.Empty(f.Service.Stations);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddStationAsync(new StationLayout(new StationSerialNumber("S2"), new PanelId("PS1"), [ConsumableKind.Peeler]), Panels, None));

        Assert.Equal(["station S1 PS2", "station- S1", "station S2 PS1"], f.Saved.Calls);
    }

    [Fact]
    public async Task 消耗品か届ける予約のあるステーションは受け渡しパネルを変えるのも消すのも断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await PutAsync(f, "C1", new AtStation(Station)));

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateStationAsync(new StationLayout(Station, new PanelId("PS2"), [ConsumableKind.Peeler]), Panels, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteStationAsync(Station, None));

        // 装置のストッカーへ移し、回収の予約が残っているあいだも、運び先のステーションは使われている
        Assert.Equal(ManualEntryResult.Saved, await f.Service.EditManuallyAsync(new ConsumableId("C1"), VarietyA, ConsumableCondition.Used, new InStocker(Device, new SlotRef(1, 1)), new OperatorName("tester"), None));
        f.Service.ReserveForRecovery([new ConsumableId("C1")]);
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteStationAsync(Station, None));
        f.Service.ReleaseReservations([new ConsumableId("C1")]);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteStationAsync(Station, None));
    }

    [Fact]
    public async Task 登録していないステーションは変えるのも消すのも断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateStationAsync(new StationLayout(new StationSerialNumber("S9"), new PanelId("PS2"), [ConsumableKind.Peeler]), Panels, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteStationAsync(new StationSerialNumber("S9"), None));
    }

    // ---- 読む ----

    [Fact]
    public async Task 構成を読むと装置とステーションの受け渡しパネルとふさがっているスロットと使われているかが出る()
    {
        var f = Setup();
        await f.Service.AddDeviceAsync(Layout("D2", "PD2", 1), Panels, None);
        await PutAsync(f, "C1", new InStocker(Device, new SlotRef(2, 1)));

        var configuration = f.Service.ReadConfiguration();

        Assert.Equal(["D1", "D2"], configuration.Devices.Select(d => d.Device.Value));
        var d1 = configuration.Devices[0];
        Assert.Equal(new PanelId("PD1"), d1.TransferPanel);
        Assert.Equal([2, 2], d1.SlotsPerStocker);
        Assert.Equal([new SlotRef(2, 1)], d1.OccupiedSlots);
        Assert.True(d1.InUse);
        Assert.False(configuration.Devices[1].InUse);
        Assert.Equal([new StationConfigurationView(Station, new PanelId("PS1"), InUse: false) { Kinds = [ConsumableKind.Peeler] }], configuration.Stations);
    }
}
