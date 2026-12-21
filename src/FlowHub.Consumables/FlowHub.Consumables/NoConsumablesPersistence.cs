using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables;

/// <summary>
/// 何も保存しない（DB を使わないとき。再起動すると消える）。
/// </summary>
public sealed class NoConsumablesPersistence : IConsumablesPersistence
{
    public static readonly NoConsumablesPersistence Instance = new();

    private NoConsumablesPersistence()
    {
    }

    public void SaveTogether(Action writes)
    {
        ArgumentNullException.ThrowIfNull(writes);
        writes();
    }

    public void SaveStockerSetting(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities, IReadOnlyDictionary<int, PlatePlaceSetting> places)
    {
    }

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety)
    {
    }

    public void RemoveExpectedArrival(ConsumableId consumable)
    {
    }

    public void SaveProcessType(ProcessTypeId processType)
    {
    }

    public void DeleteProcessType(ProcessTypeId processType)
    {
    }

    public void SaveKind(ConsumableKindSettings settings)
    {
    }

    public void SavePlateType(PlateTypeSettings settings)
    {
    }

    public void DeletePlateType(PlateTypeId plateType)
    {
    }

    public void SaveVariety(VarietyId variety, ConsumableKind kind)
    {
    }

    public void SaveStationSelection(StationSelectionRule rule)
    {
    }

    public void SavePlateCarrier(CarrierTypeId carrier)
    {
    }

    public void SaveEmptyPlates(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number)
    {
    }

    public void SavePlateRequest(PlateRequestRecord request)
    {
    }

    public void DeletePlateRequest(PlateRequestId request)
    {
    }

    public void SavePlacedPlate(DeviceSerialNumber device, int place, PlateTypeId plateType)
    {
    }

    public void DeletePlacedPlate(DeviceSerialNumber device, int place)
    {
    }

    public void SaveConsumable(StoredConsumable record)
    {
    }

    public void DeleteConsumable(ConsumableId id)
    {
    }

    public void SaveOutstandingReplenishment(OutstandingReplenishment outstanding)
    {
    }

    public void SavePlateRecovery(DeviceSerialNumber device, int place, DateTimeOffset decidedAt, PlateRecoveryReason reason)
    {
    }

    public void DeletePlateRecovery(DeviceSerialNumber device, int place)
    {
    }

    public void SavePlateNeededSince(DeviceSerialNumber device, int place, DateTimeOffset since)
    {
    }

    public void DeletePlateNeededSince(DeviceSerialNumber device, int place)
    {
    }

    public void SavePlatePlaceToCheck(DeviceSerialNumber device, int place)
    {
    }

    public void DeletePlatePlaceToCheck(DeviceSerialNumber device, int place)
    {
    }

    public void SaveRefusedStation(StationSerialNumber station)
    {
    }

    public void DeleteRefusedStation(StationSerialNumber station)
    {
    }

    public void SaveSetupError(DeviceSerialNumber device, VarietyId variety)
    {
    }

    public void DeleteSetupErrors(DeviceSerialNumber device)
    {
    }

    public void DeleteVariety(VarietyId variety)
    {
    }

    public void SaveDevice(DeviceLayout layout)
    {
    }

    public void DeleteDevice(DeviceSerialNumber device)
    {
    }

    public void SaveStation(StationLayout layout)
    {
    }

    public void DeleteStation(StationSerialNumber station)
    {
    }
}
