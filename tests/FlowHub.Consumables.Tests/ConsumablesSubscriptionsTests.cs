using FlowHub.Map.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

public class ConsumablesSubscriptionsTests
{
    private sealed class NoDispatching : IDispatchingService
    {
        public Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken) =>
            Task.FromResult(TravelDistance.Unreachable);

        public bool IsRunning => true;

        public TransferReadiness TransferReadinessOf(TransportId id) => TransferReadiness.Ready;

        public Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingStations : IStationGateway
    {

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConsumableId>>([]);

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => Task.CompletedTask;



        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => Task.CompletedTask;
    }


    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public async Task 配車の搬送の許可の依頼を購読して許可を出す()
    {
        var transfers = new RecordingTransferDesk();
        using var service = new ConsumablesService(new NoDispatching(), transfers, new RecordingStations(), new IgnoringReplenishment(), new IgnoringPublisher(), new FixedTimeProvider());
        service.RegisterStation(new StationLayout(new StationSerialNumber("S1"), new Map.Contracts.PanelId("S"), [ConsumableKind.Peeler]));
        var subscriptions = new EventSubscriptions();
        ConsumablesSubscriptions.Register(subscriptions, service);
        var bus = new InProcessEventBus(subscriptions);

        await bus.PublishAsync(
            new TransferPermissionRequested(
                EventMetadata.Start("test", new FixedTimeProvider()), new TransportId(1), ConsumablesService.Requester, ["C-1"], "station:S1", TransferSide.Load),
            CancellationToken.None);
        await bus.FlushAsync(CancellationToken.None);

        Assert.Equal([new TransportId(1)], transfers.StationGrants.Select(g => g.Transport));
        Assert.Equal([typeof(TransferPermissionRequested), typeof(TransportCanceled), typeof(TransferReported)], subscriptions.SubscribedEventTypes);
    }
}
