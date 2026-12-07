using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Simulator;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>シミュレーターの通知を、消耗品の管理に渡す。</summary>
internal sealed class ConsumablesSimulationTarget(ConsumablesService consumables) : ISimulationTarget
{
    public IReadOnlyList<StationSerialNumber> Stations => consumables.Stations;

    public IReadOnlyList<StationSerialNumber> StationsHandling(VarietyId variety) => consumables.StationsHandling(consumables.KindOf(variety));

    public Task ReportTransferCompletedAsync(TransportId transport, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken) =>
        consumables.ReportTransferCompletedAsync(transport, transferred, cancellationToken);

    public Task ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken) =>
        consumables.ReportStoredInStockerAsync(device, id, slot, cancellationToken);

    public Task ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportShippedFromStationAsync(station, id, cancellationToken);

    public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) => consumables.RegisterExpectedArrival(id, variety);

    public Task ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportReadAtStationAsync(station, id, cancellationToken);

    public IReadOnlyList<StationStock> GetStationStock(VarietyId variety) => consumables.GetStationStock(variety);

    public int EmptyPlates(StationSerialNumber station, PlateTypeId plateType) => consumables.EmptyPlates(station, plateType);

    public Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken) =>
        consumables.ReportEmptyPlatesAsync(station, plateType, count, number, cancellationToken);

    public Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken) =>
        consumables.ReportPlateAnswerAsync(request, answer, cancellationToken);

    public Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken) =>
        consumables.ReportPlateMadeAsync(request, made, cancellationToken);

    public bool TryGetPlateRequest(PlateRequestId request, [NotNullWhen(true)] out PlateRequestRecord? record)
    {
        record = consumables.PlateRequest(request);
        return record is not null;
    }

    public bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [NotNullWhen(true)] out PlateTypeId? plateType) =>
        consumables.TryGetPlacedPlate(device, place, out plateType);

    public Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken) =>
        consumables.ReportPlateRecoveryRequestedAsync(device, place, cancellationToken);

    public bool TryGetVariety(ConsumableId id, [NotNullWhen(true)] out VarietyId? variety)
    {
        variety = consumables.TryGetConsumable(id, out var view) ? view.Variety : null;
        return variety is not null;
    }
}
