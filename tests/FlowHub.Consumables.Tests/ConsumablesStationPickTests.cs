using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ステーションに出す消耗品を頼み、返った ID を確かめるテスト（docs/domain/dispatching.md「搬送の優先度」。plan.md SP-1）。
/// </summary>
public class ConsumablesStationPickTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceSerialNumber OtherDevice = new("D2");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly StationSerialNumber OtherStation = new("S2");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");
    private static readonly ConsumableId B1 = new("B-1");
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingStations Stations, RecordingPublisher Events, FakeTimeProvider Time);

    /// <summary>装置 D1・D2、ステーション S1・S2。S1 に A-1、A-2、A-3（品種 A）と B-1（品種 B）。</summary>
    private static Fixture Setup()
    {
        var stations = new RecordingStations();
        var events = new RecordingPublisher();
        var time = new FakeTimeProvider(T0);
        var service = ConsumablesFixture.Create(stations: stations, publisher: events, time: time);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterDevice(new DeviceLayout(OtherDevice, new PanelId("D2"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterStation(new StationLayout(OtherStation, new PanelId("S2"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 4)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        foreach (var id in new[] { A1, A2, A3 })
        {
            service.RegisterConsumable(id, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        }

        service.RegisterConsumable(B1, VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        return new Fixture(service, stations, events, time);
    }

    private static StationPickOrder Order(params (VarietyId Variety, int Count)[] counts) => new([.. counts.Select(c => new PickCount(c.Variety, c.Count))], []);

    [Fact]
    public async Task 品種ごとの個数と指名したものを頼み返った届けられるIDを返す()
    {
        var f = Setup();
        f.Service.Designate(Device, A3, new OperatorName("tester"));
        f.Stations.Answer = [A3, A1, B1];
        var order = new StationPickOrder([new PickCount(VarietyA, 2), new PickCount(VarietyB, 1)], [A3]);

        var result = await f.Service.PickAtStationAsync(Station, Device, order, None);

        Assert.Equal([(Station, order)], f.Stations.Picks);
        Assert.Equal(new StationPickResult([A3, A1, B1], []), result);
        Assert.Empty(f.Events.Published.OfType<StationPickFailed>());
    }

    [Fact]
    public async Task 届けられないIDか数が合わない品種はこの回は届けず知らせる()
    {
        var f = Setup();
        f.Service.ReserveForDelivery(OtherDevice, [A2]); // A-2 は、もう予約済み
        f.Stations.Answer = [A1, A2, B1];

        var result = await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 2), (VarietyB, 1)), None);

        Assert.Equal(new StationPickResult([B1], [VarietyA]), result);
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal((Station, StationPickProblem.Undeliverable, true), (failed.Station, failed.Problem, failed.FirstTime));
        Assert.Equal([VarietyA], failed.Varieties);
        Assert.Equal([A1, A2, B1], failed.Returned);

        f.Stations.Answer = [A1];
        Assert.Equal(new StationPickResult([], [VarietyA]), await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 2)), None)); // 数が合わない
        Assert.False(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime); // 画面で知らせるのは、うまくいくまで1回
    }

    [Fact]
    public async Task ほかのステーションのものや要確認のものや指名がほかの装置のものは届けられない()
    {
        var f = Setup();
        f.Service.RegisterConsumable(new ConsumableId("A-9"), VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(OtherStation));
        f.Service.Designate(OtherDevice, A3, new OperatorName("tester"));

        f.Stations.Answer = [new ConsumableId("A-9")];
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
        f.Stations.Answer = [A3];
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
        f.Stations.Answer = [new ConsumableId("X-1")]; // 記録にない
        Assert.Equal([VarietyA], (await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None)).Refused);
    }

    [Fact]
    public async Task 決まった時間のうちに返ってこなければすべての品種をこの回は届けず知らせ届いたらまた知らせられる()
    {
        var f = Setup();
        f.Stations.HangPick = true;

        var picking = f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1), (VarietyB, 1)), None);
        Assert.False(picking.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(30));
        var result = await picking;

        Assert.Equal(new StationPickResult([], [VarietyA, VarietyB]), result);
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal((StationPickProblem.NoAnswer, true), (failed.Problem, failed.FirstTime));
        Assert.Empty(failed.Returned);

        f.Stations.HangPick = false;
        f.Stations.FailPick = true; // つながらないときも同じ
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        Assert.False(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime);

        f.Stations.FailPick = false;
        f.Stations.Answer = [A1];
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None); // うまくいった
        f.Stations.FailPick = true;
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        Assert.True(f.Events.Published.OfType<StationPickFailed>().Last().FirstTime);
    }

    private static int StockChangedCount(Fixture f) => f.Events.Published.OfType<StockChanged>().Count();

    private static async Task AdvanceAsync(Fixture f, TimeSpan by)
    {
        f.Time.Advance(by);
        await f.Service.WhenTimersIdleAsync();
    }

    [Fact]
    public async Task IDを返さなかったら1分後に1回だけ判断し直しそれでもだめならほかの変化を待つ()
    {
        var f = Setup();
        f.Stations.FailPick = true;
        var before = StockChangedCount(f);

        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        await AdvanceAsync(f, TimeSpan.FromSeconds(59));
        Assert.Equal(before, StockChangedCount(f));
        await AdvanceAsync(f, TimeSpan.FromSeconds(1));
        Assert.Equal(before + 1, StockChangedCount(f)); // 判断し直す

        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None); // 判断し直しても、まただめ
        await AdvanceAsync(f, TimeSpan.FromMinutes(10));
        Assert.Equal(before + 1, StockChangedCount(f)); // もう判断し直さない（ほかの変化を待つ）
        Assert.Single(f.Events.Published.OfType<StationPickFailed>(), e => e.FirstTime); // 画面で知らせるのは今までどおり1回

        f.Stations.FailPick = false;
        f.Stations.Answer = [A1];
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None); // うまくいった
        f.Stations.FailPick = true;
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(1));
        Assert.Equal(before + 2, StockChangedCount(f)); // うまくいったあとは、また1回判断し直す
    }

    [Fact]
    public async Task 空で返ったときや時間切れのときも判断し直し品種ごとに1回だけ()
    {
        var f = Setup();
        var before = StockChangedCount(f);
        f.Stations.Answer = [];
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        f.Stations.HangPick = true;
        var picking = f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1), (VarietyB, 1)), None);
        f.Time.Advance(TimeSpan.FromSeconds(30));
        await picking;

        await AdvanceAsync(f, TimeSpan.FromSeconds(30)); // 空で返った A から1分
        Assert.Equal(before + 1, StockChangedCount(f));
        await AdvanceAsync(f, TimeSpan.FromSeconds(30)); // 時間切れの B から1分（A はもう待っている）
        Assert.Equal(before + 2, StockChangedCount(f));
        await AdvanceAsync(f, TimeSpan.FromMinutes(10));
        Assert.Equal(before + 2, StockChangedCount(f));
    }

    [Fact]
    public async Task 判断し直す前にうまくいったら判断し直さない()
    {
        var f = Setup();
        var before = StockChangedCount(f);
        f.Stations.FailPick = true;
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        f.Stations.FailPick = false;
        f.Stations.Answer = [A1];
        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);

        await AdvanceAsync(f, TimeSpan.FromMinutes(10));

        Assert.Equal(before, StockChangedCount(f));
    }

    [Fact]
    public async Task 判断し直すまでの時間を変えられる()
    {
        var stations = new RecordingStations { FailPick = true };
        var events = new RecordingPublisher();
        var time = new FakeTimeProvider(T0);
        var service = new ConsumablesService(new NoDispatching(), new RecordingTransferDesk(), stations, new IgnoringReplenishment(), events, time) { PickRetryAfter = TimeSpan.FromMinutes(5) };
        var f = new Fixture(service, stations, events, time);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 4)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);

        await service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(4));
        Assert.Equal(0, StockChangedCount(f));
        await AdvanceAsync(f, TimeSpan.FromMinutes(1));

        Assert.Equal(1, StockChangedCount(f));
        Assert.Equal(TimeSpan.FromMinutes(5), service.PickRetryAfter);
        Assert.Equal(TimeSpan.FromMinutes(1), ConsumablesFixture.Create().PickRetryAfter);
    }

    [Fact]
    public void 出してもらう個数は1以上()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PickCount(VarietyA, 0));
    }

    [Fact]
    public async Task 頼むときはそのステーションのもうほかの往復に予約した消耗品を除いてほしいIDとして添える()
    {
        var f = Setup();
        f.Service.ReserveForDelivery(OtherDevice, [A2, A1]);
        f.Stations.Answer = [A3];

        await f.Service.PickAtStationAsync(Station, Device, Order((VarietyA, 1)), None);

        Assert.Equal([A1, A2], Assert.Single(f.Stations.Picks).Order.Excluded);
    }

    [Fact]
    public async Task 返ったIDを確かめ直して届けられる品種に予約を付け届けられなくなった品種は知らせる()
    {
        var f = Setup();
        var order = Order((VarietyA, 1), (VarietyB, 1));
        f.Service.ReserveForDelivery(OtherDevice, [B1]); // 返ったあとに、ほかが予約した

        var result = await f.Service.ReservePickedAsync(Station, Device, order, [A1, B1], None);

        Assert.Equal(new StationPickResult([A1], [VarietyB]), result);
        Assert.True(f.Service.GetStationStock(VarietyA).All(s => s.Consumable != A1)); // A-1 は予約した
        var failed = Assert.Single(f.Events.Published.OfType<StationPickFailed>());
        Assert.Equal(StationPickProblem.Undeliverable, failed.Problem);
        Assert.Equal([VarietyB], failed.Varieties);
    }
}
