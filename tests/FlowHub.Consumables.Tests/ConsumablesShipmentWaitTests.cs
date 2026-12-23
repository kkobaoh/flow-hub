using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 出庫を頼んだのに出た知らせが来ないときの、期限の知らせと取り消しのテスト（docs/domain/consumables.md「消耗品の在庫管理」。2026-12-23 に決定）。
/// </summary>
public class ConsumablesShipmentWaitTests
{
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly VarietyId Variety = new("A");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly OperatorName By = new("tester");
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeTimeProvider _time = new(T0);
    private readonly RecordingPublisher _events = new();
    private readonly RecordingStations _stations = new();
    private readonly ConsumablesService _service;

    public ConsumablesShipmentWaitTests()
    {
        _service = ConsumablesFixture.Create(stations: _stations, publisher: _events, time: _time);
        _service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        _service.RegisterProcessType(new ProcessTypeId("P"));
        _service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        _service.RegisterVariety(Variety, ConsumableKind.GrinderWheel);
        _service.RegisterConsumable(C1, Variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
    }

    private ShipmentOverdue[] Overdue => [.. _events.Published.OfType<ShipmentOverdue>()];

    private async Task AdvanceAsync(int minutes)
    {
        _time.Advance(TimeSpan.FromMinutes(minutes));
        await _service.WhenTimersIdleAsync();
    }

    [Fact]
    public async Task 出庫を頼んでから60分ちょうどで1回だけ知らせる()
    {
        await _service.RequestShipmentAsync(C1, By, None);

        await AdvanceAsync(59);
        Assert.Empty(Overdue);
        await AdvanceAsync(1);
        await AdvanceAsync(120);

        var overdue = Assert.Single(Overdue);
        Assert.Equal((C1, Station, T0), (overdue.Consumable, overdue.Station, overdue.RequestedAt));
    }

    [Fact]
    public async Task 出た知らせが来たら知らせない()
    {
        await _service.RequestShipmentAsync(C1, By, None);
        await AdvanceAsync(30);

        await _service.ReportShippedFromStationAsync(Station, C1, None);
        await AdvanceAsync(120);

        Assert.Empty(Overdue);
    }

    [Fact]
    public async Task 取り消したらまた届けられるものになり判断のやり直しを知らせもう知らせない()
    {
        await _service.RequestShipmentAsync(C1, By, None);
        Assert.Empty(_service.GetStationStock(Variety));

        var result = await _service.CancelShipmentAsync(C1, new OperatorName("other"), None);
        await AdvanceAsync(120);

        Assert.Equal(ShipmentCancelResult.Canceled, result);
        Assert.Equal(C1, Assert.Single(_service.GetStationStock(Variety)).Consumable);
        Assert.Single(_events.Published.OfType<StockChanged>());
        Assert.Empty(Overdue);
    }

    [Fact]
    public async Task 要確認のまま出庫を頼んだものは状態に頼んであることを添え取り消したら外す()
    {
        var x1 = new ConsumableId("X-1");
        await _service.ReportReadAtStationAsync(Station, x1, None); // 未登録の ID
        CheckNeeded StateOfX1() => Assert.IsType<CheckNeeded>(_service.ReadStatuses().Stations.Single().Items.Single(i => i.Id == x1).State);

        Assert.False(StateOfX1().ShipmentRequested);
        await _service.RequestShipmentAsync(x1, By, None);
        Assert.True(StateOfX1().ShipmentRequested);
        await _service.CancelShipmentAsync(x1, By, None);
        Assert.False(StateOfX1().ShipmentRequested);
    }

    [Fact]
    public async Task 取り消したあとはもう一度頼めてそこから数え直す()
    {
        await _service.RequestShipmentAsync(C1, By, None);
        await AdvanceAsync(50);
        await _service.CancelShipmentAsync(C1, By, None);

        Assert.Equal(ShipmentResult.Requested, await _service.RequestShipmentAsync(C1, By, None));
        await AdvanceAsync(59);
        Assert.Empty(Overdue);
        await AdvanceAsync(1);

        Assert.Equal(T0.AddMinutes(50), Assert.Single(Overdue).RequestedAt);
        Assert.Equal(2, _stations.Shipments.Count);
    }

    [Fact]
    public async Task 取り消したあとに出た知らせが来たらふつうの出庫として記録から消す()
    {
        await _service.RequestShipmentAsync(C1, By, None);
        await _service.CancelShipmentAsync(C1, By, None);

        var report = await _service.ReportShippedFromStationAsync(Station, C1, None);

        Assert.Empty(report.Mismatched);
        Assert.False(_service.TryGetConsumable(C1, out _));
    }

    [Fact]
    public async Task 出庫を頼んでいないものと知らない消耗品の取り消しは何も変えずに断る()
    {
        Assert.Equal(ShipmentCancelResult.NotRequested, await _service.CancelShipmentAsync(C1, By, None));
        Assert.Equal(ShipmentCancelResult.NotRequested, await _service.CancelShipmentAsync(new ConsumableId("C-9"), By, None));

        Assert.Empty(_events.Published);
    }
}
