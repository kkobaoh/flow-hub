using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// 置き場所のプレートを、どのステーションに頼むかのテスト（docs/domain.md「ステーション」）。
/// </summary>
/// <remarks>
/// 装置 D1（パネル D、置き場所2枚）と D2（パネル E、置き場所1枚）。ステーション S1（パネル P1）と S2（パネル P2）は、カッターを扱う。
/// カッターはプレート PL（5個載る）。品種 CA はカッター。プレートを運ぶキャリアの種類は plate。
/// </remarks>
public class ToolPlanningPlateRequestTests
{
    private static readonly DeviceId Device = new("D1");
    private static readonly DeviceId Other = new("D2");
    private static readonly StationId S1 = new("S1");
    private static readonly StationId S2 = new("S2");
    private static readonly PanelId P1 = new("P1");
    private static readonly PanelId P2 = new("P2");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ToolPlanningService Planning, ConsumablesService Consumables, FakeDispatching Dispatching, NoStations Stations, RecordingReplenishment Upstream, ManualTimeProvider Time);

    private static async Task<Fixture> SetupAsync(bool plateCarrier = true)
    {
        var time = new ManualTimeProvider(T0);
        var dispatching = new FakeDispatching();
        var stations = new NoStations();
        var upstream = new RecordingReplenishment();
        var consumables = new ConsumablesService(dispatching, new NoDevices(), stations, upstream, new IgnoringPublisher(), time);
        consumables.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 2));
        consumables.RegisterDevice(new DeviceLayout(Other, new PanelId("E"), [], PlatePlaces: 1));
        consumables.RegisterStation(new StationLayout(S1, P1, [ConsumableKind.Cutter]));
        consumables.RegisterStation(new StationLayout(S2, P2, [ConsumableKind.Cutter]));
        consumables.RegisterProcessType(new ProcessTypeId("カット"));
        consumables.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Cutter, new ProcessTypeId("カット"), new PlateCarriage(Plate)));
        consumables.RegisterVariety(CutterA, ConsumableKind.Cutter);
        if (plateCarrier)
        {
            await consumables.SetPlateCarrierAsync(new CarrierTypeId("plate"), None);
        }

        dispatching.Distances[(P1, new PanelId("D"))] = 500;
        dispatching.Distances[(P2, new PanelId("D"))] = 200;
        return new Fixture(new ToolPlanningService(consumables, dispatching, time), consumables, dispatching, stations, upstream, time);
    }

    private static void Stock(Fixture f, StationId station, params string[] ids)
    {
        foreach (var id in ids)
        {
            f.Consumables.RegisterConsumable(new ConsumableId(id), CutterA, ConsumableKind.Cutter, ConsumableCondition.New, new AtStation(station));
        }
    }

    private static Task<StockerSettingResult> SetAsync(Fixture f, DeviceId device, params (int Place, int Count, int? Rank)[] places) =>
        f.Consumables.SetStockerSettingAsync(
            device,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            places.ToDictionary(
                p => p.Place,
                p => new PlatePlaceSetting(new Dictionary<VarietyId, int> { [CutterA] = p.Count }) { Priority = p.Rank is { } rank ? DevicePriority.Rank(rank) : DevicePriority.Unranked }),
            None);

    private static (StationId Station, string Device, int Place)[] Orders(Fixture f) =>
        [.. f.Stations.PlateOrders.Select(o => (o.Station, o.Order.Device.Value, o.Order.Place))];

    [Fact]
    public async Task 空いた置き場所のプレートを作れるステーションのうち装置に近いところに頼む()
    {
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        Stock(f, S2, "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, None);
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 1, None);
        await SetAsync(f, Device, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S2, "D1", 1)], Orders(f));
    }

    [Fact]
    public async Task 古いものからなら載せる品種の一番古いものがあるステーションに頼む()
    {
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        Stock(f, S2, "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, None);
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 1, None);
        await f.Consumables.SetStationSelectionAsync(StationSelectionRule.Oldest, None);
        await SetAsync(f, Device, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S1, "D1", 1)], Orders(f));
    }

    [Fact]
    public async Task 優先度の順に頼み同じ装置のぶんはまとめて頼む()
    {
        var f = await SetupAsync();
        Stock(f, S2, "A-1", "A-2", "A-3");
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 3, None);
        await SetAsync(f, Device, (1, 1, 2), (2, 1, 1));
        await SetAsync(f, Other, (1, 1, null));

        await f.Planning.ReplanAsync(None);

        Assert.Equal([(S2, "D1", 2), (S2, "D1", 1), (S2, "D2", 1)], Orders(f));
    }

    [Fact]
    public async Task どこでも作れなければ1回知らせて頼まず停止中とキャリアを決めていないときは何もしない()
    {
        var f = await SetupAsync();
        Stock(f, S1, "A-1");
        await SetAsync(f, Device, (1, 2, null));

        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        Assert.Empty(f.Stations.PlateOrders);
        Assert.Equal([(CutterA, 1)], f.Upstream.Requests);
        Assert.Equal([(S1, Plate), (S2, Plate)], f.Upstream.EmptyShort);

        var stopped = await SetupAsync();
        stopped.Dispatching.IsRunning = false;
        Stock(stopped, S1, "A-1");
        await stopped.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, None);
        await SetAsync(stopped, Device, (1, 1, null));
        await stopped.Planning.ReplanAsync(None);
        Assert.Empty(stopped.Stations.PlateOrders);

        var noCarrier = await SetupAsync(plateCarrier: false);
        Stock(noCarrier, S1, "A-1");
        await noCarrier.Consumables.ReportEmptyPlatesAsync(S1, Plate, 1, None);
        await SetAsync(noCarrier, Device, (1, 1, null));
        await noCarrier.Planning.ReplanAsync(None);
        Assert.Empty(noCarrier.Stations.PlateOrders);
    }

    /// <summary>D1 の置き場所1（優先度1）に CA を1個。S2 にだけ在庫と空のプレートがあり、S2 に頼んだところまで進める。</summary>
    private static async Task<(Fixture F, PlateRequestId Request)> RequestedAsync()
    {
        var f = await SetupAsync();
        Stock(f, S2, "A-1", "A-2");
        await f.Consumables.ReportEmptyPlatesAsync(S2, Plate, 2, None);
        await SetAsync(f, Device, (1, 1, 1));
        f.Time.Now = T0.AddMinutes(1);
        await f.Planning.ReplanAsync(None);
        var request = Assert.Single(f.Stations.PlateOrders).Order.Id;
        return (f, request);
    }

    [Fact]
    public async Task 作れると応答があるまでは搬送を頼まず応答があったらプレートの搬送を頼む()
    {
        var (f, request) = await RequestedAsync();
        Assert.Empty(f.Dispatching.Orders);

        await f.Consumables.ReportPlateAnswerAsync(request, PlateAnswer.CanMake, None);
        await f.Planning.ReplanAsync(None);
        await f.Planning.ReplanAsync(None);

        var order = Assert.Single(f.Dispatching.Orders).Order;
        Assert.Equal(
            (ConsumablesService.Requester, P2, "station:S2", new PanelId("D"), "device:D1", new CarrierTypeId("plate"), TransportPriority.Rank(1), T0),
            (order.Requester, order.SourcePanel, order.SourceEndpoint, order.DestinationPanel, order.DestinationEndpoint, order.Carrier, order.Priority, order.NeededBy));
        Assert.Equal([$"plate:{request}"], order.CargoRefs);
        var description = f.Planning.DescribeTransports()[Assert.Single(f.Dispatching.Orders).Id];
        Assert.Equal((TransportPurpose.Delivery, TransportMethod.Kanban), (description.Purpose, description.Method));
        Assert.Equal([new CargoCount(ConsumableVariety.Of(CutterA), 1)], description.Cargo);
    }

    [Fact]
    public async Task できた知らせでも搬送を頼み積む前に取りやめになったらまた頼む()
    {
        var (f, request) = await RequestedAsync();
        await f.Consumables.ReportPlateMadeAsync(request, [new ConsumableId("A-1")], None);
        await f.Planning.ReplanAsync(None);
        var first = Assert.Single(f.Dispatching.Orders).Id;

        await f.Planning.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.Start("test", f.Time), first, ConsumablesService.Requester, new AgvId("AGV-1"), Loaded: false), None);

        Assert.Equal(2, f.Dispatching.Orders.Count);
        Assert.Equal([new ConsumableId("A-1")], f.Planning.DescribeTransports()[f.Dispatching.Orders[1].Id].CargoIds);
    }

    [Fact]
    public async Task 設定が変わったらAGVを割り当てる前なら取りやめて頼み直し割り当てたあとならそのまま届ける()
    {
        var (f, request) = await RequestedAsync();
        await f.Consumables.ReportPlateAnswerAsync(request, PlateAnswer.CanMake, None);
        await f.Planning.ReplanAsync(None);
        var transport = Assert.Single(f.Dispatching.Orders).Id;

        await SetAsync(f, Device, (1, 2, 1));
        await f.Planning.ReplanAsync(None);

        Assert.Equal([transport], f.Dispatching.Cancelled);
        Assert.Equal([2], f.Stations.PlateOrders.Select(o => o.Order.Contents.Single().Count).Skip(1));

        var (g, assignedRequest) = await RequestedAsync();
        await g.Consumables.ReportPlateAnswerAsync(assignedRequest, PlateAnswer.CanMake, None);
        await g.Planning.ReplanAsync(None);
        g.Dispatching.Assigned.Add(Assert.Single(g.Dispatching.Orders).Id);

        await SetAsync(g, Device, (1, 2, 1));
        await g.Planning.ReplanAsync(None);

        Assert.Empty(g.Dispatching.Cancelled);
        Assert.Single(g.Stations.PlateOrders);
    }
}
