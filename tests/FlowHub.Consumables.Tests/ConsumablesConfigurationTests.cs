using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定）を、動いている間に加える・変える・消すテスト。
/// </summary>
public class ConsumablesConfigurationTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly ProcessTypeId OtherProcess = new("Q");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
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

        public List<(VarietyId Variety, int Quantity)> Requests { get; } = [];

        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
        {
            Requests.Add((variety, quantity));
            return Task.CompletedTask;
        }

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => Task.CompletedTask;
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

        public void SaveStockerSetting(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, IReadOnlyDictionary<int, PlatePlaceSetting> places) =>
            Calls.Add($"setting {device} {string.Join(",", counts.OrderBy(p => p.Key.Value, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}");

        public void AddExpectedArrival(ConsumableId consumable, VarietyId variety) => Calls.Add($"arrival+ {consumable} {variety}");

        public void RemoveExpectedArrival(ConsumableId consumable) => Calls.Add($"arrival- {consumable}");

        public void SaveProcessType(ProcessTypeId processType) => Calls.Add($"process {processType}");

        public void DeleteProcessType(ProcessTypeId processType) => Calls.Add($"process- {processType}");

        public void SaveKind(ConsumableKindSettings settings) => Calls.Add($"kind {settings.Kind} {settings.ProcessType} {settings.Carriage switch
        {
            PlateCarriage plate => plate.Plate.Value,
            CarrierCarriage carrier => $"{carrier.Carrier} {carrier.Capacity}",
            _ => "?",
        }}");

        public void SavePlateType(PlateTypeSettings settings) => Calls.Add($"plate {settings.Id} {settings.Capacity}");

        public void DeletePlateType(PlateTypeId plateType) => Calls.Add($"plate- {plateType}");

        public void SaveVariety(VarietyId variety, ConsumableKind kind) => Calls.Add($"variety {variety} {kind}");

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

        public void SaveDevice(DeviceLayout layout) => Calls.Add($"device {layout.Id}");

        public void DeleteDevice(DeviceSerialNumber device) => Calls.Add($"device- {device}");

        public void SaveStation(StationLayout layout) => Calls.Add($"station {layout.Id}");

        public void DeleteStation(StationSerialNumber station) => Calls.Add($"station- {station}");
    }

    private sealed record Fixture(ConsumablesService Service, RecordingPersistence Saved, RecordingPublisher Events, RecordingUpstream Upstream);

    /// <summary>
    /// 装置 D1（スロット4つ）、ステーション S1、加工の種類 P と Q、プレートの種類 PL（4個）。
    /// ピーラーは P（キャリア X、2個）、カッターは Q（プレート PL）、砥石はまだ決めていない。品種 A、B はピーラー。
    /// </summary>
    private static Fixture Setup()
    {
        var saved = new RecordingPersistence();
        var events = new RecordingPublisher();
        var upstream = new RecordingUpstream();
        var service = new ConsumablesService(new NoDispatching(), new NoDevices(), new NoStations(), upstream, events, TimeProvider.System, saved);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [4]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.Peeler]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterProcessType(OtherProcess);
        service.RegisterPlateType(new PlateTypeSettings(new PlateTypeId("PL"), 4));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, OtherProcess, new PlateCarriage(new PlateTypeId("PL"))));
        service.RegisterVariety(VarietyA, ConsumableKind.Peeler);
        service.RegisterVariety(VarietyB, ConsumableKind.Peeler);
        return new Fixture(service, saved, events, upstream);
    }

    private static Task<ManualEntryResult> StockAsync(Fixture f, string id, VarietyId variety) =>
        f.Service.RegisterManuallyAsync(new ConsumableId(id), variety, ConsumableCondition.New, new AtStation(Station), new OperatorName("tester"), None);

    // ---- 加工の種類 ----

    [Fact]
    public async Task 加工の種類を加えると保存する()
    {
        var f = Setup();

        var result = await f.Service.AddProcessTypeAsync(new ProcessTypeId("R"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["process R"], f.Saved.Calls);
        Assert.Equal([Process, OtherProcess, new ProcessTypeId("R")], f.Service.ReadConfiguration().ProcessTypes);
        Assert.Single(f.Events.Published.OfType<StockChanged>());
    }

    [Fact]
    public async Task 同じ名前の加工の種類は加えるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddProcessTypeAsync(Process, None));
        Assert.Empty(f.Saved.Calls);
        Assert.Empty(f.Events.Published);
    }

    [Fact]
    public async Task 消耗品の種類を入れていない加工の種類は消せる()
    {
        var f = Setup();
        await f.Service.AddProcessTypeAsync(new ProcessTypeId("R"), None);

        var result = await f.Service.DeleteProcessTypeAsync(new ProcessTypeId("R"), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Contains("process- R", f.Saved.Calls);
        Assert.Equal([Process, OtherProcess], f.Service.ReadConfiguration().ProcessTypes);
    }

    [Fact]
    public async Task 消耗品の種類を入れた加工の種類は品種がなくても消すのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteProcessTypeAsync(OtherProcess, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteProcessTypeAsync(new ProcessTypeId("R"), None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 消耗品の種類 ----

    [Fact]
    public void 消耗品の種類はコードで決めた順にすべて出し決めていないものも出す()
    {
        var f = Setup();

        var kinds = f.Service.ReadConfiguration().Kinds;

        Assert.Equal([ConsumableKind.Cutter, ConsumableKind.Grindstone, ConsumableKind.Peeler], kinds.Select(k => k.Kind));
        Assert.Equal(KindSetup.NotSetUp, kinds.Single(k => k.Kind == ConsumableKind.Grindstone).Setup);
        var peeler = kinds.Single(k => k.Kind == ConsumableKind.Peeler);
        Assert.True(peeler.HasVarieties);
        Assert.Equal(Process, Assert.IsType<KindSetUp>(peeler.Setup).Settings.ProcessType);
        Assert.False(kinds.Single(k => k.Kind == ConsumableKind.Cutter).HasVarieties);
    }

    [Fact]
    public async Task まだ決めていない消耗品の種類を決めると品種を加えられるようになる()
    {
        var f = Setup();
        var settings = new ConsumableKindSettings(ConsumableKind.Grindstone, OtherProcess, new PlateCarriage(new PlateTypeId("PL")));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddVarietyAsync(new VarietyId("G"), ConsumableKind.Grindstone, None));

        var result = await f.Service.UpdateKindAsync(settings, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["kind grindstone Q PL"], f.Saved.Calls);
        Assert.Equal(settings, f.Service.SettingsOf(ConsumableKind.Grindstone));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddVarietyAsync(new VarietyId("G"), ConsumableKind.Grindstone, None));
    }

    [Fact]
    public async Task 品種のある消耗品の種類はキャリアの設定は変えられるが加工の種類は変えられない()
    {
        var f = Setup();

        var carrier = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Peeler, Process, new CarrierCarriage(new CarrierTypeId("Z"), 5)), None);
        var process = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Peeler, OtherProcess, new CarrierCarriage(new CarrierTypeId("Z"), 5)), None);

        Assert.Equal(ConfigurationChangeResult.Saved, carrier);
        Assert.Equal(ConfigurationChangeResult.InUse, process);
        Assert.Equal(["kind peeler P Z 5"], f.Saved.Calls);
        Assert.Equal(new CarrierCarriage(new CarrierTypeId("Z"), 5), f.Service.SettingsOf(ConsumableKind.Peeler).Carriage);
        Assert.Equal([new CarrierTypeId("Z")], f.Service.CarrierTypes);
    }

    [Fact]
    public async Task 品種のない消耗品の種類は加工の種類を変えられる()
    {
        var f = Setup();

        var result = await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Cutter, Process, new PlateCarriage(new PlateTypeId("PL"))), None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(Process, f.Service.SettingsOf(ConsumableKind.Cutter).ProcessType);
    }

    [Fact]
    public async Task 登録していない加工の種類やプレートの種類では消耗品の種類を決めるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateKindAsync(
            new ConsumableKindSettings(ConsumableKind.Grindstone, new ProcessTypeId("R"), new PlateCarriage(new PlateTypeId("PL"))), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateKindAsync(
            new ConsumableKindSettings(ConsumableKind.Grindstone, OtherProcess, new PlateCarriage(new PlateTypeId("NONE"))), None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(KindSetup.NotSetUp, f.Service.ReadConfiguration().Kinds.Single(k => k.Kind == ConsumableKind.Grindstone).Setup);
    }

    [Fact]
    public void 消耗品の種類の運び方に合わない設定は作れない()
    {
        Assert.Throws<ArgumentException>(() => new ConsumableKindSettings(ConsumableKind.Peeler, Process, new PlateCarriage(new PlateTypeId("PL"))));
        Assert.Throws<ArgumentException>(() => new ConsumableKindSettings(ConsumableKind.Cutter, Process, new CarrierCarriage(new CarrierTypeId("X"), 1)));
    }

    // ---- プレートの種類 ----

    [Fact]
    public async Task プレートの種類を加えて変えて使っていなければ消せる()
    {
        var f = Setup();
        var plate = new PlateTypeId("PL2");

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddPlateTypeAsync(new PlateTypeSettings(plate, 3), None));
        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddPlateTypeAsync(new PlateTypeSettings(plate, 9), None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(plate, 6), None));
        Assert.Equal(6, f.Service.ReadConfiguration().PlateTypes.Single(p => p.Settings.Id == plate).Settings.Capacity);
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeletePlateTypeAsync(plate, None));

        Assert.Equal(["plate PL2 3", "plate PL2 6", "plate- PL2"], f.Saved.Calls);
        Assert.DoesNotContain(f.Service.ReadConfiguration().PlateTypes, p => p.Settings.Id == plate);
    }

    [Fact]
    public async Task 消耗品の種類が使っているプレートの種類は消すのを断り兼用もできる()
    {
        var f = Setup();
        await f.Service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.Grindstone, OtherProcess, new PlateCarriage(new PlateTypeId("PL"))), None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeletePlateTypeAsync(new PlateTypeId("PL"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeletePlateTypeAsync(new PlateTypeId("NONE"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdatePlateTypeAsync(new PlateTypeSettings(new PlateTypeId("NONE"), 1), None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(
            [ConsumableKind.Cutter, ConsumableKind.Grindstone],
            f.Service.ReadConfiguration().PlateTypes.Single(p => p.Settings.Id == new PlateTypeId("PL")).UsedBy);
    }

    // ---- 品種 ----

    [Fact]
    public async Task 品種を加えると保存する()
    {
        var f = Setup();
        var variety = new VarietyId("C");

        var result = await f.Service.AddVarietyAsync(variety, ConsumableKind.Cutter, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Contains("variety C cutter", f.Saved.Calls);
        Assert.Equal(ConsumableKind.Cutter, f.Service.KindOf(variety));
        Assert.Single(f.Events.Published.OfType<StockChanged>());
    }

    [Fact]
    public async Task 同じ名前の品種と決めていない消耗品の種類の品種は加えるのを断る()
    {
        var f = Setup();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddVarietyAsync(VarietyA, ConsumableKind.Cutter, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddVarietyAsync(new VarietyId("C"), ConsumableKind.Grindstone, None));
        Assert.Empty(f.Saved.Calls);
        Assert.Equal(ConsumableKind.Peeler, f.Service.KindOf(VarietyA));
    }

    [Fact]
    public async Task 使われていない品種は消耗品の種類を変えられる()
    {
        var f = Setup();

        var result = await f.Service.UpdateVarietyAsync(VarietyB, ConsumableKind.Cutter, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(ConsumableKind.Cutter, f.Service.KindOf(VarietyB));
        Assert.Contains("variety B cutter", f.Saved.Calls);
    }

    [Fact]
    public async Task 消耗品の記録にある品種は消耗品の種類を変えるのも消すのも断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(VarietyA, ConsumableKind.Cutter, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(VarietyA, None));
        Assert.Equal(ConsumableKind.Peeler, f.Service.KindOf(VarietyA));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task ストッカーの設定で1個以上にしている品種は消耗品の種類を変えるのも消すのも断る()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, None);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.UpdateVarietyAsync(VarietyA, ConsumableKind.Cutter, None));
        Assert.Equal(ConfigurationChangeResult.InUse, await f.Service.DeleteVarietyAsync(VarietyA, None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task ストッカーの設定で0個の品種は使っていない扱いで消すと設定の0の行も消える()
    {
        var f = Setup();
        await f.Service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 0, [VarietyB] = 2 }, None);
        f.Saved.Calls.Clear();

        var result = await f.Service.DeleteVarietyAsync(VarietyA, None);

        Assert.Equal(ConfigurationChangeResult.Saved, result);
        Assert.Equal(["variety- A"], f.Saved.Calls);
        var configuration = f.Service.ReadConfiguration();
        Assert.DoesNotContain(configuration.Varieties, v => v.Variety == VarietyA);
        Assert.Equal([new StockerLine(VarietyB, 2, 0)], f.Service.ReadStatuses().Devices.Single().Stocker);
    }

    [Fact]
    public async Task 品種を消すと入庫の予定も一緒に消えそのIDは未登録として入庫する()
    {
        var f = Setup();
        f.Service.RegisterExpectedArrival(new ConsumableId("C9"), VarietyB);
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(VarietyB, None));
        Assert.Equal(["variety- B"], f.Saved.Calls);

        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId("C9"), None);
        var view = f.Service.GetConsumable(new ConsumableId("C9"));
        Assert.Null(view.Variety);
        Assert.True(view.NeedsCheck);
    }

    [Fact]
    public async Task 品種を消すと補充を頼んだ数も忘れる()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyB, 2, None);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.DeleteVarietyAsync(VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddVarietyAsync(VarietyB, ConsumableKind.Peeler, None));
        await f.Service.RequestReplenishmentAsync(VarietyB, 2, None);

        Assert.Equal([(VarietyB, 2), (VarietyB, 2)], f.Upstream.Requests);
    }

    [Fact]
    public async Task 登録していない品種は変えるのも消すのも断る()
    {
        var f = Setup();
        var unknown = new VarietyId("C");

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateVarietyAsync(unknown, ConsumableKind.Peeler, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.UpdateVarietyAsync(VarietyB, ConsumableKind.Grindstone, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.DeleteVarietyAsync(unknown, None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 入庫の予定 ----

    [Fact]
    public async Task 入庫の予定を加えて外せる()
    {
        var f = Setup();
        var id = new ConsumableId("C5");

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddExpectedArrivalAsync(id, VarietyA, None));
        Assert.Equal([id], f.Service.ReadConfiguration().Varieties.Single(v => v.Variety == VarietyA).ExpectedIds);

        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.RemoveExpectedArrivalAsync(id, None));
        Assert.Empty(f.Service.ReadConfiguration().Varieties.Single(v => v.Variety == VarietyA).ExpectedIds);
        Assert.Equal(["arrival+ C5 A", "arrival- C5"], f.Saved.Calls);
        Assert.Equal(2, f.Events.Published.OfType<StockChanged>().Count());
    }

    [Fact]
    public async Task 入庫の予定にあるIDと消耗品の記録にあるIDは加えるのを断る()
    {
        var f = Setup();
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyA, None));
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.AlreadyRegistered, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C1"), VarietyB, None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.AddExpectedArrivalAsync(new ConsumableId("C6"), new VarietyId("C"), None));
        Assert.Empty(f.Saved.Calls);
    }

    [Fact]
    public async Task 入庫の予定にないIDは外すのを断る()
    {
        var f = Setup();
        Assert.Equal(ManualEntryResult.Saved, await StockAsync(f, "C1", VarietyA));
        f.Saved.Calls.Clear();

        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.RemoveExpectedArrivalAsync(new ConsumableId("C1"), None));
        Assert.Equal(ConfigurationChangeResult.NotFound, await f.Service.RemoveExpectedArrivalAsync(new ConsumableId("C2"), None));
        Assert.Empty(f.Saved.Calls);
    }

    // ---- 読む ----

    [Fact]
    public async Task 構成を読むと加工の種類と品種ごとの入庫の予定記録にあるID使われているかがIDの順に出る()
    {
        var f = Setup();
        await f.Service.AddExpectedArrivalAsync(new ConsumableId("C7"), VarietyA, None);
        await f.Service.AddExpectedArrivalAsync(new ConsumableId("C5"), VarietyA, None);
        await StockAsync(f, "C2", VarietyA);
        await StockAsync(f, "C1", VarietyA);

        var configuration = f.Service.ReadConfiguration();

        Assert.Equal([Process, OtherProcess], configuration.ProcessTypes);
        Assert.Equal([VarietyA, VarietyB], configuration.Varieties.Select(v => v.Variety));
        var a = configuration.Varieties[0];
        Assert.Equal(ConsumableKind.Peeler, a.Kind);
        Assert.Equal([new ConsumableId("C5"), new ConsumableId("C7")], a.ExpectedIds);
        Assert.Equal([new ConsumableId("C1"), new ConsumableId("C2")], a.StockedIds);
        Assert.True(a.InUse);
        Assert.False(configuration.Varieties[1].InUse);
    }
}
