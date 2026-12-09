using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

public class ToolPlanningSubscriptionsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task 在庫が変わったら判断をやり直し搬送の完了を受けたら要求を忘れる()
    {
        // 消耗品の管理が公開する StockChanged を、同じバスで搬送計画が受ける
        var time = new ManualTimeProvider(T0);
        var dispatching = new FakeDispatching();
        var subscriptions = new EventSubscriptions();
        var bus = new InProcessEventBus(subscriptions);
        var stations = new NoStations();
        using var consumables = new ConsumablesService(dispatching, new RecordingTransferDesk(), stations, new RecordingReplenishment(), bus, time);
        stations.PickFrom(consumables);
        using var planning = new ToolPlanningService(consumables, dispatching, new IgnoringPublisher(), time);
        ToolPlanningSubscriptions.Register(subscriptions, planning);

        var device = new DeviceSerialNumber("D1");
        var variety = new VarietyId("A");
        consumables.RegisterDevice(new DeviceLayout(device, new PanelId("D"), SlotsPerStocker: [3]));
        consumables.RegisterStation(new StationLayout(new StationSerialNumber("S1"), new PanelId("S"), [ConsumableKind.Peeler]));
        consumables.RegisterProcessType(new ProcessTypeId("P"));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        consumables.RegisterVariety(variety, ConsumableKind.Peeler);
        consumables.RegisterExpectedArrival(new ConsumableId("A-1"), variety);
        await consumables.ReportReadAtStationAsync(new StationSerialNumber("S1"), new ConsumableId("A-1"), None);

        await consumables.SetStockerSettingAsync(device, new Dictionary<VarietyId, int> { [variety] = 1 }, None);
        await bus.FlushAsync(None);

        Assert.Equal([["A-1"]], dispatching.ActiveOrders.Select(o => o.CargoRefs));

        // 2回のやり直しで出し直しているので、残っている要求の ID で完了を知らせる
        dispatching.AssignAll();
        var active = dispatching.Orders.Single(o => !dispatching.Cancelled.Contains(o.Id)).Id;
        await bus.PublishAsync(new TransportCompleted(EventMetadata.Start("test", time), active, ConsumablesService.Requester), None);
        await bus.FlushAsync(None);
        var callsBefore = dispatching.CancelCalls;
        await planning.ReplanAsync(None);

        Assert.Equal([typeof(StockChanged), typeof(TransportCompleted), typeof(OperationStarted), typeof(TransportCanceled)], subscriptions.SubscribedEventTypes);
        Assert.Equal(callsBefore, dispatching.CancelCalls); // 完了した搬送は、もう取りやめようとしない
    }

    [Fact]
    public async Task 運転を始めたら判断をやり直す()
    {
        var time = new ManualTimeProvider(T0);
        var dispatching = new FakeDispatching();
        var subscriptions = new EventSubscriptions();
        var bus = new InProcessEventBus(subscriptions);
        var replenishment = new RecordingReplenishment();
        var stations = new NoStations();
        using var consumables = new ConsumablesService(dispatching, new RecordingTransferDesk(), stations, replenishment, new IgnoringPublisher(), time);
        stations.PickFrom(consumables);
        using var planning = new ToolPlanningService(consumables, dispatching, new IgnoringPublisher(), time);
        ToolPlanningSubscriptions.Register(subscriptions, planning);
        var device = new DeviceSerialNumber("D1");
        var variety = new VarietyId("A");
        consumables.RegisterDevice(new DeviceLayout(device, new PanelId("D"), SlotsPerStocker: [3]));
        consumables.RegisterProcessType(new ProcessTypeId("P"));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.Peeler, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        consumables.RegisterVariety(variety, ConsumableKind.Peeler);
        await consumables.SetStockerSettingAsync(device, new Dictionary<VarietyId, int> { [variety] = 1 }, None);

        await bus.PublishAsync(new OperationStarted(EventMetadata.Start("operation", time)), None);
        await bus.FlushAsync(None);

        Assert.Equal([(variety, 1)], replenishment.Requests); // ステーションにないので補充を頼んだ
    }
}
