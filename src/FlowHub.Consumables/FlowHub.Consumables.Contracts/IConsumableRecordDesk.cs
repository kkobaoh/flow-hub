using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 人が画面から消耗品の記録を変える口（指名、手入力、出庫）。変えたあとの搬送の計画のやり直しは、搬送計画が受け持つ。
/// 中身の決まりは、実装（消耗品の管理の窓口）の側に書く。
/// </summary>
public interface IConsumableRecordDesk
{
    DesignationResult Designate(DeviceSerialNumber device, ConsumableId id, OperatorName by);

    void CancelDesignation(ConsumableId id, OperatorName by);

    Task<ManualEntryResult> RegisterManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken);

    Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken);

    Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken);

    /// <summary>出庫を頼む。通信は <paramref name="outbox"/> にためる（呼び出す側が、ロックを外してから送る）。</summary>
    Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, OutboundCalls outbox, CancellationToken cancellationToken);
}
