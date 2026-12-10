using FlowHub.Map.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

public class ConsumablesSubscriptionsTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 配車の搬送の許可の依頼を購読して許可を出す()
    {
        var transfers = new RecordingTransferDesk();
        using var service = ConsumablesFixture.Create(transfers: transfers, time: new FakeTimeProvider(FixedNow));
        service.RegisterStation(new StationLayout(new StationSerialNumber("S1"), new Map.Contracts.PanelId("S"), [ConsumableKind.Peeler]));
        var subscriptions = new EventSubscriptions();
        ConsumablesSubscriptions.Register(subscriptions, service);
        var bus = new InProcessEventBus(subscriptions);

        await bus.PublishAsync(
            new TransferPermissionRequested(
                EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), new TransportId(1), ConsumablesService.Requester, ["C-1"], "station:S1", TransferSide.Load),
            CancellationToken.None);
        await bus.FlushAsync(CancellationToken.None);

        Assert.Equal([new TransportId(1)], transfers.StationGrants.Select(g => g.Transport));
        Assert.Equal([typeof(TransferPermissionRequested), typeof(TransportCanceled), typeof(TransferReported)], subscriptions.SubscribedEventTypes);
    }
}
