using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Dispatching.Tests;

public class DispatchingSubscriptionsTests
{
    private static readonly AgvSerialNumber Agv = FakeTraffic.SingleAgv;
    private static readonly PanelId A = new("A");
    private static readonly PanelId S = new("S");
    private static readonly PanelId D = new("D");
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    private static EventMetadata Meta() => TestSetup.Meta(Now);

    [Fact]
    public async Task 交通整理のイベントを購読して搬送を進める()
    {
        var map = TestSetup.PublishedMap(
            [new Panel(A, PanelType.Normal, false), new Panel(S, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, S, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)]);
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        var subscriptions = new EventSubscriptions();
        var bus = new InProcessEventBus(subscriptions);
        using var service = new DispatchingService(traffic, map, bus, new FakeTimeProvider(Now));
        DispatchingSubscriptions.Register(subscriptions, service);
        service.RegisterAgv(Agv, new CarrierTypeId("X"), 20, 80);
        await TestSetup.ReportFullBatteryAsync(service, Agv, Now); // 充電残量がわかっている AGV にする
        await service.RequestTransportAsync(
            new TransportOrder("ToolPlanning", ["C-1"], S, "station-1", D, "device-1", new CarrierTypeId("X"), TransportPriority.Unranked, DateTimeOffset.MaxValue),
            CancellationToken.None);

        await bus.PublishAsync(new AgvArrived(Meta(), Agv, S), CancellationToken.None);
        await bus.FlushAsync(CancellationToken.None);

        Assert.Equal(["move S", "lower"], traffic.Calls);
    }

    [Fact]
    public void 交通整理のすべてのイベントを購読する()
    {
        var subscriptions = new EventSubscriptions();
        using var service = new DispatchingService(new FakeTraffic(), InMemoryMap.Create(), new InProcessEventBus(subscriptions), new FakeTimeProvider(Now));

        DispatchingSubscriptions.Register(subscriptions, service);

        Assert.Equal(
            [
                typeof(AgvArrived), typeof(CarrierLowered), typeof(CarrierRaised), typeof(AgvStopped),
                typeof(AgvResumed), typeof(AgvFaulted), typeof(AgvPositionResetCompleted), typeof(AgvBatteryChanged),
                typeof(AgvContactRestored), typeof(ChargingPortReleased),
            ],
            subscriptions.SubscribedEventTypes);
    }
}
