using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Simulator;

namespace FlowHub.Api.Composition;

/// <summary>シミュレーターの通知を、消耗品の管理に渡す。</summary>
internal sealed class ConsumablesSimulationTarget(ConsumablesService consumables) : ISimulationTarget
{
    public IReadOnlyList<StationId> Stations => consumables.Stations;

    public Task ReportTransferCompletedAsync(TransportId transport, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
        consumables.ReportTransferCompletedAsync(transport, transferred, cancellationToken);

    public Task ReportShippedFromStationAsync(StationId station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportShippedFromStationAsync(station, id, cancellationToken);

    public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) => consumables.RegisterExpectedArrival(id, variety);

    public Task ReportReadAtStationAsync(StationId station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportReadAtStationAsync(station, id, cancellationToken);
}
