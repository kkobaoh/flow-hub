using FlowHub.Consumables.Contracts;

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

    public void SaveStockerSetting(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities)
    {
    }

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety)
    {
    }

    public void RemoveExpectedArrival(ConsumableId consumable)
    {
    }

    public void SaveProcessType(ProcessTypeSettings settings)
    {
    }

    public void DeleteProcessType(ProcessTypeId processType)
    {
    }

    public void SaveVariety(VarietyId variety, ProcessTypeId processType, VarietyPriority priority)
    {
    }

    public void DeleteVariety(VarietyId variety)
    {
    }

    public void SaveDevice(DeviceLayout layout)
    {
    }

    public void DeleteDevice(DeviceId device)
    {
    }

    public void SaveStation(StationLayout layout)
    {
    }

    public void DeleteStation(StationId station)
    {
    }
}
