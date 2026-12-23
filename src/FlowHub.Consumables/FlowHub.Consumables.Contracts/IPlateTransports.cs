using System.Diagnostics.CodeAnalysis;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の搬送計画が使う、プレートの頼み（ステーションに作ってもらう）、届ける・回収するプレートと、待っていることの知らせ。
/// 中身の決まりは、実装（消耗品の管理の窓口）の側に書く。
/// </summary>
public interface IPlateTransports
{
    /// <summary>プレートを運ぶキャリア。</summary>
    PlateCarrier PlateCarrier { get; }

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
    bool CanDeliverToRequestedPlace(PlateRequestId request);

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

    /// <summary>回収すると決めたが、加工部に取り込んでいる消耗品があるので、まだ回収を頼めないプレート。</summary>
    IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlateRecoveriesWaitingForProcessing();

    /// <summary>「確かめてください」なので、プレートを頼まずに待っている置き場所（ほかの決まりではプレートが要る置き場所。装置の ID と置き場所の番号の順）。</summary>
    IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlatePlacesAwaitingCheck();

    /// <summary>
    /// その置き場所のプレートの搬送を頼めずに、待っていることを知らせる（置き場所とわけごとに、待ちはじめたときに1回。
    /// 搬送を頼めたか、プレートを置いたか、頼みを終えたら、また知らせられるようになる）。
    /// </summary>
    Task NotifyPlateWaitingAsync(DeviceSerialNumber device, int place, PlateWaitReason reason, CancellationToken cancellationToken);
}
