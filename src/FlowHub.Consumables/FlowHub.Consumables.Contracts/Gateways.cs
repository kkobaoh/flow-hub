using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 受け渡しで出し入れする消耗品と、ストッカーのスロット（装置で降ろすときは入れ先、回収するときは取り出し元）。
/// </summary>
public sealed record CargoSlot(ConsumableId Consumable, SlotRef Slot);

/// <summary>
/// 装置とのやり取りのポート。やり取りの方式は未定（未決事項）。
/// </summary>
public interface IDeviceGateway
{
    /// <summary>装置に、受け渡し（キャリアへの出し入れ）の許可を出す。終わったら、出し入れした消耗品の ID を付けて完了を通知してくる。</summary>
    Task GrantTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo, CancellationToken cancellationToken);

    /// <summary>
    /// 装置に、プレートの受け渡しの許可を出す。降ろすときは置き場所の番号とプレートに載っている消耗品の ID、回収するときは取り出す置き場所の番号を入れる。
    /// </summary>
    Task GrantPlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken);
}

/// <summary>
/// 上位システムとのやり取りのポート。上位システムがない構成では、ユーザーに知らせる実装に差し替える。
/// </summary>
public interface IUpstreamGateway
{
    /// <summary>ステーションへの補充を頼む。</summary>
    /// <param name="quantity">足りない数。</param>
    Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken);

    /// <summary>段取り替えのエラー（リクエストされた品種が、ストッカーの設定に含まれていない）を知らせる。</summary>
    Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken);

    /// <summary>ステーションの、そのプレートの種類の空のプレートが足りないことを知らせる。</summary>
    Task NotifyEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType, CancellationToken cancellationToken);
}

/// <summary>
/// ステーションとのやり取りのポート。やり取りの方式は未定（未決事項）。
/// </summary>
public interface IStationGateway
{
    /// <summary>ステーションに、受け渡しの許可を出す。終わったら、出し入れした消耗品の ID を付けて完了を通知してくる。</summary>
    Task GrantTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo, CancellationToken cancellationToken);

    /// <summary>
    /// ステーションに、頼んだプレートの受け渡しの許可を出す。積むときは、できる前でも出し、ステーションができてから積んで、載せた消耗品の ID を付けて完了を通知してくる。
    /// </summary>
    Task GrantPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request, CancellationToken cancellationToken);

    /// <summary>ステーションに、消耗品の出庫を頼む。出たら、出た ID を知らせてくる。</summary>
    Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken);

    /// <summary>
    /// ステーションに、プレートを頼む（同じ装置のぶんをまとめて）。ステーションは、作れるかを応答し、できたら載せた消耗品の ID を知らせてくる。
    /// </summary>
    Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken);

    /// <summary>
    /// ステーションに、1往復ぶんの出す消耗品を頼む（品種ごとの個数と、指名したもの）。ステーションは、どの消耗品を出すかを決め（先入れ先出し）、
    /// すぐに出す消耗品の ID を返す。返したものを、ステーションが取っておく必要はない（実際に出すのは、ID を付けた受け渡しの許可を受けたとき）。
    /// </summary>
    Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken);
}
