using System.Diagnostics.CodeAnalysis;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>消耗品の管理が頼む搬送の決まりごと。</summary>
public static class ConsumablesTransports
{
    /// <summary>消耗品の搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = "consumables";
}

/// <summary>
/// 消耗品の管理が、搬送計画に見せる窓口。不足と回収の判断、ステーションの在庫、届ける・回収する予約、補充とプレートの頼みを受け持つ。
/// 中身の決まりは、実装（消耗品の管理の窓口）の側に書く。
/// </summary>
public interface IConsumablesPlanning
{
    // ---- 構成 ----

    IReadOnlyList<DeviceSerialNumber> Devices { get; }

    IReadOnlyList<StationSerialNumber> Stations { get; }

    /// <summary>搬送に使うキャリアの種類。</summary>
    IReadOnlyList<CarrierTypeId> CarrierTypes { get; }

    /// <summary>ステーションの選び方。</summary>
    StationSelectionRule StationSelection { get; }

    /// <summary>プレートを運ぶキャリア。</summary>
    PlateCarrier PlateCarrier { get; }

    TransferEndpoint DeviceEndpoint(DeviceSerialNumber device);

    TransferEndpoint StationEndpoint(StationSerialNumber station);

    /// <summary>品種の消耗品の種類。</summary>
    ConsumableKind KindOf(VarietyId variety);

    ConsumableKindSettings SettingsOf(ConsumableKind kind);

