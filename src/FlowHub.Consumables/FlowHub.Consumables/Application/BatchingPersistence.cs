using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ロックの中の書き込みをためておき、<see cref="Flush"/> で1つの束（<see cref="IConsumablesPersistence.SaveTogether"/>）として残す包み
/// （変わったものの束を1回で渡す。R13。2026-12-21）。ロックの中でだけ使う（ロックが、ためる・残すの順番を守る）。
/// </summary>
internal sealed class BatchingPersistence(IConsumablesPersistence inner) : IConsumablesPersistence
{
    private readonly List<Action<IConsumablesPersistence>> _pending = [];

    /// <summary>まだ残していない書き込みがあるか。</summary>
    public bool HasPending => _pending.Count > 0;

    /// <summary>ためた書き込みを、1つの束で残す。残せても残せなくても、ためたものは捨てる（残せなければ例外をそのまま返す）。</summary>
    /// <param name="alsoInside">同じ束の中で、最後に行う書き込み（これまでの動きなど。なければ null）。</param>
    public void Flush(Action? alsoInside = null)
    {
        if (_pending.Count == 0 && alsoInside is null)
        {
            return;
        }

        Action<IConsumablesPersistence>[] writes = [.. _pending];
        _pending.Clear();
        inner.SaveTogether(() =>
        {
            foreach (var write in writes)
            {
                write(inner);
            }

            alsoInside?.Invoke();
        });
    }

    /// <summary>ためた書き込みを、残さずに捨てる（状態を戻したとき）。</summary>
    public void Discard() => _pending.Clear();

    /// <summary>束の中で書く（もう束の中なら、そのまま渡す）。</summary>
    public void SaveTogether(Action writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        writes();
    }

    public void SaveStockerSetting(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, IReadOnlyDictionary<int, PlatePlaceSetting> places) => _pending.Add(p => p.SaveStockerSetting(device, counts, priorities, places));
    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety) => _pending.Add(p => p.AddExpectedArrival(consumable, variety));
    public void RemoveExpectedArrival(ConsumableId consumable) => _pending.Add(p => p.RemoveExpectedArrival(consumable));
    public void SaveProcessType(ProcessTypeId processType) => _pending.Add(p => p.SaveProcessType(processType));
    public void DeleteProcessType(ProcessTypeId processType) => _pending.Add(p => p.DeleteProcessType(processType));
    public void SaveKind(ConsumableKindSettings settings) => _pending.Add(p => p.SaveKind(settings));
    public void SavePlateType(PlateTypeSettings settings) => _pending.Add(p => p.SavePlateType(settings));
    public void DeletePlateType(PlateTypeId plateType) => _pending.Add(p => p.DeletePlateType(plateType));
    public void SaveVariety(VarietyId variety, ConsumableKind kind) => _pending.Add(p => p.SaveVariety(variety, kind));
    public void DeleteVariety(VarietyId variety) => _pending.Add(p => p.DeleteVariety(variety));
    public void SaveDevice(DeviceLayout layout) => _pending.Add(p => p.SaveDevice(layout));
    public void DeleteDevice(DeviceSerialNumber device) => _pending.Add(p => p.DeleteDevice(device));
    public void SaveStation(StationLayout layout) => _pending.Add(p => p.SaveStation(layout));
    public void SaveStationSelection(StationSelectionRule rule) => _pending.Add(p => p.SaveStationSelection(rule));
    public void SavePlateCarrier(CarrierTypeId carrier) => _pending.Add(p => p.SavePlateCarrier(carrier));
    public void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number) => _pending.Add(p => p.SaveEmptyPlates(station, plateType, count, number));
    public void SavePlateRequest(PlateRequestRecord request) => _pending.Add(p => p.SavePlateRequest(request));
    public void DeletePlateRequest(PlateRequestId request) => _pending.Add(p => p.DeletePlateRequest(request));
    public void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType) => _pending.Add(p => p.SavePlacedPlate(device, place, plateType));
    public void DeletePlacedPlate(DeviceSerialNumber device, int place) => _pending.Add(p => p.DeletePlacedPlate(device, place));
    public void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason) => _pending.Add(p => p.SavePlateRecovery(device, place, decidedAt, reason));
    public void DeletePlateRecovery(DeviceSerialNumber device, int place) => _pending.Add(p => p.DeletePlateRecovery(device, place));
    public void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since) => _pending.Add(p => p.SavePlateNeededSince(device, place, since));
    public void DeletePlateNeededSince(DeviceSerialNumber device, int place) => _pending.Add(p => p.DeletePlateNeededSince(device, place));
    public void SavePlatePlaceToCheck(DeviceSerialNumber device, int place) => _pending.Add(p => p.SavePlatePlaceToCheck(device, place));
    public void DeletePlatePlaceToCheck(DeviceSerialNumber device, int place) => _pending.Add(p => p.DeletePlatePlaceToCheck(device, place));
    public void SaveRefusedStation(StationSerialNumber station) => _pending.Add(p => p.SaveRefusedStation(station));
    public void DeleteRefusedStation(StationSerialNumber station) => _pending.Add(p => p.DeleteRefusedStation(station));
    public void SaveSetupError(DeviceSerialNumber device, VarietyId variety) => _pending.Add(p => p.SaveSetupError(device, variety));
    public void DeleteSetupErrors(DeviceSerialNumber device) => _pending.Add(p => p.DeleteSetupErrors(device));
    public void DeleteStation(StationSerialNumber station) => _pending.Add(p => p.DeleteStation(station));
    public void SaveConsumable(StoredConsumable record) => _pending.Add(p => p.SaveConsumable(record));
    public void DeleteConsumable(ConsumableId id) => _pending.Add(p => p.DeleteConsumable(id));
    public void SaveOutstandingReplenishment(OutstandingReplenishment outstanding) => _pending.Add(p => p.SaveOutstandingReplenishment(outstanding));
}
