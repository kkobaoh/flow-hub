using FlowHub.Api.Composition.Screens;
using FlowHub.Identity.Contracts;

namespace FlowHub.Api.Tests;

public class ScreenAccessTests
{
    /// <summary>画面へ送るときと同じ、項目の名前の付け方（先頭を小文字にする）。</summary>
    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Fact]
    public void マップだけを許可された利用者には搬送と在庫のデータを送らない()
    {
        var agv = new AgvSnapshot("AG0001", "P1", 0, "idle", "auto", false, 80)
        {
            Transport = new(1, "from", "to", "moving", false),
        };
        var visible = Assert.IsType<AgvsSnapshot>(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, new AgvsSnapshot(1, [agv])), ["viewMap"]));
        Assert.Null(Assert.Single(visible.Agvs).Transport);
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.EquipmentMethod, new EquipmentStatusSnapshot(1, [], [], ["品種"])), ["viewMap"]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, new AgvsSnapshot(1, [agv])), []));
    }

    [Fact]
    public void マップの編集だけを許可された利用者にはワークの設定を送らずワークの一覧はワークの閲覧があるときだけ送る()
    {
        var configuration = new ConfigurationSnapshot(1, [], [], [], [], [], [])
        {
            WorkSizes = ["12インチ"],
            FrameTypes = ["FR"],
            DeviceWorkSettings = [new DeviceWorkSettingWire("AA0001", "bare", "framed", 1)],
            Loaders = [new LoaderWire("LD0001", "L1", "LD", "bare", "framed", 2)],
            Recipes = [new RecipeWire("R1", [[new RecipeDeviceWire("AA0001", "d")]])],
        };
        var message = new ScreenMessage(ScreenFeed.ConfigurationMethod, configuration);

        var full = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, ["viewConsumableConfig"]));
        Assert.Single(full.Recipes);
        var locations = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, ["viewMapEdit"]));
        Assert.True(locations.LocationsOnly);
        Assert.Empty(locations.WorkSizes);
        Assert.Empty(locations.FrameTypes);
        Assert.Empty(locations.DeviceWorkSettings);
        Assert.Empty(locations.Recipes);
        Assert.Equal([new LoaderWire("LD0001", "L1", "LD", null, null, null)], locations.Loaders); // 場所（受け渡しパネル）と種類だけ

        var works = new ScreenMessage(ScreenFeed.WorksMethod, WorksSnapshot.From(1, WorksScreenState.Empty));
        Assert.NotNull(ScreenAccess.Project(works, ["viewWorks"]));
        Assert.Null(ScreenAccess.Project(works, ["viewConsumableConfig"]));
    }

    // ---- 装置とステーションの様子 ----

    private static readonly DeviceStatusView DeviceStatus = new(
        "AA0001",
        Shortage: 3,
        CollectWaiting: 2,
        MismatchedSlots: [new SlotView(1, 1)],
        SetupErrors: ["DR-9"],
        Stocker: [new StockerLineView("DR-5", 2, 1, 1)],
        Slots: new SlotSummaryView(2, 1, 1),
        Processing: [Held("C-9")],
        StockerSlots: [new StockerSlotView(1, 1, Held("C-1")), new StockerSlotView(1, 2, null)],
        Handover: [Held("C-8")],
        Panel: "D");

    private static readonly StationStatusView StationStatus = new(
        "ST0001",
        NeedsCheck: 1,
        ReplenishWaiting: 4,
        Stock: [new StationLineView("DR-5", 3, 1, 4)],
        Items: [],
        Panel: "S");

    private static HeldView Held(string id) => new(id, "DR-5", null, false, false, new RecoveryView("none", null));

    private static EquipmentStatusSnapshot ProjectEquipment(params string[] permissions) =>
        Assert.IsType<EquipmentStatusSnapshot>(ScreenAccess.Project(
            new(ScreenFeed.EquipmentMethod, new EquipmentStatusSnapshot(1, [DeviceStatus], [StationStatus], ["DR-5"])), permissions));

    [Fact]
    public void 装置とステーションの様子は消耗品の閲覧だけなら装置の空きスロットと受け渡しパネルだけを送る()
    {
        var visible = ProjectEquipment(PermissionName.ViewConsumables);

        var device = Assert.Single(visible.Devices);
        Assert.Equal(("AA0001", "D"), (device.SerialNumber, device.Panel));
        Assert.Equal([new StockerSlotView(1, 2, null)], device.StockerSlots); // 空きスロットだけ（入れ先を選ぶため）
        Assert.Equal((0, 0), (device.Shortage, device.CollectWaiting));
        Assert.Empty(device.MismatchedSlots);
        Assert.Empty(device.SetupErrors);
        Assert.Empty(device.Stocker);
        Assert.Equal(new SlotSummaryView(0, 0, 0), device.Slots);
        Assert.Empty(device.Processing);
        Assert.Empty(device.Handover);

        var station = Assert.Single(visible.Stations);
        Assert.Equal(("ST0001", "S"), (station.SerialNumber, station.Panel));
        Assert.Equal((0, 0), (station.NeedsCheck, station.ReplenishWaiting));
        Assert.Empty(station.Stock);
        Assert.Empty(station.Items);
        Assert.Equal(["DR-5"], visible.Varieties);
    }

    [Fact]
    public void 装置とステーションの様子は装置の閲覧だけなら装置だけをステーションの閲覧だけならステーションだけをそのまま送る()
    {
        var devices = ProjectEquipment(PermissionName.ViewDevices);
        Assert.Same(DeviceStatus, Assert.Single(devices.Devices));
        Assert.Empty(devices.Stations);

        var stations = ProjectEquipment(PermissionName.ViewStation);
        Assert.Empty(stations.Devices);
        Assert.Same(StationStatus, Assert.Single(stations.Stations));
    }

    [Fact]
    public void 装置の閲覧と消耗品の閲覧があれば装置はそのままステーションは受け渡しパネルだけを送る()
    {
        var visible = ProjectEquipment(PermissionName.ViewDevices, PermissionName.ViewConsumables);

        Assert.Same(DeviceStatus, Assert.Single(visible.Devices));
        var station = Assert.Single(visible.Stations);
        Assert.Equal(("ST0001", "S"), (station.SerialNumber, station.Panel));
        Assert.Empty(station.Stock);
    }

    // ---- マップ ----

    private static readonly MapViewSnapshot Map = new(
        1,
        MapVersion: 3,
        PanelSizeMm: 1000,
        Panels:
        [
            new PanelView("A", "Normal", true, null, 0, 1, 10, 20),
            new PanelView("S", "Transfer", false, null, 0, 0, 30, 40),
            new PanelView("X", "SpecialTransfer", false, 215, 1, 1, 50, 60),
        ],
        Connections: [new ConnectionView("A", "S", 800, 0, false)],
        Equipment: [new EquipmentView("ST0001", "station", "S", new OutlineView(0, 0, 100, 100))]);

    [Theory]
    [InlineData(PermissionName.ViewMap)]
    [InlineData(PermissionName.ViewMapEdit)]
    public void マップはマップの閲覧かマップの編集の閲覧があればそのまま送る(string permission)
    {
        Assert.Same(Map, ScreenAccess.Project(new(ScreenFeed.MapMethod, Map), [permission]));
    }

    [Fact]
    public void マップは消耗品の構成の閲覧だけなら受け渡しパネルのIDと種類だけを送る()
    {
        var visible = Assert.IsType<MapViewSnapshot>(ScreenAccess.Project(new(ScreenFeed.MapMethod, Map), [PermissionName.ViewConsumableConfig]));

        // 装置とステーションの受け渡しパネルを選ぶのに要るぶんだけ（並びと、つながりと、外形は送らない）
        Assert.Equal(
            [new PanelView("S", "Transfer", false, null, 0, 0, 0, 0), new PanelView("X", "SpecialTransfer", false, null, 0, 0, 0, 0)],
            visible.Panels);
        Assert.Empty(visible.Connections);
        Assert.Empty(visible.Equipment);
        Assert.Equal((3, 1000), (visible.MapVersion, visible.PanelSizeMm));
    }

    [Fact]
    public void マップはどの閲覧もなければ送らない()
    {
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.MapMethod, Map), [PermissionName.ViewTransports, PermissionName.ViewConsumables]));
    }

    // ---- 構成 ----

    [Fact]
    public void 構成は消耗品の閲覧がなければ品種の在庫を送らず消耗品の閲覧があればそのまま送る()
    {
        var configuration = new ConfigurationSnapshot(1, ["P"], [], [], [new VarietyView("DR-5", "grinderWheel", ["E-1"], ["C-1"], true)], [], []);
        var message = new ScreenMessage(ScreenFeed.ConfigurationMethod, configuration);

        var withoutStock = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, [PermissionName.ViewConsumableConfig]));
        Assert.Equal([new VarietyView("DR-5", "grinderWheel", ["E-1"], [], true).WithoutStocked()], withoutStock.Varieties); // 在庫は送らず、隠した印を付ける
        Assert.False(withoutStock.LocationsOnly);
        Assert.Equal(["P"], withoutStock.ProcessTypes);

        Assert.Same(configuration, ScreenAccess.Project(message, [PermissionName.ViewConsumableConfig, PermissionName.ViewConsumables]));
        Assert.Null(ScreenAccess.Project(message, [PermissionName.ViewConsumables]));
    }

    [Fact]
    public void 構成はマップの編集の閲覧だけなら装置とステーションの場所だけを送る()
    {
        var configuration = new ConfigurationSnapshot(
            1,
            ["P"],
            [],
            [],
            [new VarietyView("DR-5", "grinderWheel", [], [], true)],
            [new DeviceConfigurationWire("AA0001", "D", [2], [new SlotView(1, 1)], true)],
            [new StationConfigurationWire("ST0001", "S", true)]);

        var locations = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(new(ScreenFeed.ConfigurationMethod, configuration), [PermissionName.ViewMapEdit]));

        Assert.True(locations.LocationsOnly);
        Assert.Empty(locations.ProcessTypes);
        Assert.Empty(locations.Varieties);
        var device = Assert.Single(locations.Devices);
        Assert.Equal(("AA0001", "D", false), (device.SerialNumber, device.Panel, device.InUse));
        Assert.Empty(device.Slots);
        Assert.Empty(device.Occupied);
        Assert.Equal([new StationConfigurationWire("ST0001", "S", false)], locations.Stations.Select(s => new StationConfigurationWire(s.SerialNumber, s.Panel, s.InUse)));
    }

    // ---- メッセージ ----

    [Fact]
    public void メッセージは見てよいものだけに絞り見る権限の決まっていないものは利用者の管理者にだけ送る()
    {
        var at = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var forMap = new MessageSnapshot(1, at, new("マップ", "マップ"), new("", "")) { RequiredPermission = PermissionName.ViewMap };
        var forDevices = new MessageSnapshot(2, at, new("装置", "装置"), new("", "")) { RequiredPermission = PermissionName.ViewDevices };
        var forAdmin = new MessageSnapshot(3, at, new("管理", "管理"), new("", ""));
        var message = new ScreenMessage(ScreenFeed.MessagesMethod, new MessagesSnapshot(7, [forMap, forDevices, forAdmin]));

        MessagesSnapshot Visible(params string[] permissions) => Assert.IsType<MessagesSnapshot>(ScreenAccess.Project(message, permissions));

        Assert.Equal([forMap], Visible(PermissionName.ViewMap).Messages);
        Assert.Equal([forMap, forDevices], Visible(PermissionName.ViewDevices, PermissionName.ViewMap).Messages); // 届いた順のまま
        Assert.Equal([forAdmin], Visible(PermissionName.UserAdmin).Messages);
        Assert.Empty(Visible().Messages); // 見てよいものがなくても、番号を進めるために空で送る
        Assert.Equal(7, Visible().Version);
    }

    // ---- 運転状態、搬送、消耗品、AGV ----

    [Fact]
    public void 上位との連携の様子は画面の頭に出すので運転状態と同じくだれにでも送る()
    {
        var hostLink = new HostLinkSnapshot(1, "standard", "integrated", "disconnected");

        Assert.Same(hostLink, ScreenAccess.Project(new(ScreenFeed.HostLinkMethod, hostLink), []));
    }

    [Fact]
    public void コネクテッドの装置の様子はワークか地図の閲覧があれば送り待っている頼みは搬送の閲覧があれば送る()
    {
        var watch = new WorkWatchSnapshot(
            3,
            [new WatchedDeviceWire("FR0001", "heard", "heard", true, ["W-1"], ["W-2"])],
            [new WatchedLoaderWire("LD0001", "neverHeard", false, [])],
            [new WaitingTransportWire("C-1", "W-3", new WatchedPlaceWire("loader", "LD0001"), new WatchedPlaceWire("device", "FR0001"), "destinationNotAccepting")]);
        WorkWatchSnapshot? Visible(params string[] permissions) => (WorkWatchSnapshot?)ScreenAccess.Project(new(ScreenFeed.WorkWatchMethod, watch), permissions);

        Assert.Null(Visible());
        Assert.Null(Visible(PermissionName.ViewConsumables));
        Assert.Equal(watch with { Waiting = [] }, Visible(PermissionName.ViewWorks));
        Assert.Equal(watch with { Waiting = [] }, Visible(PermissionName.ViewMap));
        Assert.Equal(watch with { Devices = [], Loaders = [] }, Visible(PermissionName.ViewTransports));
        Assert.Equal(watch, Visible(PermissionName.ViewWorks, PermissionName.ViewTransports));
    }

    [Fact]
    public void コネクテッドの見える化の読み元を画面へ送る形にする()
    {
        var fr1 = new FlowHub.Equipment.Contracts.DeviceSerialNumber("FR0001");
        var dc1 = new FlowHub.Equipment.Contracts.DeviceSerialNumber("DC0001");
        var ld1 = new FlowHub.Equipment.Contracts.LoaderSerialNumber("LD0001");
        var (w1, w2, w3) = (new FlowHub.Works.Contracts.WorkId("W-1"), new FlowHub.Works.Contracts.WorkId("W-2"), new FlowHub.Works.Contracts.WorkId("W-3"));
        var state = new HostWorkWatchState(
            new FlowHub.HostLink.Contracts.HostEquipmentWatch(
                [
                    new(fr1, FlowHub.HostLink.Contracts.HostDeviceCondition.Heard(FlowHub.HostLink.Contracts.HostHeardSignals.Both, true, [w1], [w2])),
                    new(dc1, FlowHub.HostLink.Contracts.HostDeviceCondition.NeverHeard),
                ],
                [new(ld1, FlowHub.HostLink.Contracts.HostLoaderCondition.Heard(false, [w3]))]),
            [
                new(
                    new FlowHub.HostLink.Contracts.HostCommandId("C-1"),
                    w3,
                    FlowHub.HostLink.Contracts.HostPlace.Of(FlowHub.Works.Contracts.WorkAcceptor.Device(fr1)),
                    FlowHub.HostLink.Contracts.HostPlace.Of(FlowHub.Works.Contracts.WorkAcceptor.Loader(ld1)),
                    FlowHub.HostLink.Contracts.HostTransportProgress.Waiting,
                    FlowHub.HostLink.Contracts.HostWaitingReason.SourceNotFinished),
            ]);

        Assert.Equal(
            new WorkWatchSnapshot(
                5,
                [new WatchedDeviceWire("DC0001", "neverHeard", "neverHeard", false, [], []), new WatchedDeviceWire("FR0001", "heard", "heard", true, ["W-1"], ["W-2"])],
                [new WatchedLoaderWire("LD0001", "heard", false, ["W-3"])],
                [new WaitingTransportWire("C-1", "W-3", new WatchedPlaceWire("device", "FR0001"), new WatchedPlaceWire("loader", "LD0001"), "sourceNotFinished")]),
            state.ToSnapshot(5));
        Assert.Equal(new WorkWatchSnapshot(1, [], [], []), HostWorkWatchState.Nothing.ToSnapshot(1));
        Assert.Equal(state, new HostWorkWatchState(state.Equipment, [.. state.HeldBack])); // 中身で比べる（変わったときだけ、画面へ送る）
    }

    [Fact]
    public void コネクテッドの加工が終わる見込みと待ち時間の実績と先回りのAGVを画面へ送る形にしワークか地図の閲覧があれば送る()
    {
        var fr1 = new FlowHub.Equipment.Contracts.DeviceSerialNumber("FR0001");
        var dc1 = new FlowHub.Equipment.Contracts.DeviceSerialNumber("DC0001");
        var w1 = new FlowHub.Works.Contracts.WorkId("W-1");
        var expected = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var loadedAt = new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero);
        var equipment = new FlowHub.HostLink.Contracts.HostEquipmentWatch(
            [
                new(fr1, FlowHub.HostLink.Contracts.HostDeviceCondition.Heard(FlowHub.HostLink.Contracts.HostHeardSignals.AcceptanceOnly, false, [w1], [])),
                new(dc1, FlowHub.HostLink.Contracts.HostDeviceCondition.NeverHeard),
            ],
            []);
        var timing = new FlowHub.HostLink.Contracts.HostTimingWatch(
            [
                new(
                    fr1,
                    FlowHub.HostLink.Contracts.HostFinishForecast.Expected(w1, expected),
                    new(2, TimeSpan.FromSeconds(90), FlowHub.HostLink.Contracts.HostLatestPickupWait.Of(TimeSpan.FromSeconds(120), loadedAt))),
                new(dc1, FlowHub.HostLink.Contracts.HostFinishForecast.None, FlowHub.HostLink.Contracts.HostPickupWaitSummary.None),
            ],
            [
                new(fr1, new FlowHub.Traffic.Contracts.AgvSerialNumber("AG0001"), w1, FlowHub.HostLink.Contracts.HostPrepositionBasis.Forecast(expected)),

                // 「加工が終わった」の知らせで寄せたもの（見込みはない）
                new(dc1, new FlowHub.Traffic.Contracts.AgvSerialNumber("AG0002"), new FlowHub.Works.Contracts.WorkId("W-2"), FlowHub.HostLink.Contracts.HostPrepositionBasis.Finished(loadedAt)),
            ]);
        var state = new HostWorkWatchState(equipment, []) { Timing = timing };

        var snapshot = state.ToSnapshot(2);

        Assert.Equal(
            new WorkWatchSnapshot(
                2,
                [
                    new WatchedDeviceWire("DC0001", "neverHeard", "neverHeard", false, [], []),
                    new WatchedDeviceWire("FR0001", "heard", "neverHeard", false, ["W-1"], []) { ExpectedFinishAt = expected, PickupWaits = new(2, 90, 120, loadedAt) },
                ],
                [],
                [])
            {
                Prepositions =
                [
                    new WatchedPrepositionWire("DC0001", "AG0002", "W-2", null, loadedAt),
                    new WatchedPrepositionWire("FR0001", "AG0001", "W-1", expected, null),
                ],
            },
            snapshot);
        Assert.Equal(new WatchedPickupWaitsWire(0, null, null, null), snapshot.Devices[0].PickupWaits);
        Assert.NotEqual(state, new HostWorkWatchState(equipment, [])); // 見込みや先回りが変わったら、画面へ送る

        // 画面へ送る JSON の項目の名前
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot, WebJson);
        Assert.Contains("\"expectedFinishAt\":\"2026-12-14T10:00:00+00:00\"", json, StringComparison.Ordinal);
        Assert.Contains("\"pickupWaits\":{\"todayCount\":2,\"todayAverageSeconds\":90,\"latestSeconds\":120,\"latestAt\":\"2026-12-14T09:30:00+00:00\"}", json, StringComparison.Ordinal);
        Assert.Contains(
            "\"prepositions\":[{\"deviceSerialNumber\":\"DC0001\",\"agv\":\"AG0002\",\"workId\":\"W-2\",\"expectedFinishAt\":null,\"finishedAt\":\"2026-12-14T09:30:00+00:00\"},"
            + "{\"deviceSerialNumber\":\"FR0001\",\"agv\":\"AG0001\",\"workId\":\"W-1\",\"expectedFinishAt\":\"2026-12-14T10:00:00+00:00\",\"finishedAt\":null}]",
            json,
            StringComparison.Ordinal);

        WorkWatchSnapshot? Visible(params string[] permissions) => (WorkWatchSnapshot?)ScreenAccess.Project(new(ScreenFeed.WorkWatchMethod, snapshot), permissions);
        Assert.Equal(snapshot, Visible(PermissionName.ViewWorks));
        Assert.Equal(snapshot, Visible(PermissionName.ViewMap));
        Assert.Equal(snapshot with { Devices = [], Prepositions = [] }, Visible(PermissionName.ViewTransports)); // 搬送の閲覧だけなら、先回りの AGV は送らない
    }

    [Fact]
    public void 運転状態はだれにでも送り搬送と消耗品とAGVの登録はそれぞれの閲覧があるときだけ送る()
    {
        var status = new SystemStatusSnapshot(1, "stopped");
        var transports = new TransportsSnapshot(1, []);
        var consumables = new ConsumablesSnapshot(1, []);
        var fleet = new FleetSnapshot(1, [], [], new ChargeDefaultsView(20, 80), []);

        Assert.Same(status, ScreenAccess.Project(new(ScreenFeed.SystemStatusMethod, status), []));
        Assert.Same(transports, ScreenAccess.Project(new(ScreenFeed.TransportsMethod, transports), [PermissionName.ViewTransports]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.TransportsMethod, transports), [PermissionName.ViewConsumables]));
        Assert.Same(consumables, ScreenAccess.Project(new(ScreenFeed.ConsumablesMethod, consumables), [PermissionName.ViewConsumables]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.ConsumablesMethod, consumables), [PermissionName.ViewTransports]));
        Assert.Same(fleet, ScreenAccess.Project(new(ScreenFeed.FleetMethod, fleet), [PermissionName.ViewAgvs]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.FleetMethod, fleet), [PermissionName.ViewMap]));
    }

    [Fact]
    public void AGVの様子はマップの閲覧と搬送の閲覧があれば搬送もそのまま送る()
    {
        var agvs = new AgvsSnapshot(1, [new AgvSnapshot("AG0001", "P1", 0, "idle", "auto", false, 80) { Transport = new(1, "from", "to", "moving", false) }]);

        Assert.Same(agvs, ScreenAccess.Project(new(ScreenFeed.AgvsMethod, agvs), [PermissionName.ViewMap, PermissionName.ViewTransports]));
        Assert.Null(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, agvs), [PermissionName.ViewTransports])); // 搬送の閲覧だけでは、AGV の様子は送らない
    }

    [Fact]
    public void AGVの搬送を搬送の閲覧がなくて隠したときはないと区別できる隠した印を付ける()
    {
        var busy = new AgvSnapshot("AG0001", "P1", 0, "idle", "auto", false, 80) { Transport = new(1, "from", "to", "moving", false) };
        var free = new AgvSnapshot("AG0002", "P2", 0, "idle", "auto", false, 80);
        var agvs = new AgvsSnapshot(1, [busy, free]);

        var hidden = Assert.IsType<AgvsSnapshot>(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, agvs), [PermissionName.ViewMap]));
        Assert.All(hidden.Agvs, a => Assert.Equal((null, true), (a.Transport, a.TransportHidden))); // 搬送があるかないかも見せない

        var shown = Assert.IsType<AgvsSnapshot>(ScreenAccess.Project(new(ScreenFeed.AgvsMethod, agvs), [PermissionName.ViewMap, PermissionName.ViewTransports]));
        Assert.All(shown.Agvs, a => Assert.False(a.TransportHidden));
    }

    [Fact]
    public void 品種の在庫にあるIDを消耗品の閲覧がなくて隠したときはないと区別できる隠した印を付ける()
    {
        var configuration = new ConfigurationSnapshot(1, ["P"], [], [], [new VarietyView("DR-5", "grinderWheel", ["E-1"], ["C-1"], true)], [], []);
        var message = new ScreenMessage(ScreenFeed.ConfigurationMethod, configuration);

        var hidden = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, [PermissionName.ViewConsumableConfig]));
        Assert.True(Assert.Single(hidden.Varieties).StockedHidden);

        var shown = Assert.IsType<ConfigurationSnapshot>(ScreenAccess.Project(message, [PermissionName.ViewConsumableConfig, PermissionName.ViewConsumables]));
        Assert.False(Assert.Single(shown.Varieties).StockedHidden);
    }

    [Fact]
    public void 知らない中身は送らない()
    {
        Assert.Null(ScreenAccess.Project(new("unknown", "中身"), [PermissionName.ViewMap, PermissionName.UserAdmin]));
    }
}
