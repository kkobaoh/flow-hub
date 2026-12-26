using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 頼んだプレートを、ステーションで積み、装置の置き場所に降ろすテスト（docs/domain/consumables.md「プレート」「装置のストッカー」）。
/// </summary>
public class ConsumablesPlateTransferTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly TransportId Transport = new(10);
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D") };
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingTransferDesk Devices, RecordingStations Stations, RecordingPublisher Events, PlateRequestId Request);

    /// <summary>装置 D1（置き場所2枚）の置き場所1に DA を2個。ステーション S1 に A-1 と A-2 と空のプレートがあり、プレートを頼んだところまで進める。</summary>
    private static async Task<Fixture> RequestedAsync()
    {
        var devices = new RecordingTransferDesk();
        var stations = new RecordingStations();
        var events = new RecordingPublisher();
        var service = ConsumablesFixture.Create(transfers: devices, stations: stations, publisher: events, time: new FakeTimeProvider(T0));
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 2));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.DicingBlade]));
        service.RegisterProcessType(new ProcessTypeId("カット"));
        service.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Plate)));
        service.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        service.RegisterConsumable(A1, DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(Station));
        service.RegisterConsumable(A2, DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(Station));
        await service.ReportEmptyPlatesAsync(Station, Plate, 1, ReportNumbers.Next(), None);
        await service.SetStockerSettingAsync(
            Device, new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 2 }) }, None);
        var request = Assert.Single(await service.RequestPlatesAsync(Station, [service.PlateNeeds().Single()], None));
        return new Fixture(service, devices, stations, events, request);
    }

    private static TransferPermissionRequested Permission(string endpoint, TransferSide side, PlateRequestId request) =>
        new(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, [PlateCargo.Of(request)], endpoint, side);

    private static async Task LoadAndUnloadAsync(Fixture f, IReadOnlyList<ConsumableId> loaded)
    {
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Endpoints.Station(Station), TransferSide.Load, f.Request), None);
        await f.Service.ReportTransferCompletedAsync(Transport, loaded, None);
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Endpoints.Device(Device), TransferSide.Unload, f.Request), None);
    }

    [Fact]
    public async Task できたプレートをステーションで積み置き場所の番号とIDを入れた許可で装置に降ろす()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);

        await LoadAndUnloadAsync(f, [A1, A2]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A1, A2], None);

        Assert.Equal([(Station, Transport, TransferSide.Load, f.Request)], f.Devices.StationPlateGrants);
        var grant = Assert.Single(f.Devices.DevicePlateGrants);
        Assert.Equal((Device, Transport, TransferSide.Unload, 1), (grant.Device, grant.Transport, grant.Side, grant.Place));
        Assert.Equal([A1, A2], grant.Cargo);
        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(A1).Location);
        Assert.Null(f.Service.PlateRequest(f.Request));
        Assert.Empty(f.Service.PlateNeeds()); // 置き場所1にはプレートがある
        Assert.Empty(f.Events.Published.OfType<TransferMismatched>());
    }

    [Fact]
    public async Task できる前に着いたら積む許可をすぐ出し積んだ知らせのIDをプレートの中身とする()
    {
        var f = await RequestedAsync();

        await LoadAndUnloadAsync(f, [A2, A1]);

        Assert.Equal(PlateRequestStage.Made, f.Service.PlateRequest(f.Request)!.Stage);
        Assert.Equal([A2, A1], f.Service.PlateRequest(f.Request)!.Made);
        Assert.Equal(new OnAgv(Transport), f.Service.GetConsumable(A1).Location);
        Assert.Equal([A2, A1], Assert.Single(f.Devices.DevicePlateGrants).Cargo);
        Assert.Empty(f.Events.Published.OfType<TransferMismatched>());
    }

    [Fact]
    public async Task 降ろす途中で中断したらプレートと載っているものを所在不明にし置き場所は空いたまま()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);
        await LoadAndUnloadAsync(f, [A1, A2]);

        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: true, CargoLost: true), None);

        Assert.Equal(new LostLocation(), f.Service.GetConsumable(A1).Location);
        Assert.Null(f.Service.PlateRequest(f.Request));
        Assert.Empty(f.Service.PlateNeeds()); // 置き場所は「確かめてください」にして、人が解くまで頼まない（2026-12-11 に決定）
        Assert.Equal([(Device, 1)], f.Service.PlatePlacesAwaitingCheck());
    }

    [Fact]
    public async Task 積む途中で中断してもプレートの置き場所を確かめてくださいにする()
    {
        var f = await RequestedAsync();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Endpoints.Station(Station), TransferSide.Load, f.Request), None);

        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);

        Assert.Null(f.Service.PlateRequest(f.Request));
        Assert.Empty(f.Service.PlateNeeds());
        Assert.True(Status(f).PlatePlaces[0].NeedsCheck);
    }

    [Fact]
    public async Task 確かめてくださいの置き場所を人が解いたら次の判断でプレートを頼める()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);
        await LoadAndUnloadAsync(f, [A1, A2]);
        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: true, CargoLost: true), None);
        Assert.True(Status(f).PlatePlaces[0].NeedsCheck);
        Assert.False(Status(f).PlatePlaces[1].NeedsCheck);
        var before = f.Events.Published.OfType<StockChanged>().Count();

        Assert.Equal(PlaceCheckResult.Resolved, await f.Service.ResolvePlaceCheckAsync(Device, 1, None));

        Assert.False(Status(f).PlatePlaces[0].NeedsCheck);
        Assert.Equal([1], f.Service.PlateNeeds().Select(n => n.Place));
        Assert.Empty(f.Service.PlatePlacesAwaitingCheck());
        Assert.Equal(before + 1, f.Events.Published.OfType<StockChanged>().Count()); // 判断し直す
        Assert.Equal(PlaceCheckResult.NotNeedingCheck, await f.Service.ResolvePlaceCheckAsync(Device, 1, None)); // もう解いた
        Assert.Equal(PlaceCheckResult.NotNeedingCheck, await f.Service.ResolvePlaceCheckAsync(Device, 2, None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Service.ResolvePlaceCheckAsync(Device, 3, None)); // 装置にない置き場所
    }

    [Fact]
    public async Task 確かめてくださいの置き場所があるあいだは置き場所を減らせず装置も使われている()
    {
        var f = await RequestedAsync();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Endpoints.Station(Station), TransferSide.Load, f.Request), None);
        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);

        Assert.Equal(ConfigurationChangeResult.PlacesOccupied, await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 0), Panels, None));
        Assert.True(f.Service.ReadConfiguration().Devices.Single(d => d.Device == Device).InUse);
    }

    [Fact]
    public async Task 確かめるのを待っていることを置き場所ごとに1回知らせ解いたらまた知らせられる()
    {
        var f = await RequestedAsync();
        await f.Service.OnTransferPermissionRequestedAsync(Permission(Endpoints.Station(Station), TransferSide.Load, f.Request), None);
        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), Transport, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);

        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.PlaceNeedsCheck, None);
        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.PlaceNeedsCheck, None);
        Assert.Single(f.Events.Published.OfType<PlateTransportWaiting>());

        await f.Service.ResolvePlaceCheckAsync(Device, 1, None);
        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.PlaceNeedsCheck, None);
        Assert.Equal(2, f.Events.Published.OfType<PlateTransportWaiting>().Count());
    }

    private static DeviceStatus Status(Fixture f) => f.Service.ReadStatuses().Devices.Single(d => d.Device == Device);

    [Fact]
    public async Task プレートがあるか頼んでいる置き場所は減らせない()
    {
        var f = await RequestedAsync();

        var requested = await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [1], PlatePlaces: 0), Panels, None);
        Assert.Equal(ConfigurationChangeResult.PlacesOccupied, requested);

        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);
        await LoadAndUnloadAsync(f, [A1, A2]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A1, A2], None);

        Assert.Equal(ConfigurationChangeResult.PlacesOccupied, await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [1], PlatePlaces: 0), Panels, None));
        Assert.Equal(ConfigurationChangeResult.Saved, await f.Service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [1], PlatePlaces: 1), Panels, None));
    }

    [Fact]
    public async Task 搬送計画に見せる窓口で消耗品の所在と品種と種類と頼んだプレートを読む()
    {
        var f = await RequestedAsync();
        IConsumablesStock stock = f.Service;
        IPlateTransports plates = f.Service;
        var unknown = new ConsumableId("X-9");

        Assert.Equal(new AtStation(Station), stock.LocationOf(A1));
        Assert.Equal(ConsumableVariety.Of(DicingBladeA), stock.VarietyOrUnknown(A1));
        Assert.Equal(ConsumableVariety.Unknown, stock.VarietyOrUnknown(unknown)); // 登録されていなければ、わからないとする
        Assert.Equal([ConsumableKind.DicingBlade, ConsumableKind.DicingBlade], stock.KindsOf([A1, A2]));
        Assert.ThrowsAny<Exception>(() => stock.LocationOf(unknown));
        Assert.ThrowsAny<Exception>(() => stock.KindsOf([unknown]));

        Assert.True(plates.TryGetPlateRequest(f.Request, out var record));
        Assert.Equal(f.Request, record.Id);
        Assert.False(plates.TryGetPlateRequest(new PlateRequestId(999), out _));
        Assert.Equal(ConsumablesService.Requester, ConsumablesTransports.Requester);
    }

    [Fact]
    public async Task 様子に頼んでいるプレートと空のプレートを出す()
    {
        var f = await RequestedAsync();

        var statuses = f.Service.ReadStatuses();

        var places = Assert.Single(statuses.Devices).PlatePlaces;
        Assert.Equal(new RequestedPlacePlate(f.Request, Station, PlateRequestStage.Requested), places[0].Plate);
        Assert.Equal(PlacePlate.None, places[1].Plate);
        var station = Assert.Single(statuses.Stations);
        Assert.Equal([new PlateTypeCount(Plate, 1)], station.EmptyPlates);
        var request = Assert.Single(station.PlateRequests);
        Assert.Equal((f.Request, Device, 1, PlateRequestStage.Requested, T0, false), (request.Request, request.Device, request.Place, request.Stage, request.RequestedAt, request.Unanswered));
        Assert.Equal([new PlaceCount(DicingBladeA, 2)], request.Contents);
    }

    [Fact]
    public async Task 降ろしたプレートは載っている消耗品とともに置き場所の様子に出しステーションの頼みから消す()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A2, A1], None);
        await LoadAndUnloadAsync(f, [A2, A1]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A2, A1], None);

        var statuses = f.Service.ReadStatuses();

        var plate = Assert.IsType<PlacedPlacePlate>(Assert.Single(statuses.Devices).PlatePlaces[0].Plate);
        Assert.Equal([A1, A2], plate.Consumables.Select(c => c.Id));
        Assert.Equal((Plate, PlateRecoveryStatus.None), (plate.PlateType, plate.Recovery));
        Assert.Empty(Assert.Single(statuses.Stations).PlateRequests);
    }

    [Fact]
    public async Task 置き場所のプレートの様子に回収すると決めたわけと取り込み中で待っていることと頼んだ搬送を出す()
    {
        var f = await PlacedAsync();
        PlateRecoveryStatus RecoveryNow() => ((PlacedPlacePlate)Assert.Single(f.Service.ReadStatuses().Devices).PlatePlaces[0].Plate).Recovery;
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        Assert.Equal(new PlateRecoveryDecided(PlateRecoveryReason.DeviceInstruction, WaitingForProcessing: true), RecoveryNow());

        await f.Service.ReportReturnedToPlateAsync(Device, A1, 1, None);
        Assert.Equal(new PlateRecoveryDecided(PlateRecoveryReason.DeviceInstruction, WaitingForProcessing: false), RecoveryNow());

        f.Service.NotePlateRecoveryRequested(Device, 1, new TransportId(22));
        Assert.Equal(new PlateRecoveryRequested(PlateRecoveryReason.DeviceInstruction, new TransportId(22)), RecoveryNow());
    }

    // ---- プレートの回収（PL-4a） ----

    /// <summary>装置 D1 の置き場所1に、A-1 と A-2 を載せたプレートを置いたところまで進める。</summary>
    private static async Task<Fixture> PlacedAsync()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);
        await LoadAndUnloadAsync(f, [A1, A2]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A1, A2], None);
        return f;
    }

    private static TransferPermissionRequested RecoveryPermission(TransportId transport, string endpoint, TransferSide side) =>
        new(EventMetadata.CreateRoot("test", TimeProvider.System), transport, ConsumablesService.Requester, [PlacedPlateCargo.Of(Device, 1)], endpoint, side);

    [Fact]
    public async Task 載っている消耗品がすべて廃棄になったら自動でプレートの回収を決める()
    {
        var f = await PlacedAsync();

        await f.Service.RequestDiscardAsync(Device, A1, None);
        Assert.Empty(f.Service.PlatesToRecover()); // まだ A-2 が残っている

        await f.Service.RequestDiscardAsync(Device, A2, None);

        var recovery = Assert.Single(f.Service.PlatesToRecover());
        Assert.Equal((Device, 1, PlateRecoveryReason.AllDiscarded, T0), (recovery.Device, recovery.Place, recovery.Reason, recovery.DecidedAt));
        Assert.Equal([A1, A2], recovery.Cargo);
        Assert.Equal([ConsumableOrigin.From(Station), ConsumableOrigin.From(Station)], recovery.Origins); // 載っているもの1つずつの
        Assert.Equal([Station], recovery.Handling);
        Assert.Equal(DevicePriority.Unranked, recovery.Priority);
    }

    [Fact]
    public async Task 装置の指示があれば使い切っていなくても回収を決め重なった指示は何もしない()
    {
        var f = await PlacedAsync();

        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);

        Assert.Equal(PlateRecoveryReason.DeviceInstruction, Assert.Single(f.Service.PlatesToRecover()).Reason);
        Assert.Empty(f.Events.Published.OfType<UnrecordedPlateReported>());
    }

    [Fact]
    public async Task 記録にないプレートへの回収の指示は装置を信じてプレートがあるものとして回収し知らせる()
    {
        var f = await PlacedAsync();
        await f.Service.SetStockerSettingAsync(
            Device, new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 2 }), [2] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 1 }) }, None);
        Assert.Equal([2], f.Service.PlateNeeds().Select(n => n.Place)); // 記録では、置き場所2は空いている

        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 2, None);

        var recovery = Assert.Single(f.Service.PlatesToRecover());
        Assert.Equal((Device, 2, PlateRecoveryReason.DeviceInstruction), (recovery.Device, recovery.Place, recovery.Reason));
        Assert.Empty(recovery.Cargo); // 載っているものは、わからない
        Assert.Equal([Station], recovery.Handling); // プレートの種類から、扱うステーションがわかる
        Assert.Empty(f.Service.PlateNeeds()); // プレートがあるので、届けない
        var reported = Assert.Single(f.Events.Published.OfType<UnrecordedPlateReported>());
        Assert.Equal((Device, 2, true), (reported.Device, reported.Place, reported.Recorded));
    }

    /// <summary>
    /// プリカットボードもプレートの種類 PL を使う。S2 を加える（<paramref name="s2Kinds"/> を扱う）。記録にないプレート（載っているものがわからない）の回収を指示されたところまで進める。
    /// </summary>
    private static async Task<Fixture> UnknownKindPlateAsync(params ConsumableKind[] s2Kinds)
    {
        var f = await PlacedAsync();
        f.Service.RegisterKind(new ConsumableKindSettings(ConsumableKind.PrecutBoard, new ProcessTypeId("カット"), new PlateCarriage(Plate)));
        f.Service.RegisterStation(new StationLayout(new StationSerialNumber("S2"), new PanelId("S2"), s2Kinds));
        await f.Service.SetStockerSettingAsync(
            Device, new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 2 }), [2] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 1 }) }, None);
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 2, None);
        return f;
    }

    [Fact]
    public async Task 回収するプレートの消耗品の種類がわからなければそのプレートの種類を使う種類をすべて扱うステーションだけを候補にする()
    {
        // 前は、プレートの種類を使う消耗品の種類のうち最初のもの（ダイシングブレード）だけで決め、プリカットボードを扱わない S1 も候補にしていた
        var f = await UnknownKindPlateAsync(ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard);

        var recovery = Assert.Single(f.Service.PlatesToRecover());
        Assert.Empty(recovery.Cargo);
        Assert.Equal([new StationSerialNumber("S2")], recovery.Handling);
    }

    [Fact]
    public async Task 回収するプレートの種類を使う種類をすべて扱うステーションがなければ候補はない()
    {
        var f = await UnknownKindPlateAsync(ConsumableKind.PrecutBoard);

        Assert.Empty(Assert.Single(f.Service.PlatesToRecover()).Handling); // 返す先が決まらないので、搬送計画は頼まずに待つ（NoStationForKind）
    }

    [Fact]
    public async Task 設定のない置き場所への記録にないプレートの指示は記録を変えずに知らせる()
    {
        var f = await PlacedAsync();

        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 2, None); // 置き場所2は、設定がない

        Assert.Empty(f.Service.PlatesToRecover());
        var reported = Assert.Single(f.Events.Published.OfType<UnrecordedPlateReported>());
        Assert.Equal((Device, 2, false), (reported.Device, reported.Place, reported.Recorded));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Service.ReportPlateRecoveryRequestedAsync(Device, 3, None)); // 装置にない置き場所
    }

    // ---- 加工部への取り込みと、置き場所に戻した知らせ ----

    [Fact]
    public async Task 置き場所のプレートから加工部に取り込んだら中古品にし元の置き場所を覚えて戻したらプレートの上に戻す()
    {
        var f = await PlacedAsync();

        var taken = await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        Assert.Empty(taken.Mismatched);
        Assert.True(f.Service.TryGetPlacedPlate(Device, 1, out var plateType)); // 取り込んでも、プレートは置き場所にある
        Assert.Equal(Plate, plateType);
        Assert.False(f.Service.TryGetPlacedPlate(Device, 2, out _));
        Assert.Equal(new InProcessing(Device, ProcessingHome.AtPlace(1)), f.Service.GetConsumable(A1).Location);
        Assert.Equal(ConsumableCondition.Used, f.Service.GetConsumable(A1).Condition);

        var returned = await f.Service.ReportReturnedToPlateAsync(Device, A1, 1, None);

        Assert.Empty(returned.Mismatched);
        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(A1).Location);
        Assert.Empty(f.Events.Published.OfType<UnrecordedPlateReported>());
    }

    [Fact]
    public async Task 記録ではプレートの上にない消耗品の取り込みは元の置き場所がわからないものとして知らせる()
    {
        var f = await RequestedAsync(); // A-1 はステーションにある

        var report = await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        Assert.Equal([A1], report.Mismatched);
        Assert.Equal(new InProcessing(Device, ProcessingHome.Unknown), f.Service.GetConsumable(A1).Location);
    }

    [Fact]
    public async Task ほかの置き場所に戻したら知らせを正としプレートの記録がなければ回収の指示と同じに直す()
    {
        var f = await PlacedAsync();
        await f.Service.SetStockerSettingAsync(
            Device, new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 2 }), [2] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 1 }) }, None);
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        var report = await f.Service.ReportReturnedToPlateAsync(Device, A1, 2, None);

        Assert.Empty(report.Mismatched); // ほかの置き場所に戻すのは、装置が決めてよい
        Assert.Equal(new OnPlate(Device, 2), f.Service.GetConsumable(A1).Location);
        Assert.Empty(f.Service.PlateNeeds()); // 置き場所2にはプレートがあるものとした
        var reported = Assert.Single(f.Events.Published.OfType<UnrecordedPlateReported>());
        Assert.Equal((Device, 2, true, UnrecordedPlateReport.ReturnedToPlate), (reported.Device, reported.Place, reported.Recorded, reported.Report));
    }

    [Fact]
    public async Task 設定もプレートの記録もない置き場所に戻したら消耗品を所在不明にして知らせる()
    {
        var f = await PlacedAsync();
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        var report = await f.Service.ReportReturnedToPlateAsync(Device, A1, 2, None);

        Assert.Equal([A1], report.Mismatched);
        Assert.Equal(new LostLocation(), f.Service.GetConsumable(A1).Location);
        var reported = Assert.Single(f.Events.Published.OfType<UnrecordedPlateReported>());
        Assert.Equal((Device, 2, false, UnrecordedPlateReport.ReturnedToPlate), (reported.Device, reported.Place, reported.Recorded, reported.Report));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Service.ReportReturnedToPlateAsync(Device, A2, 3, None)); // 装置にない置き場所
    }

    [Fact]
    public async Task 加工部にないはずの消耗品を戻したと知らせてきたら知らせを正として食い違いを知らせる()
    {
        var f = await PlacedAsync();

        var report = await f.Service.ReportReturnedToPlateAsync(Device, A1, 1, None); // 取り込んでいない

        Assert.Equal([A1], report.Mismatched);
        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(A1).Location);
        Assert.Equal(DeviceReportKind.ReturnedToPlate, Assert.Single(f.Events.Published.OfType<DeviceReportMismatched>()).Report);
    }

    [Fact]
    public async Task 取り込み中のものはプレートのものとして数え廃棄していなければすべて廃棄にしない()
    {
        var f = await PlacedAsync();
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        await f.Service.ReportReturnedToPlateAsync(Device, A1, 1, None);
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);
        await f.Service.RequestDiscardAsync(Device, A2, None);

        Assert.Empty(f.Service.PlatesToRecover()); // A-1 は取り込み中で、廃棄になっていない
        Assert.Empty(f.Service.PlateRecoveriesWaitingForProcessing());
    }

    [Fact]
    public async Task 取り込み中のものがあるプレートの回収は戻るまで頼まず待っていることを返す()
    {
        var f = await PlacedAsync();
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);

        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);

        Assert.Empty(f.Service.PlatesToRecover());
        Assert.Equal([(Device, 1)], f.Service.PlateRecoveriesWaitingForProcessing());

        await f.Service.ReportReturnedToPlateAsync(Device, A1, 1, None);

        Assert.Equal([A1, A2], Assert.Single(f.Service.PlatesToRecover()).Cargo);
        Assert.Empty(f.Service.PlateRecoveriesWaitingForProcessing());
    }

    [Fact]
    public async Task 回収するプレートを装置で積んでいる途中で中断したら置き場所はふさがったままで回収の決定は消す()
    {
        var f = await PlacedAsync();
        var recovering = new TransportId(20);
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Service.NotePlateRecoveryRequested(Device, 1, recovering);
        await f.Service.OnTransferPermissionRequestedAsync(RecoveryPermission(recovering, Endpoints.Device(Device), TransferSide.Load), None);

        await f.Service.OnTransportCanceledAsync(
            new TransportCanceled(EventMetadata.CreateRoot("test", TimeProvider.System), recovering, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), None);
        f.Service.NotePlateRecoveryCanceled(Device, 1); // 搬送計画が、取りやめを受けて呼ぶ

        Assert.Equal(new LostLocation(), f.Service.GetConsumable(A1).Location);
        Assert.Empty(f.Service.PlatesToRecover()); // システムからは、もう回収に行かない
        Assert.Empty(f.Service.PlateNeeds()); // 置き場所は、ふさがったまま
    }

    [Fact]
    public async Task 回収は取り出す置き場所の番号を入れた許可で積みステーションに戻しても空のプレートの枚数は知らせを待つ()
    {
        var f = await PlacedAsync();
        var recovering = new TransportId(20);
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Service.NotePlateRecoveryRequested(Device, 1, recovering);
        Assert.Empty(f.Service.PlatesToRecover()); // 搬送を頼んだ

        // 装置で積む
        await f.Service.OnTransferPermissionRequestedAsync(RecoveryPermission(recovering, Endpoints.Device(Device), TransferSide.Load), None);
        var grant = f.Devices.DevicePlateGrants[^1];
        Assert.Equal((Device, recovering, TransferSide.Load, 1), (grant.Device, grant.Transport, grant.Side, grant.Place));
        Assert.Equal([A1, A2], grant.Cargo);
        await f.Service.ReportTransferCompletedAsync(recovering, [A1, A2], None);

        Assert.Equal(new OnAgv(recovering), f.Service.GetConsumable(A1).Location);
        Assert.Equal([1], f.Service.PlateNeeds().Select(n => n.Place)); // 置き場所が空いたので、またプレートが要る

        // ステーションで降ろす
        await f.Service.OnTransferPermissionRequestedAsync(RecoveryPermission(recovering, Endpoints.Station(Station), TransferSide.Unload), None);
        await f.Service.ReportTransferCompletedAsync(recovering, [A1, A2], None);

        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(A2).Location);
        Assert.Equal(1, f.Service.EmptyPlates(Station, Plate)); // 枚数は、ステーションの知らせを正とする（こちらでは増やさない）
        Assert.Empty(f.Events.Published.OfType<TransferMismatched>());
    }

    [Fact]
    public async Task 回収の搬送を積む前に取りやめたらまた頼めるようになる()
    {
        var f = await PlacedAsync();
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);
        f.Service.NotePlateRecoveryRequested(Device, 1, new TransportId(20));

        f.Service.NotePlateRecoveryCanceled(Device, 1);

        Assert.Single(f.Service.PlatesToRecover());
    }

    [Fact]
    public async Task プレートの搬送を待っていることは置き場所とわけごとに1回知らせ搬送を頼めたらまた知らせられる()
    {
        var f = await PlacedAsync();
        await f.Service.ReportPlateRecoveryRequestedAsync(Device, 1, None);

        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.ReturnStationUnreachable, None);
        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.ReturnStationUnreachable, None);
        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.CarrierNotSet, None); // わけが違えば、別に知らせる

        var waiting = f.Events.Published.OfType<PlateTransportWaiting>().ToArray();
        Assert.Equal([PlateWaitReason.ReturnStationUnreachable, PlateWaitReason.CarrierNotSet], waiting.Select(w => w.Reason));
        Assert.Equal((Device, 1), (waiting[0].Device, waiting[0].Place));

        f.Service.NotePlateRecoveryRequested(Device, 1, new TransportId(20)); // 搬送を頼めた
        f.Service.NotePlateRecoveryCanceled(Device, 1);
        await f.Service.NotifyPlateWaitingAsync(Device, 1, PlateWaitReason.ReturnStationUnreachable, None);
        Assert.Equal(3, f.Events.Published.OfType<PlateTransportWaiting>().Count());
    }

    [Fact]
    public async Task 同じ受け渡しの完了が2回届いたら2回目は何もせず許可を出していない搬送への完了は断る()
    {
        var f = await PlacedAsync(); // 搬送 10 で積んで降ろし、完了を受けている
        var before = f.Events.Published.Count;

        var report = await f.Service.ReportTransferCompletedAsync(Transport, [A1, A2], None);

        Assert.False(report.HasMismatch);
        Assert.Equal(before, f.Events.Published.Count); // 何も公開しない
        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(A1).Location);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(new TransportId(99), [A1], None));
    }

    [Fact]
    public void 完了を受けた搬送は新しいほうから決まった数だけ覚える()
    {
        var completed = new CompletedTransfers(capacity: 2);
        completed.Add(new TransportId(1));
        completed.Add(new TransportId(2));
        completed.Add(new TransportId(2));
        completed.Add(new TransportId(3));

        Assert.False(completed.Contains(new TransportId(1))); // 古いものから忘れる
        Assert.True(completed.Contains(new TransportId(2)));
        Assert.True(completed.Contains(new TransportId(3)));
    }

    [Fact]
    public async Task 消耗品の搬送を待っていることはまだ知らせていない消耗品だけを知らせる()
    {
        var f = await PlacedAsync();

        await f.Service.NotifyTransportWaitingAsync([A1], TransportWaitReason.ReturnStationUnreachable, None);
        await f.Service.NotifyTransportWaitingAsync([A1, A2], TransportWaitReason.ReturnStationUnreachable, None);
        await f.Service.NotifyTransportWaitingAsync([A1, A2], TransportWaitReason.ReturnStationUnreachable, None);

        var waiting = f.Events.Published.OfType<ConsumableTransportWaiting>().ToArray();
        Assert.Equal(2, waiting.Length);
        Assert.Equal([A1], waiting[0].Consumables);
        Assert.Equal([A2], waiting[1].Consumables);
    }

    [Fact]
    public async Task ストッカーの詰まりは詰まりはじめに1回知らせ解けたらまた知らせられる()
    {
        var f = await PlacedAsync();
        var jam = new StockerJam(Device, [new LackingVariety(new VarietyId("V-1"), 2)]);

        await f.Service.NotifyStockerJamsAsync([jam], None);
        await f.Service.NotifyStockerJamsAsync([jam], None);
        await f.Service.NotifyStockerJamsAsync([], None);
        await f.Service.NotifyStockerJamsAsync([jam], None);

        var jammed = f.Events.Published.OfType<StockerJammed>().ToArray();
        Assert.Equal(2, jammed.Length);
        Assert.Equal((Device, 2), (jammed[0].Device, jammed[0].Lacking.Single().Count));
    }

    // ---- 在庫の手入力（docs/domain/consumables.md「消耗品の在庫管理」） ----

    [Fact]
    public async Task 手入力でプレートがある置き場所に登録でき載る個数には加工部に取り込んだものも数える()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1, A2], None);
        await LoadAndUnloadAsync(f, [A1, A2]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A1, A2], None);
        await f.Service.ReportTakenIntoProcessingAsync(Device, A1, None);
        Task<ManualEntryResult> RegisterAsync(string id, int place) =>
            f.Service.RegisterManuallyAsync(new ConsumableId(id), DicingBladeA, ConsumableCondition.New, new OnPlate(Device, place), new OperatorName("tester"), None);

        Assert.Equal(ManualEntryResult.Saved, await RegisterAsync("M-1", 1));
        Assert.Equal(ManualEntryResult.Saved, await RegisterAsync("M-2", 1));
        Assert.Equal(ManualEntryResult.Saved, await RegisterAsync("M-3", 1)); // 5個載るプレートの、5個め
        Assert.Equal(ManualEntryResult.PlateFull, await RegisterAsync("M-4", 1));
        Assert.Equal(ManualEntryResult.NoPlateAtPlace, await RegisterAsync("M-4", 2));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RegisterAsync("M-4", 3)); // 装置にない置き場所

        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(new ConsumableId("M-1")).Location);
        Assert.Throws<InvalidOperationException>(() => f.Service.GetConsumable(new ConsumableId("M-4"))); // 断ったら、記録しない
    }

    [Fact]
    public async Task 手入力で置き場所のものを直せてステーションのものを置き場所に直せる()
    {
        var f = await RequestedAsync();
        await f.Service.ReportPlateMadeAsync(f.Request, [A1], None);
        await LoadAndUnloadAsync(f, [A1]);
        await f.Service.ReportTransferCompletedAsync(Transport, [A1], None);
        Task<ManualEntryResult> EditAsync(ConsumableId id, ConsumableCondition condition) =>
            f.Service.EditManuallyAsync(id, DicingBladeA, condition, new OnPlate(Device, 1), new OperatorName("tester"), None);

        Assert.Equal(ManualEntryResult.Saved, await EditAsync(A1, ConsumableCondition.Used));
        Assert.Equal(ManualEntryResult.Saved, await EditAsync(A2, ConsumableCondition.New)); // ステーションから、プレートの上へ

        Assert.Equal((ConsumableCondition.Used, new OnPlate(Device, 1)), (f.Service.GetConsumable(A1).Condition, f.Service.GetConsumable(A1).Location));
        Assert.Equal(new OnPlate(Device, 1), f.Service.GetConsumable(A2).Location);
    }
}
