using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の搬送計画が使う、不足と回収の判断と、在庫と予約。補充とステーションに出す消耗品の頼み、搬送を頼めずに待っていることの知らせも受け持つ。
/// 中身の決まりは、実装（消耗品の管理の窓口）の側に書く。
/// </summary>
public interface IConsumablesStock
{
    /// <summary>1回の判断に要る様子を、1回で写す（装置ごとの不足と回収・受け渡し口・優先度、ステーション、種類と品種、消耗品を出したステーション）。</summary>
    PlanningSnapshot ReadPlanningSnapshot();

    /// <summary>
    /// 出した要求がまだ要るかを判断するための様子を、1回で写す（運ぶもののぶんの予約を外して判断した不足と回収と、運ぶものの所在と品種。予約は元のまま）。
    /// 登録されていない消耗品があれば例外。
    /// </summary>
    RequestNeeds EvaluateWithoutRequest(DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo);

    /// <summary>消耗品の所在。登録されていなければ例外。</summary>
    ConsumableLocation LocationOf(ConsumableId id);

    /// <summary>消耗品の品種。登録されていなければ（出庫して記録から消えたものなど）、わからないとする。</summary>
    ConsumableVariety VarietyOrUnknown(ConsumableId id);

    /// <summary>消耗品の種類（渡した順。種類のわからないものは飛ばす）。登録されていないものがあれば例外。</summary>
    IReadOnlyList<ConsumableKind> KindsOf(IReadOnlyList<ConsumableId> ids);

    IReadOnlyList<StationStock> GetStationStock(VarietyId variety);

    IReadOnlyList<ConsumableId> GetDesignated(DeviceSerialNumber device, VarietyId variety);

    /// <summary>その搬送で AGV に積んでいる消耗品。</summary>
    IReadOnlyList<CarriedConsumable> GetCarried(TransportId transport);

    void ReserveForDelivery(DeviceSerialNumber device, IReadOnlyList<ConsumableId> ids);

    void ReserveForRecovery(IReadOnlyList<ConsumableId> ids);

    void ReleaseReservations(IReadOnlyList<ConsumableId> ids);

    /// <summary>
    /// 受け渡しの途中で中断した搬送を取りやめた。その受け渡しの消耗品を所在不明にする（もう済んでいれば、何もしない）。
    /// 取りやめの知らせを受けた消耗品の管理と搬送計画の、どちらが先に呼んでも同じ結果になる。
    /// </summary>
    Task AbandonTransferAsync(TransportId transport, CancellationToken cancellationToken);

    /// <summary>補充を頼む。通信は <paramref name="outbox"/> にためる（呼び出す側が、ロックを外してから送る）。</summary>
    Task RequestReplenishmentAsync(VarietyId variety, int quantity, OutboundCalls outbox, CancellationToken cancellationToken);

    /// <summary>ステーションに出す消耗品を頼み、返った ID を確かめる（ロックを持ったまま呼ばない。返るまで、決まった時間待つ）。</summary>
    Task<StationPickResult> PickAtStationAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, CancellationToken cancellationToken);

    /// <summary>ステーションが返した ID を確かめ直し、届けられる品種のものに届ける予約を付ける。届けられなくなった品種は知らせる。</summary>
    Task<StationPickResult> ReservePickedAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId> picked, CancellationToken cancellationToken);

    /// <summary>
    /// その消耗品の搬送を頼めずに、待っていることを知らせる（消耗品とわけごとに、待ちはじめたときに1回。
    /// 予約したか、所在が変わったら、また知らせられるようになる）。
    /// </summary>
    Task NotifyTransportWaitingAsync(IReadOnlyList<ConsumableId> consumables, TransportWaitReason reason, CancellationToken cancellationToken);

    /// <summary>
    /// 今ストッカーが詰まっている装置（すべての装置を判断した結果）を知らせる。詰まりはじめた装置だけ、1回画面で知らせる。
    /// 入っていない装置は、詰まりが解けたものとして、また知らせられるようにする（基本の原則5）。
    /// </summary>
    Task NotifyStockerJamsAsync(IReadOnlyList<StockerJam> jams, CancellationToken cancellationToken);
}
