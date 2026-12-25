using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 画面へ送る様子（変わったら番号を進めて、丸ごと送る）のテスト。
/// </summary>
public sealed class ScreenFeedTests : IDisposable
{
    private static readonly AgvSnapshot Agv1AtP1 = new("AG0001", "P1", 90, "idle", "auto", CarrierMoving: false, BatteryPercent: 80);
    private static readonly AgvSnapshot Agv1AtP2 = Agv1AtP1 with { Panel = "P2" };

    private readonly RecordingBroadcast _broadcast = new();
    private readonly RecordingLoggerProvider _logs = new();
    private readonly ILoggerFactory _loggerFactory;
    private readonly ScreenFeed _feed;
    private bool _running;
    private Func<IReadOnlyList<AgvSnapshot>> _agvs = () => [];
    private Func<IReadOnlyList<Notice>> _notices = () => [];
    private Func<ScreenMapState> _map = () => ScreenMapState.Empty;
    private Func<ConsumablesStatuses> _equipment = () => new([], [], []);
    private Func<IReadOnlyList<TransportSnapshot>> _transports = () => [];
    private Func<IReadOnlyList<ConsumableSnapshot>> _consumables = () => [];
    private Func<FleetScreenState> _fleet = () => FleetScreenState.Empty;
    private Func<ConsumablesConfigurationView> _configuration = () => new([], [], [], []);
    private Func<IReadOnlyList<WorkSizeId>> _workSizes = () => [];
    private Func<IReadOnlyList<FrameTypeId>> _frameTypes = () => [];
    private Func<WorksScreenState> _works = () => WorksScreenState.Empty;
    private HostLinkScreenState _hostLink = HostLinkScreenState.NotLinked;

