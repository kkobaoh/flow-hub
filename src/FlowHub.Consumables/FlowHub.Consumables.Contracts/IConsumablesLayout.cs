using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の搬送計画が使う、構成（装置とステーションの受け渡し口、搬送に使うキャリアの種類、ステーションの選び方）。
/// 中身の決まりは、実装（消耗品の管理の窓口）の側に書く。
/// </summary>
public interface IConsumablesLayout
{
    /// <summary>搬送に使うキャリアの種類。</summary>
    IReadOnlyList<CarrierTypeId> CarrierTypes { get; }

    /// <summary>ステーションの選び方。</summary>
    StationSelectionRule StationSelection { get; }

    TransferEndpoint DeviceEndpoint(DeviceSerialNumber device);

    TransferEndpoint StationEndpoint(StationSerialNumber station);
}
