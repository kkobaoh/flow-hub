using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;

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
}