    /// <summary>その消耗品の種類を扱うステーション。</summary>
    IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind);

    DevicePriority PriorityOf(DeviceSerialNumber device, VarietyId variety);

    // ---- 消耗品 ----

    /// <summary>消耗品の所在。登録されていなければ例外。</summary>
    ConsumableLocation LocationOf(ConsumableId id);

    /// <summary>消耗品の品種（わからないこともある）。登録されていなければ例外。</summary>
    ConsumableVariety VarietyOf(ConsumableId id);

    /// <summary>消耗品の品種。登録されていなければ（出庫して記録から消えたものなど）、わからないとする。</summary>
    ConsumableVariety VarietyOrUnknown(ConsumableId id);

    /// <summary>消耗品の種類（渡した順。種類のわからないものは飛ばす）。登録されていないものがあれば例外。</summary>
    IReadOnlyList<ConsumableKind> KindsOf(IReadOnlyList<ConsumableId> ids);

    /// <summary>消耗品が出たステーション。</summary>
    ConsumableOrigin OriginOf(ConsumableId id);

    // ---- 不足と回収の判断、在庫、予約 ----

    DeviceNeeds EvaluateDevice(DeviceSerialNumber device);

    /// <summary>1回の判断に要る様子を、1回で写す（装置ごとの不足と回収・受け渡し口・優先度、ステーション、種類と品種、消耗品を出したステーション）。</summary>
    PlanningSnapshot ReadPlanningSnapshot();

    /// <summary>
    /// 出した要求がまだ要るかを判断するための様子を、1回で写す（運ぶもののぶんの予約を外して判断した不足と回収と、運ぶものの所在と品種。予約は元のまま）。
    /// 登録されていない消耗品があれば例外。
    /// </summary>
    RequestNeeds EvaluateWithoutRequest(DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo);

    IReadOnlyList<StationStock> GetStationStock(VarietyId variety);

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

    // ---- 指名、手入力、出庫 ----

    DesignationResult Designate(DeviceSerialNumber device, ConsumableId id, OperatorName by);

    void CancelDesignation(ConsumableId id, OperatorName by);

    IReadOnlyList<ConsumableId> GetDesignated(DeviceSerialNumber device, VarietyId variety);

    Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken);

    Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken);

    /// <summary>出庫を頼む。通信は <paramref name="outbox"/> にためる（呼び出す側が、ロックを外してから送る）。</summary>
    Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, OutboundCalls outbox, CancellationToken cancellationToken);

    /// <summary>ステーションに出す消耗品を頼み、返った ID を確かめる（ロックを持ったまま呼ばない。返るまで、決まった時間待つ）。</summary>
    Task<StationPickResult> PickAtStationAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, CancellationToken cancellationToken);

    /// <summary>ステーションが返した ID を確かめ直し、届けられる品種のものに届ける予約を付ける。届けられなくなった品種は知らせる。</summary>
    Task<StationPickResult> ReservePickedAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId> picked, CancellationToken cancellationToken);

    // ---- プレート ----

    IReadOnlyList<PlateNeed> PlateNeeds();

    IReadOnlyList<PlateStationCandidate> PlateStationCandidates(PlateNeed need);

    PlateLack PlateLackOf(PlateNeed need);

    /// <summary>どのステーションでも作れないことを知らせる。通信は <paramref name="outbox"/> にためる（呼び出す側が、ロックを外してから送る）。</summary>
    Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, OutboundCalls outbox, CancellationToken cancellationToken);

    /// <summary>ステーションにプレートを頼む。通信は <paramref name="outbox"/> にためる（呼び出す側が、ロックを外してから送る）。</summary>
    Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, OutboundCalls outbox, CancellationToken cancellationToken);

    /// <summary>頼んだプレート。なければ（届け終えた、取りやめたなど）false。</summary>
    bool TryGetPlateRequest(PlateRequestId request, [NotNullWhen(true)] out PlateRequestRecord? record);

    IReadOnlyList<PlateRequestRecord> PlatesToDeliver();

    IReadOnlyList<PlateRequestRecord> StalePlateDeliveries();

    void NotePlateDeliveryRequested(PlateRequestId request, TransportId transport);

    void NotePlateDeliveryCanceled(PlateRequestId request);

    /// <summary>
    /// 頼んだプレートを、もとの置き場所へ届けられるか：頼んだ中身が今の置き場所の設定のとおりで、その置き場所にプレートが置かれていない
    /// （頼みがなければ false）。
    /// </summary>
    bool PlateMatchesSetting(PlateRequestId request);

    /// <summary>
    /// 搬送を頼んだプレートのうち、届け先の置き場所に、もうプレートがあるもの（装置から、記録にないプレートの指示が来た。番号の順）。
    /// 届けるのを止める。AGV を割り当てたあとでも、搬送を取りやめる。
    /// </summary>
    IReadOnlyList<PlateRequestRecord> BlockedPlateDeliveries();

    /// <summary>
    /// できたプレートを、ステーションに置いたまま頼みを終える（置き場所の設定が変わって、届け先がなくなったとき）。
    /// 載せたものは在庫に戻り、もとの置き場所は、プレートの要るところに戻る。
    /// </summary>
    void ReleaseMadePlate(PlateRequestId request);

    /// <summary>その搬送で積んで、AGV が積んだまま止まっているプレート。なければ（プレートの搬送でない、もう降ろした、など）false。</summary>
    bool TryGetPlateLoadedBy(TransportId loadedBy, [NotNullWhen(true)] out PlateRequestRecord? record);

    /// <summary>
    /// 頼んだプレートの、届け先にできる置き場所（装置の ID と置き場所の番号の順）。もとの届け先も、設定が同じなら入る。
    /// できたあとは、載っている現物の品種ごとの個数で比べる。できる前は、頼んだ中身で比べる。
    /// </summary>
    IReadOnlyList<PlateDestination> PlateDestinationsFor(PlateRequestId request);

    /// <summary>積んだまま止まっているプレートの届け先を、その置き場所に変える（もとの置き場所は、プレートの要るところに戻る）。</summary>
    void RedirectPlate(PlateRequestId request, DeviceSerialNumber device, int place);

    /// <summary>回収すると決めて（すべて廃棄になった、装置の指示があった）、まだ搬送を頼んでいないプレート（装置の ID と置き場所の番号の順）。</summary>
    IReadOnlyList<PlateRecovery> PlatesToRecover();

    /// <summary>そのプレートを回収する搬送を頼んだ。</summary>
    void NotePlateRecoveryRequested(DeviceSerialNumber device, int place, TransportId transport);

    /// <summary>そのプレートを回収する搬送が、積む前に取りやめになった（また頼む）。</summary>
    void NotePlateRecoveryCanceled(DeviceSerialNumber device, int place);

    /// <summary>
    /// その置き場所のプレートの搬送を頼めずに、待っていることを知らせる（置き場所とわけごとに、待ちはじめたときに1回。
    /// 搬送を頼めたか、プレートを置いたか、頼みを終えたら、また知らせられるようになる）。
    /// </summary>
    /// <summary>回収すると決めたが、加工部に取り込んでいる消耗品があるので、まだ回収を頼めないプレート。</summary>
    IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlateRecoveriesWaitingForProcessing();

    /// <summary>「確かめてください」なので、プレートを頼まずに待っている置き場所（ほかの決まりではプレートが要る置き場所。装置の ID と置き場所の番号の順）。</summary>
    IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlatePlacesAwaitingCheck();

    Task NotifyPlateWaitingAsync(DeviceSerialNumber device, int place, PlateWaitReason reason, CancellationToken cancellationToken);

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
