using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Simulator;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// シミュレーターの通知を、消耗品の管理に渡す。受け渡しの完了は、Equipment の受け渡しの窓口に渡す（窓口が、許可を出した要求元へイベントで届ける）。
/// 完了のあとに続けて知らせが来る（ストッカーに入れた、など）ので、完了のイベントを届け終えてから返す（本物の通信では、知らせごとに後始末をする）。
/// </summary>
internal sealed class ConsumablesSimulationTarget(ConsumablesService consumables, ITransferDesk transfers, Func<CancellationToken, Task> deliverEvents) : ISimulationTarget
{
    public IReadOnlyList<StationSerialNumber> Stations => consumables.Stations;

    public IReadOnlyList<StationSerialNumber> StationsHandling(VarietyId variety) => consumables.StationsHandling(consumables.KindOf(variety));

    public async Task ReportTransferCompletedAsync(TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken)
    {
        await transfers.ReportTransferCompletedAsync(transport, side, new ConsumablesTransferred(transferred), cancellationToken).ConfigureAwait(false);
        await deliverEvents(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>入れ物の受け渡しの完了（消耗品のスタンダード）は、受け渡しの窓口へ渡す（許可を出した入れ物の記録へ届く）。</summary>
    public async Task ReportContainerTransferredAsync(TransportId transport, TransferSide side, ContainerId container, CancellationToken cancellationToken)
    {
        await transfers.ReportTransferCompletedAsync(transport, side, new ContainerTransferred(container), cancellationToken).ConfigureAwait(false);
        await deliverEvents(cancellationToken).ConfigureAwait(false);
    }

    public Task ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken) =>
        consumables.ReportStoredInStockerAsync(device, id, slot, cancellationToken);

    public Task ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportShippedFromStationAsync(station, id, cancellationToken);

    public bool IsDiscardable(StationSerialNumber station, ConsumableId id) =>
        consumables.TryGetConsumable(id, out var view) && view.Location == new AtStation(station) && view.Condition == ConsumableCondition.Used && !view.NeedsCheck;

    public Task ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken) =>
        consumables.ReportDiscardedFromStationAsync(station, id, cancellationToken);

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