    public ScreenFeedTests()
    {
        _loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(_logs));
        _feed = new ScreenFeed(_broadcast, TimeProvider.System, _loggerFactory.CreateLogger<ScreenFeed>());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _loggerFactory.Dispose();
        _logs.Dispose();
    }

    private void Attach() => _feed.Attach(new ScreenSources(() => _running, () => _agvs(), () => _notices(), () => _map(), () => _equipment(), () => _transports(), () => _consumables(), () => _fleet(), () => new ScreenConfiguration(_configuration(), _workSizes(), _frameTypes()), () => _works()) { HostLink = () => _hostLink });

    [Fact]
    public void つなぐ前は様子がない()
    {
        Assert.Empty(_feed.Current());
    }

    [Fact]
    public void つないだときの様子はどれも番号1()
    {
        _running = true;
        _agvs = () => [Agv1AtP1];
        Attach();

        Assert.Equal(
            [
                new ScreenMessage(ScreenFeed.SystemStatusMethod, new SystemStatusSnapshot(1, "started")),
                new ScreenMessage(ScreenFeed.AgvsMethod, new AgvsSnapshot(1, [Agv1AtP1])),
                new ScreenMessage(ScreenFeed.MessagesMethod, new MessagesSnapshot(1, [])),
                new ScreenMessage(ScreenFeed.MapMethod, ScreenMapState.Empty.ToSnapshot(1)),
                new ScreenMessage(ScreenFeed.EquipmentMethod, EquipmentStatusSnapshot.From(1, new ConsumablesStatuses([], [], []))),
                new ScreenMessage(ScreenFeed.TransportsMethod, new TransportsSnapshot(1, [])),
                new ScreenMessage(ScreenFeed.ConsumablesMethod, new ConsumablesSnapshot(1, [])),
                new ScreenMessage(ScreenFeed.FleetMethod, FleetSnapshot.From(1, FleetScreenState.Empty)),
                new ScreenMessage(ScreenFeed.ConfigurationMethod, ConfigurationSnapshot.From(1, new ConsumablesConfigurationView([], [], [], []))),
                new ScreenMessage(ScreenFeed.WorksMethod, WorksSnapshot.From(1, WorksScreenState.Empty)),
                new ScreenMessage(ScreenFeed.HostLinkMethod, new HostLinkSnapshot(1, "integrated", "integrated", "notLinked")),
                new ScreenMessage(ScreenFeed.WorkWatchMethod, HostWorkWatchState.Nothing.ToSnapshot(1)),
                new ScreenMessage(ScreenFeed.ContainersMethod, new ContainersSnapshot(1, [])),
            ],
            _feed.Current(),
            MessageComparer.Instance);
        Assert.Empty(_broadcast.Sent); // つないだだけでは送らない（画面は、つないだときに今の様子を受け取る）
    }

    [Fact]
    public async Task 運転状態が変わったら番号を進めて全員に送る()
    {
        _running = true;
        Attach();

        _running = false;
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.SystemStatusMethod, sent.Method);
        Assert.Equal(new SystemStatusSnapshot(2, "stopped"), sent.Payload);
    }

    [Fact]
    public async Task 上位との通信が切れたら上位との連携の様子の番号を進めて送り戻ったらまた送る()
    {
        var standard = new FlowHub.HostLink.Contracts.HostLinkModes(FlowHub.HostLink.Contracts.HostLinkMode.Standard, FlowHub.HostLink.Contracts.HostLinkMode.Integrated);
        _hostLink = new HostLinkScreenState(standard, FlowHub.Api.Composition.HostConnectionState.Connected);
        Attach();

        _hostLink = new HostLinkScreenState(standard, FlowHub.Api.Composition.HostConnectionState.Disconnected);
        await _feed.PublishIfChangedAsync(Token);
        await _feed.PublishIfChangedAsync(Token); // 変わっていなければ、送らない
        _hostLink = new HostLinkScreenState(standard, FlowHub.Api.Composition.HostConnectionState.Connected);
        await _feed.PublishIfChangedAsync(Token);

        Assert.Equal(
            [
                new ScreenMessage(ScreenFeed.HostLinkMethod, new HostLinkSnapshot(2, "standard", "integrated", "disconnected") { WorkLinked = true, SendsReports = true }),
                new ScreenMessage(ScreenFeed.HostLinkMethod, new HostLinkSnapshot(3, "standard", "integrated", "connected") { WorkLinked = true, SendsReports = true }),
            ],
            _broadcast.Sent.Select(s => new ScreenMessage(s.Method, s.Payload)));
    }

    [Fact]
    public async Task AGVの様子が変わったらAGVの番号だけを進めて送る()
    {
        _agvs = () => [Agv1AtP1];
        Attach();

        _agvs = () => [Agv1AtP2];
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.AgvsMethod, sent.Method);
        var snapshot = Assert.IsType<AgvsSnapshot>(sent.Payload);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal([Agv1AtP2], snapshot.Agvs);
        Assert.Contains(_feed.Current(), m => m.Payload is SystemStatusSnapshot { Version: 1 }); // 運転状態の番号は進めない
    }

    [Fact]
    public async Task 知らせが増えたらメッセージの番号を進めて新しい順に送る()
    {
        var at = new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
        var first = new Notice(1, at, new("搬送を中断しました", "Title"), new("搬送 #11", "Detail"));
        _notices = () => [first];
        Attach();

        var second = new Notice(2, at.AddMinutes(1), new("行ける充電ポートがありません", "Title"), new("AG0002", "Detail"));
        _notices = () => [second, first];
        await _feed.PublishIfChangedAsync(Token);
        _notices = () => [second, first]; // 同じ知らせを読み直しても送らない
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.MessagesMethod, sent.Method);
        var snapshot = Assert.IsType<MessagesSnapshot>(sent.Payload);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(
            [new MessageSnapshot(2, at.AddMinutes(1), new("行ける充電ポートがありません", "Title"), new("AG0002", "Detail")), new MessageSnapshot(1, at, new("搬送を中断しました", "Title"), new("搬送 #11", "Detail"))],
            snapshot.Messages);
    }

    [Fact]
    public async Task マップの版か装置とステーションが変わったらマップの番号を進めて送る()
    {
        var map = TestMaps.TwoPanels();
        _map = () => new ScreenMapState(1, map, []);
        Attach();

        var device = new EquipmentView("AA0001", "device", "T", new OutlineView(1500, -800, 2000, 1600));
        _map = () => new ScreenMapState(1, map, [device]);
        await _feed.PublishIfChangedAsync(Token);
        _map = () => new ScreenMapState(1, map, [device with { }]); // 同じ中身なら送らない
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.MapMethod, sent.Method);
        var snapshot = Assert.IsType<MapViewSnapshot>(sent.Payload);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(1, snapshot.MapVersion);
        Assert.Equal(1000, snapshot.PanelSizeMm);
        Assert.Equal(new PanelView("T", "Transfer", HasChargingPin: false, CarrierLoweringHeading: null, Column: 1, Row: 0, CrossOffsetEastMm: 0, CrossOffsetSouthMm: 0), snapshot.Panels[1]);
        Assert.Equal(new ConnectionView("A", "T", 1000, 90, OneWay: false), Assert.Single(snapshot.Connections));
        Assert.Equal([device], snapshot.Equipment);
    }

    [Fact]
    public async Task 装置とステーションの様子が変わったら番号を進めて送る()
    {
        static ConsumablesStatuses Statuses(int shortage) => new(
            [new DeviceStatus(new DeviceSerialNumber("AA0001"), shortage, 1, [new SlotRef(1, 2)], [new VarietyId("DR-8")], [new StockerLine(new VarietyId("DR-5"), 2, 1) { Priority = DevicePriority.Rank(1) }], new SlotSummary(10, 7, 1), [], [], [], new PanelId("D1"))],
            [new StationStatus(new StationSerialNumber("ST0001"), 1, 2, [new StationLine(new VarietyId("DR-5"), 3, 0, 2)], [], new PanelId("S"))],
            [new VarietyId("DR-5")]);
        _equipment = () => Statuses(shortage: 1);
        Attach();

        _equipment = () => Statuses(shortage: 1); // 中身が同じなら送らない
        await _feed.PublishIfChangedAsync(Token);
        _equipment = () => Statuses(shortage: 2);
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.EquipmentMethod, sent.Method);
        var snapshot = Assert.IsType<EquipmentStatusSnapshot>(sent.Payload);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(
            new DeviceStatusView("AA0001", 2, 1, [new SlotView(1, 2)], ["DR-8"], [new StockerLineView("DR-5", 2, 1, 1)], new SlotSummaryView(10, 7, 1), [], [], [], "D1"),
            Assert.Single(snapshot.Devices));
        Assert.Equal(new StationStatusView("ST0001", 1, 2, [new StationLineView("DR-5", 3, 0, 2)], [], "S"), Assert.Single(snapshot.Stations));
    }

    [Fact]
    public async Task 置き場所のプレートとステーションの空のプレートと頼んでいるプレートを送る()
    {
        var requestedAt = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        var held = new HeldConsumable(new ConsumableId("A-1"), ConsumableVariety.Of(new VarietyId("DA")), ConsumableCondition.New, false, false, new NotRecovering());
        _equipment = () => new ConsumablesStatuses(
            [new DeviceStatus(new DeviceSerialNumber("AA0001"), 0, 0, [], [], [], new SlotSummary(0, 0, 0), [], [], [], new PanelId("D1"))
            {
                PlatePlaces =
                [
                    new PlatePlaceLine(1, [new PlaceCount(new VarietyId("DA"), 2)]) { Plate = new RequestedPlacePlate(new PlateRequestId(3), new StationSerialNumber("ST0001"), PlateRequestStage.Accepted) },
                    new PlatePlaceLine(2, []) { Plate = new PlacedPlacePlate(new PlateTypeId("PL"), [held]) { Recovery = new PlateRecoveryRequested(PlateRecoveryReason.AllDiscarded, new TransportId(22)) } },
                    new PlatePlaceLine(4, []) { Plate = new PlacedPlacePlate(new PlateTypeId("PL"), []) { Recovery = new PlateRecoveryDecided(PlateRecoveryReason.DeviceInstruction, WaitingForProcessing: true) } },
                    new PlatePlaceLine(3, []),
                ],
            }],
            [new StationStatus(new StationSerialNumber("ST0001"), 0, 0, [], [], new PanelId("S"))
            {
                EmptyPlates = [new PlateTypeCount(new PlateTypeId("PL"), 4)],
                PlateRequests = [new StationPlateRequest(new PlateRequestId(3), new DeviceSerialNumber("AA0001"), 1, [new PlaceCount(new VarietyId("DA"), 2)], PlateRequestStage.Accepted, requestedAt, Unanswered: false)],
            }],
            []);
        Attach();

        var snapshot = Assert.Single(_feed.Current().Select(m => m.Payload).OfType<EquipmentStatusSnapshot>());
        Assert.Equal(
            [
                new PlacePlateView("requested", 3, "ST0001", "accepted", []),
                new PlacePlateView("placed", null, null, null, [new HeldView("A-1", "DA", "new", false, false, new RecoveryView("none", null))])
                {
                    PlateType = "PL",
                    Recovery = new PlateRecoveryView("requested", "allDiscarded", 22, false),
                },
                new PlacePlateView("placed", null, null, null, []) { PlateType = "PL", Recovery = new PlateRecoveryView("decided", "deviceInstruction", null, true) },
                PlacePlateView.None,
            ],
            Assert.Single(snapshot.Devices).PlatePlaces.Select(p => p.Plate));
        var station = Assert.Single(snapshot.Stations);
        Assert.Equal([new PlateTypeCountView("PL", 4)], station.EmptyPlates);
        Assert.Equal([new StationPlateRequestView(3, "AA0001", 1, [new PlaceCountView("DA", 2)], "accepted", requestedAt, false)], station.PlateRequests);
    }

    // ---- 消耗品ごとの記録 ----

    [Fact]
    public void 消耗品ごとの記録は入っている搬送の番号と割り当てとAGVを結び付けて画面へ送る形にする()
    {
        var agv = new AgvSerialNumber("AG0001");
        var waiting = Listing(3, new WaitingForAgv());
        var running = Listing(4, new AssignedTo(agv, AssignedTransportStage.MovingToDestination, Paused: false));
        var transports = new ConsumableTransports(
            [waiting, running],
            new Dictionary<TransportId, TransportDescription>
            {
                [new TransportId(3)] = new(TransportPurpose.Delivery, TransportMethod.Kanban, [], [new ConsumableId("T-1")]),
                [new TransportId(4)] = new(TransportPurpose.Delivery, TransportMethod.Kanban, [], [new ConsumableId("T-2")]),
            },
            n => n.Split(':')[1]);
        ConsumableRecord Record(string id, ConsumableLocation location, ConsumableReservation reservation, DeviceSerialNumber? designated = null) =>
            new(new ConsumableId(id), ConsumableVariety.Of(new VarietyId("DR-5")), ConsumableProcessType.Of(new ProcessTypeId("drill")), ConsumableCondition.New, location, NeedsCheckReason.NotNeeded, reservation, designated is { } device ? DeviceTarget.To(device) : DeviceTarget.None, ShippingRequested: false);
        var device = new DeviceSerialNumber("AA0001");

        var atStation = ConsumableSnapshot.From(Record("T-1", new AtStation(new StationSerialNumber("ST0001")), new DeliveryReservation(device), designated: device), transports);
        var onAgv = ConsumableSnapshot.From(Record("T-2", new OnAgv(new TransportId(4)), new DeliveryReservation(device)), transports);
        var lost = ConsumableSnapshot.From(
            new ConsumableRecord(new ConsumableId("X-9"), ConsumableVariety.Unknown, ConsumableProcessType.Unknown, ConsumableCondition.New, new LostInSlot(device, new SlotRef(1, 2)), NeedsCheckReason.IdMismatch, new RecoveryReservation(), DeviceTarget.None, ShippingRequested: true),
            transports);

        Assert.Equal(
            new ConsumableSnapshot("T-1", "DR-5", "drill", "new", new LocationView("station", "ST0001", null, null, null, null), null, new ReservationView("delivery", "AA0001", 3, false, "ST0001", "AA0001"), new DesignationView("AA0001", false), false),
            atStation);
        Assert.Equal(new LocationView("agv", null, null, null, null, "AG0001"), onAgv.Location);
        Assert.Equal(new ReservationView("delivery", "AA0001", 4, true, "ST0001", "AA0001"), onAgv.Reservation);
        // 入っている搬送が見つからない予約は、番号なしで出す。品種がわからないものは、新品か中古品かも出さない
        Assert.Equal(
            new ConsumableSnapshot("X-9", null, null, null, new LocationView("unknown", null, null, null, null, null), "idMismatch", new ReservationView("recovery", null, null, false, null, null), null, true),
            lost);
    }

    [Fact]
    public async Task 消耗品ごとの記録が変わったら番号を進めて送る()
    {
        var record = new ConsumableSnapshot("T-1", "DR-5", "drill", "new", new LocationView("station", "ST0001", null, null, null, null), null, null, null, false);
        _consumables = () => [record];
        Attach();

        _consumables = () => [record with { }];
        await _feed.PublishIfChangedAsync(Token);
        _consumables = () => [record with { Shipping = true }];
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.ConsumablesMethod, sent.Method);
        Assert.Equal(new ConsumablesSnapshot(2, [record with { Shipping = true }]), sent.Payload);
    }

    // ---- 消耗品の構成 ----

    [Fact]
    public async Task 消耗品の構成が変わったら番号を進めて画面へ送る形で送る()
    {
        var process = new ProcessTypeId("drill");
        var plate = new PlateTypeSettings(new PlateTypeId("PL"), 4);
        var kinds = new[]
        {
            new ConsumableKindView(ConsumableKind.DicingBlade, KindSetup.Of(new ConsumableKindSettings(ConsumableKind.DicingBlade, process, new PlateCarriage(plate.Id))), HasVarieties: false),
            new ConsumableKindView(ConsumableKind.PrecutBoard, KindSetup.NotSetUp, HasVarieties: false),
            new ConsumableKindView(ConsumableKind.GrinderWheel, KindSetup.Of(new ConsumableKindSettings(ConsumableKind.GrinderWheel, process, new CarrierCarriage(new CarrierTypeId("X"), 2))), HasVarieties: true),
        };
        var plates = new[] { new PlateTypeView(plate, [ConsumableKind.DicingBlade]) };
        var variety = new VarietyConfigurationView(new VarietyId("DR-5"), ConsumableKind.GrinderWheel, [new ConsumableId("T-5")], [new ConsumableId("T-1")], InUse: true);
        _configuration = () => new([process], [variety], [], []) { Kinds = kinds, PlateTypes = plates };
        Attach();

        _configuration = () => new([process], [variety with { }], [], []) { Kinds = kinds, PlateTypes = plates };
        await _feed.PublishIfChangedAsync(Token);
        _configuration = () => new([process], [variety with { ExpectedIds = [] }], [], []) { Kinds = kinds, PlateTypes = plates };
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.ConfigurationMethod, sent.Method);
        Assert.Equal(
            new ConfigurationSnapshot(
                2,
                ["drill"],
                [
                    new KindConfigurationView("dicingBlade", "ダイシングブレード", "plate", "drill", "PL", null, null, false),
                    new KindConfigurationView("precutBoard", "プリカットボード", "plate", null, null, null, null, false),
                    new KindConfigurationView("grinderWheel", "グラインダーホイール", "carrier", "drill", null, "X", 2, true),
                ],
                [new PlateTypeConfigurationView("PL", 4, ["dicingBlade"])],
                [new VarietyView("DR-5", "grinderWheel", [], ["T-1"], true)],
                [],
                []),
            sent.Payload);
    }

    [Fact]
    public void 消耗品の構成の装置とステーションを画面へ送る形にする()
    {
        var device = new DeviceConfigurationView(new DeviceSerialNumber("AA0001"), new PanelId("D1"), [2, 3], [new SlotRef(2, 1)], InUse: true) { SlotRanks = new Dictionary<SlotRef, int> { [new SlotRef(1, 2)] = 1 } };
        var station = new StationConfigurationView(new StationSerialNumber("ST0001"), new PanelId("ST"), InUse: false) { Kinds = [ConsumableKind.DicingBlade, ConsumableKind.PrecutBoard] };

        var snapshot = ConfigurationSnapshot.From(1, new ConsumablesConfigurationView([], [], [device], [station]));

        Assert.Equal([new DeviceConfigurationWire("AA0001", "D1", [2, 3], [new SlotView(2, 1)], true) { Ranks = [new SlotRankView(1, 2, 1)] }], snapshot.Devices);
        Assert.Equal([new StationConfigurationWire("ST0001", "ST", false) { Kinds = ["dicingBlade", "precutBoard"] }], snapshot.Stations);
    }

    [Fact]
    public async Task ワークのサイズとフレームの種類も構成と一緒に送り変わったら番号を進める()
    {
        Attach();
        _workSizes = () => [new WorkSizeId("12インチ"), new WorkSizeId("8インチ")];
        _frameTypes = () => [new FrameTypeId("FR")];

        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent, m => m.Method == ScreenFeed.ConfigurationMethod);
        var snapshot = Assert.IsType<ConfigurationSnapshot>(sent.Payload);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(["12インチ", "8インチ"], snapshot.WorkSizes);
        Assert.Equal(["FR"], snapshot.FrameTypes);
    }

    [Fact]
    public async Task ワークの記録と指定に使うレシピとサイズを送り変わったら番号を進める()
    {
        Attach();
        var entered = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(new DeviceSerialNumber("DC0001"), new DeviceDataName("d"))])]);
        _works = () => new WorksScreenState(
            [
                new WorkRecord(new WorkNumber(1), new WorkId("TMP-000001"), WorkForm.Bare, new OnLoader(new LoaderSerialNumber("LD0001")), WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), entered, entered, new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.Rank(2), 0)) { Origin = WorkIdOrigin.Temporary },
            ],
            [new RecipeId("R1")],
            [new WorkSizeId("12インチ")]);

        await _feed.PublishIfChangedAsync(Token);

        var snapshot = Assert.IsType<WorksSnapshot>(Assert.Single(_broadcast.Sent, m => m.Method == ScreenFeed.WorksMethod).Payload);
        Assert.Equal(2, snapshot.Version);
        var work = Assert.Single(snapshot.Works);
        Assert.Equal(("TMP-000001", true, "loader", "LD0001", "bare", "designated", "R1", "12インチ", 2, 0, 1), (work.Id, work.Temporary, work.Location.Kind, work.Location.Loader, work.Form, work.Stage, work.Recipe, work.Size, work.Priority, work.CompletedSteps, work.TotalSteps));
        Assert.Equal(["R1"], snapshot.Recipes);
        Assert.Equal(["12インチ"], snapshot.Sizes);
    }

    // ---- 搬送の一覧 ----

    private static readonly DateTimeOffset NeededBy = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    private static TransportListing Listing(long id, TransportProgress progress, AssignmentSource? source = null) => new(
        new TransportId(id), "consumables", ["T-1", "T-2"], source ?? new SourceTransferPoint(new PanelId("ST"), "station:ST0001"), new PanelId("D1"), "device:AA0001", NeededBy, progress);

    [Fact]
    public void ワークの搬送は目的をワークにし運んでいるワークとレシピと工程を送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))]), new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("e"))])]);
        var record = new WorkRecord(new WorkNumber(1), new WorkId("W-1"), WorkForm.Bare, new OnLoader(new LoaderSerialNumber("LD0001")), WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), NeededBy, NeededBy, new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 1));

        var snapshot = TransportSnapshot.From(Listing(5, new WaitingForAgv()), null, n => n, work: TransportWorkView.Of("W-1", record));
        var removed = TransportWorkView.Of("W-9", null);

        Assert.Equal("work", snapshot.Purpose);
        Assert.Equal(new TransportWorkView("W-1", "R1", 1, 2), snapshot.Work);
        Assert.Equal(new TransportWorkView("W-9", null, 0, 0), removed);
        Assert.Null(TransportSnapshot.From(Listing(6, new WaitingForAgv()), null, n => n).Work);
    }

    [Fact]
    public void 上位の頼みの搬送かどうかを送る()
    {
        Assert.True(TransportSnapshot.From(Listing(6, new WaitingForAgv { PanelCrowded = true }), null, n => n).PanelCrowded);
        Assert.False(TransportSnapshot.From(Listing(6, new WaitingForAgv()), null, n => n).PanelCrowded);

        var hostRequested = Listing(7, new WaitingForAgv()) with { Requester = FlowHub.HostLink.Contracts.HostLinkTransports.WorkRequester };

        // 上位の頼みの搬送は、中断しても、画面から「やり直す」を出さない（取りやめだけ。困ったら上位に返す）
        Assert.True(TransportSnapshot.From(hostRequested, null, n => n).HostRequested);
        Assert.False(TransportSnapshot.From(Listing(8, new WaitingForAgv()), null, n => n).HostRequested);
        Assert.False(TransportSnapshot.From(Listing(9, new WaitingForAgv()) with { Requester = FlowHub.WorkPlanning.Contracts.WorkTransports.Requester }, null, n => n).HostRequested);
    }

    [Fact]
    public void ワークの搬送の運ぶものの参照は変わらない内部の番号なので今のIDに引き直して送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))]), new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("e"))])]);
        var renamed = new WorkRecord(new WorkNumber(3), new WorkId("W-9"), WorkForm.Bare, new OnLoader(new LoaderSerialNumber("LD0001")), WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), NeededBy, NeededBy, new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 1));
        var works = new Dictionary<WorkNumber, WorkRecord> { [renamed.Number] = renamed };

        Assert.Equal(new TransportWorkView("W-9", "R1", 1, 2), TransportWorkView.OfCargo("3", works)); // 仮の ID から直したワーク
        Assert.Equal(new TransportWorkView("4", null, 0, 0), TransportWorkView.OfCargo("4", works)); // 記録にない（取り除いた、など）：参照のまま
        Assert.Equal(
            new Dictionary<TransportId, string> { [new TransportId(7)] = "W-9" },
            TransportWorkView.WorkIdsOnTrips(new Dictionary<TransportId, WorkNumber> { [new TransportId(7)] = new(3), [new TransportId(8)] = new(4) }, [renamed]));
    }

    [Fact]
    public void 搬送の途中で記録から外したワークは外したときのIDに記録から外したを添えて送る()
    {
        var removed = new Dictionary<WorkNumber, WorkId> { [new WorkNumber(4)] = new WorkId("W-4") };

        Assert.Equal(new TransportWorkView("W-4（記録から外した）", null, 0, 0), TransportWorkView.OfCargo("4", new Dictionary<WorkNumber, WorkRecord>(), removed));
        Assert.Equal(new TransportWorkView("5", null, 0, 0), TransportWorkView.OfCargo("5", new Dictionary<WorkNumber, WorkRecord>(), removed)); // 覚えていない：参照のまま
    }

    [Fact]
    public void 搬送の一覧は頼んだ側から聞いた中身と受け渡しの相手の名前で画面へ送る形にする()
    {
        var description = new TransportDescription(TransportPurpose.Delivery, TransportMethod.Kanban, [new CargoCount(ConsumableVariety.Of(new VarietyId("DR-5")), 1), new CargoCount(ConsumableVariety.Unknown, 1)], [new ConsumableId("T-1"), new ConsumableId("T-2")]);

        var waiting = TransportSnapshot.From(Listing(3, new WaitingForAgv()), description, n => n.Split(':')[1]);
        var running = TransportSnapshot.From(Listing(4, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.MovingToDestination, Paused: true), new SourceAgv(new AgvSerialNumber("AG0001"))), null, n => n.Split(':')[1]);

        Assert.Equal(new TransportSnapshot(3, "ST0001", "AA0001", NeededBy, "delivery", "kanban", [new CargoCountView("DR-5", 1), new CargoCountView(null, 1)], "waiting", null, Paused: false), waiting);
        // 頼んだ側から中身を聞けなかったものは、目的がわからず、運ぶものは数だけ
        Assert.Equal(new TransportSnapshot(4, "AG0001", "AA0001", NeededBy, null, null, [new CargoCountView(null, 2)], "movingToDestination", "AG0001", Paused: true), running);
        Assert.Null(waiting.Plate);
    }

    [Fact]
    public void プレートの搬送はプレートの種類と置き場所も送る()
    {
        var description = new TransportDescription(TransportPurpose.Delivery, TransportMethod.Kanban, [new CargoCount(ConsumableVariety.Of(new VarietyId("DB-1")), 2)], [])
        {
            Plate = new PlateAtPlace(new PlateTypeId("PL"), new DeviceSerialNumber("BB0001"), 1),
        };

        var snapshot = TransportSnapshot.From(Listing(3, new WaitingForAgv()), description, n => n.Split(':')[1]);

        Assert.Equal(new TransportPlateView("PL", "BB0001", 1), snapshot.Plate);
    }

    [Fact]
    public void 受け渡しの許可を断った搬送にはわけと消耗品を付け変われば違う様子とみなす()
    {
        var refusal = new RefusedTransfer(new TransportId(3), new DeviceSerialNumber("AA0001"), TransferRefusalReason.NotEnoughFreeSlots, [new ConsumableId("T-1")]);
        var listing = Listing(3, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.TransferringAtDestination, Paused: false));

        var refused = TransportSnapshot.From(listing, null, n => n, refusal: refusal);
        var same = TransportSnapshot.From(listing, null, n => n, refusal: refusal with { Consumables = [new ConsumableId("T-1")] });
        var granted = TransportSnapshot.From(listing, null, n => n);

        Assert.Equal("notEnoughFreeSlots", refused.Refusal!.Reason);
        Assert.Equal("ready", refused.Refusal.Retry);
        Assert.Equal("systemStopped", TransportSnapshot.From(listing, null, n => n, refusal: refusal, running: false).Refusal!.Retry);
        Assert.Equal(["T-1"], refused.Refusal.Consumables);
        Assert.Equal(refused, same);
        Assert.NotEqual(refused, granted);
        Assert.Null(granted.Refusal);
    }

    [Fact]
    public void 中断した搬送にだけAGVがまだ動かせない理由を付ける()
    {
        static InterruptedReadiness NotReady(string agv) => InterruptedReadiness.AgvNotIdle;

        var interrupted = TransportSnapshot.From(Listing(5, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.Interrupted, Paused: false)), null, n => n, NotReady);
        var duringTransfer = TransportSnapshot.From(Listing(6, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.InterruptedDuringTransfer, Paused: false)), null, n => n, NotReady);
        var running = TransportSnapshot.From(Listing(7, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.MovingToSource, Paused: false)), null, n => n, NotReady);

        Assert.Equal(("interrupted", "positionReset"), (interrupted.Stage, interrupted.NotReady));
        Assert.Equal(("interruptedDuringTransfer", "positionReset"), (duringTransfer.Stage, duringTransfer.NotReady));
        Assert.Null(running.NotReady);
        Assert.Equal("notAuto", Interrupted(InterruptedReadiness.AgvNotAuto).NotReady);
        Assert.Null(Interrupted(InterruptedReadiness.Ready).NotReady);

        static TransportSnapshot Interrupted(InterruptedReadiness readiness) =>
            TransportSnapshot.From(Listing(5, new AssignedTo(new AgvSerialNumber("AG0001"), AssignedTransportStage.Interrupted, Paused: false)), null, n => n, _ => readiness);
    }

    [Fact]
    public async Task 搬送の一覧が変わったら番号を進めて送る()
    {
        var first = TransportSnapshot.From(Listing(3, new WaitingForAgv()), null, n => n);
        _transports = () => [first];
        Attach();

        _transports = () => [first with { }]; // 中身が同じなら送らない
        await _feed.PublishIfChangedAsync(Token);
        _transports = () => [];
        await _feed.PublishIfChangedAsync(Token);

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal(ScreenFeed.TransportsMethod, sent.Method);
        Assert.Equal(new TransportsSnapshot(2, []), sent.Payload);
    }

    [Fact]
    public void 装置の中とステーションにある消耗品を画面へ送る形にする()
    {
        var at = new DateTimeOffset(2026, 11, 25, 9, 30, 0, TimeSpan.Zero);
        HeldConsumable Held(string id, RecoveryState recovery, bool mismatched = false) =>
            new(new ConsumableId(id), mismatched ? ConsumableVariety.Unknown : ConsumableVariety.Of(new VarietyId("DR-5")), ConsumableCondition.New, mismatched, DiscardRequested: false, recovery);
        var statuses = new ConsumablesStatuses(
            [
                new DeviceStatus(
                    new DeviceSerialNumber("AA0001"), 0, 2, [], [], [], new SlotSummary(2, 0, 0),
                    Processing: [Held("T-1", new NotRecovering()) with { Condition = ConsumableCondition.Used }],
                    StockerSlots:
                    [
                        new StockerSlot(new SlotRef(1, 1), new OccupiedSlot(Held("T-2", new RecoveryNeeded(RecoveryReason.NotInSetting)))),
                        new StockerSlot(new SlotRef(1, 2), new OccupiedSlot(Held("X-9", new RecoveryRequested(), mismatched: true))),
                        new StockerSlot(new SlotRef(2, 1), new EmptySlot()),
                    ],
                    Handover: [],
                    TransferPanel: new PanelId("D1")),
            ],
            [
                new StationStatus(new StationSerialNumber("ST0001"), 1, 0, [], [
                    new StationItem(new ConsumableId("T-3"), ConsumableVariety.Of(new VarietyId("DR-5")), ConsumableCondition.New, at, new ReservedForDelivery(new DeviceSerialNumber("AA0001"))),
                    new StationItem(new ConsumableId("X-1"), ConsumableVariety.Unknown, ConsumableCondition.New, at, new CheckNeeded(NeedsCheckReason.UnregisteredId)),
                    new StationItem(new ConsumableId("U-1"), ConsumableVariety.Of(new VarietyId("DR-5")), ConsumableCondition.Used, at, new NotDeliverable()),
                ], new PanelId("S")),
            ],
            [new VarietyId("DR-5"), new VarietyId("DR-6")]);

        var snapshot = EquipmentStatusSnapshot.From(1, statuses);

        Assert.Equal(["DR-5", "DR-6"], snapshot.Varieties);
        var device = Assert.Single(snapshot.Devices);
        Assert.Equal("D1", device.Panel);
        Assert.Equal("S", Assert.Single(snapshot.Stations).Panel);
        Assert.Equal([new HeldView("T-1", "DR-5", "used", false, false, new RecoveryView("none", null))], device.Processing);
        Assert.Equal(
            [
                new StockerSlotView(1, 1, new HeldView("T-2", "DR-5", "new", false, false, new RecoveryView("needed", "notInSetting"))),
                new StockerSlotView(1, 2, new HeldView("X-9", null, null, true, false, new RecoveryView("requested", null))),
                new StockerSlotView(2, 1, null),
            ],
            device.StockerSlots);
        Assert.Equal(
            [
                new StationItemView("T-3", "DR-5", "new", at, new StationItemStateView("reserved", "AA0001", null)),
                new StationItemView("X-1", null, null, at, new StationItemStateView("needsCheck", null, "unregisteredId")),
                new StationItemView("U-1", "DR-5", "used", at, new StationItemStateView("notDeliverable", null, null)),
            ],
            Assert.Single(snapshot.Stations).Items);
    }

    [Fact]
    public async Task 変わっていなければ送らない()
    {
        _running = true;
        _agvs = () => [Agv1AtP1];
        Attach();

        _agvs = () => [Agv1AtP1 with { }]; // 中身が同じ別の並び
        await _feed.PublishIfChangedAsync(Token);

        Assert.Empty(_broadcast.Sent);
    }

    [Fact]
    public async Task つなぐ前に呼んでも何もしない()
    {
        await _feed.PublishIfChangedAsync(Token);

        Assert.Empty(_broadcast.Sent);
    }

    [Fact]
    public async Task あとから読み始めたものが先に反映されたら先に読み始めた古い様子は捨てる()
    {
        _agvs = () => [Agv1AtP1];
        Attach();

        // 1つめの読み直しは、読んでいる途中で止めておく（そのあいだに AGV が P2 へ動き、2つめの読み直しが先に終わる）
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _agvs = () =>
        {
            reading.Set();
            release.Wait(Token);
            return [Agv1AtP1 with { Panel = "P1" }];
        };
        var first = Task.Run(() => _feed.PublishIfChangedAsync(Token), Token);
        reading.Wait(Token);

        _agvs = () => [Agv1AtP2];
        await _feed.PublishIfChangedAsync(Token);
        release.Set();
        await first;

        var sent = Assert.Single(_broadcast.Sent);
        Assert.Equal([Agv1AtP2], Assert.IsType<AgvsSnapshot>(sent.Payload).Agvs);
        Assert.Contains(_feed.Current(), m => m.Payload is AgvsSnapshot { Version: 2 } s && s.Agvs.SequenceEqual([Agv1AtP2]));
    }

    [Fact]
    public async Task 送れなかったら警告をログに残して続ける()
    {
        _running = true;
        Attach();
        _broadcast.Failure = new IOException("切れた");

        _running = false;
        await _feed.PublishIfChangedAsync(Token);

        // 様子は進めたまま（画面は、次の変化か、つなぎ直したときに最新を受け取る）
        Assert.Contains(_feed.Current(), m => m.Payload is SystemStatusSnapshot { Version: 2 });
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("画面", StringComparison.Ordinal));
    }

    private sealed class RecordingBroadcast : IScreenBroadcast
    {
        private readonly List<(string Method, object Payload)> _sent = [];

        public IReadOnlyList<(string Method, object Payload)> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        public Exception? Failure { get; set; }

        public Task SendAsync(string method, object payload, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            lock (_sent)
            {
                _sent.Add((method, payload));
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>送るものを、AGV の並びは中身で比べる。</summary>
    private sealed class MessageComparer : IEqualityComparer<ScreenMessage>
    {
        public static readonly MessageComparer Instance = new();

        public bool Equals(ScreenMessage? x, ScreenMessage? y) => (x, y) switch
        {
            ({ Payload: AgvsSnapshot a }, { Payload: AgvsSnapshot b }) => x.Method == y.Method && a.Version == b.Version && a.Agvs.SequenceEqual(b.Agvs),
            ({ Payload: MessagesSnapshot a }, { Payload: MessagesSnapshot b }) => x.Method == y.Method && a.Version == b.Version && a.Messages.SequenceEqual(b.Messages),
            ({ Payload: EquipmentStatusSnapshot a }, { Payload: EquipmentStatusSnapshot b }) => x.Method == y.Method && a.Version == b.Version && a.Devices.SequenceEqual(b.Devices) && a.Stations.SequenceEqual(b.Stations),
            ({ Payload: MapViewSnapshot a }, { Payload: MapViewSnapshot b }) => x.Method == y.Method && a.Version == b.Version && a.MapVersion == b.MapVersion && a.Panels.Count == b.Panels.Count && a.Equipment.SequenceEqual(b.Equipment),
            _ => object.Equals(x, y),
        };

        public int GetHashCode(ScreenMessage obj) => obj.Method.GetHashCode(StringComparison.Ordinal);
    }
}
