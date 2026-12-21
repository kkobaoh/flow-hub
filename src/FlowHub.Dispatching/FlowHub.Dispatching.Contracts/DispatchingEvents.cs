using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

// 搬送のイベントには要求元（Requester）を入れる。各コンテキストは、自分が頼んだ搬送のイベントだけを処理する。

/// <summary>
/// 受け渡しの相手（装置やステーション）に、搬送の許可を出してほしい。受け渡しを終えたら、配車に知らせてもらう。
/// </summary>
public sealed record TransferPermissionRequested(
    EventMetadata Metadata,
    TransportId Transport,
    string Requester,
    IReadOnlyList<string> CargoRefs,
    string Endpoint,
    TransferSide Side) : IIntegrationEvent;

/// <summary>
/// 受け渡しを始めてから（キャリアを下げ終えてから）決めた時間を過ぎても、相手（装置やステーション）から完了の知らせがない
/// （受け渡しごとに1回、画面で知らせる。そのまま待ち続ける。基本の原則5。2026-12-05 に決定）。
/// </summary>
/// <param name="Endpoint">受け渡しの相手の参照。</param>
/// <param name="Waited">待った時間（決めた時間）。</param>
public sealed record TransferOverdue(EventMetadata Metadata, TransportId Transport, string Requester, AgvSerialNumber Agv, string Endpoint, TransferSide Side, TimeSpan Waited) : IIntegrationEvent;

/// <summary>
/// 搬送の段階と合わない知らせ（搬送元へ移動している途中に「キャリアが上がった」が届いた、など）が届いた。状態は変えていない（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Report">届いた知らせの種類。</param>
public sealed record TransportReportMismatched(EventMetadata Metadata, TransportId Transport, string Requester, TransportReportKind Report) : IIntegrationEvent;

/// <summary>搬送を進める知らせの種類。</summary>
public enum TransportReportKind
{
    /// <summary>AGV がパネルに着いた。</summary>
    Arrived,

    /// <summary>キャリアが下がった。</summary>
    CarrierLowered,

    /// <summary>キャリアが上がった。</summary>
    CarrierRaised,

    /// <summary>受け渡しの相手が、受け渡しを終えた。</summary>
    TransferCompleted,
}

/// <summary>
/// 知らない搬送（終わってから決めた件数より古くなって忘れた搬送など）に、遅れた取りやめや受け渡しの完了が届いたので、捨てた
/// （ログに残すだけで、画面には出さない。2026-12-11 に決定）。知らない搬送なので、要求元はわからない。
/// </summary>
public sealed record UnknownTransportReported(EventMetadata Metadata, TransportId Transport, UnknownTransportReport Report) : IIntegrationEvent;

/// <summary>知らない搬送に届いたものの種類。</summary>
public enum UnknownTransportReport
{
    /// <summary>取りやめ（<see cref="IDispatchingService.CancelAsync"/>）。</summary>
    Cancel,

    /// <summary>受け渡しの完了（<see cref="IDispatchingService.ReportTransferCompletedAsync"/>）。</summary>
    TransferCompleted,
}

/// <summary>
/// 搬送に、AGV を割り当てた（割り当てるたびに1回。付け替えで割り当て待ちに戻した搬送を、あとで割り当て直したときも、また出す）。
/// 上位との連携が、上位へ「AGV を割り当てた」と報告するのに使う（docs/domain/host-link.md「上位への報告」。2026-12-14）。
/// </summary>
/// <param name="Agv">割り当てた AGV。</param>
/// <param name="RequestedAt">搬送を頼まれた時刻（付け替えで割り当て待ちに戻したあとも、はじめに頼まれた時刻。割り当てまでの時間のメトリクスに使う。2026-12-21）。</param>
public sealed record TransportAssigned(EventMetadata Metadata, TransportId Transport, string Requester, AgvSerialNumber Agv, DateTimeOffset RequestedAt) : IIntegrationEvent;

/// <summary>搬送が完了した。</summary>
public sealed record TransportCompleted(EventMetadata Metadata, TransportId Transport, string Requester) : IIntegrationEvent;

/// <summary>搬送を中断した（AGV の異常、または経路が見つからない）。画面で知らせる。</summary>
public sealed record TransportInterrupted(EventMetadata Metadata, TransportId Transport, string Requester) : IIntegrationEvent;

/// <summary>
/// 優先度の高い搬送のために、まだ積んでいない AGV を付け替えた（docs/domain/dispatching.md「急ぎの搬送への付け替え」。ログに理由を残し、画面で知らせる）。
/// 外した搬送は割り当て待ちに戻した。頼んだ側には知らせない（搬送は続いていて、割り当てが変わっただけ）。
/// </summary>
/// <param name="Agv">付け替えた AGV。</param>
/// <param name="Released">AGV を外して、割り当て待ちに戻した搬送。</param>
/// <param name="Transport">AGV を割り当てた、優先度の高い搬送。</param>
public sealed record TransportReassigned(EventMetadata Metadata, AgvSerialNumber Agv, TransportId Released, TransportId Transport) : IIntegrationEvent;

/// <summary>
/// 割り当て待ちの搬送に、運べる AGV がいない（待ちはじめに1回、画面で知らせる。わけが変わったら、また知らせる。基本の原則5。2026-12-05 に決定）。
/// AGV が空くのを待っているだけのときは、知らせない。
/// </summary>
/// <param name="Source">搬送元の受け渡しパネル。</param>
public sealed record TransportUnassignable(EventMetadata Metadata, TransportId Transport, string Requester, UnassignableReason Reason, CarrierTypeId Carrier, PanelId Source) : IIntegrationEvent;

/// <summary>運べる AGV がいないわけ。</summary>
public enum UnassignableReason
{
    /// <summary>そのキャリアの種類で、システムが動かせる AGV（オートか割り当て停止）が1台もいない。</summary>
    NoAgvForCarrier,

    /// <summary>そのキャリアの種類の AGV はいるが、特殊消耗品受け渡しパネルを走れるものがいない。</summary>
    NoAgvForSpecialTransfer,

    /// <summary>運べる AGV はいるが、位置のわかるどの AGV からも、搬送元へ行けない。</summary>
    NoRoute,
}

/// <summary>行ける充電ポートがない。空いたら向かわせる。画面で知らせる。</summary>
public sealed record NoChargingPortAvailable(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>
/// ものを積んだまま止まった AGV の充電残量が下がったので、届ける・返すより充電を先にした。充電しているあいだ、積んだまま充電を待つ
/// （待ちはじめに1回、画面で知らせる。基本の原則2・5。docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
/// </summary>
public sealed record LoadedAgvWaitingForCharge(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV を動かそうとしたが、予約が取れずに止まっている。画面で警告する。</summary>
public sealed record MoveBlocked(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Destination) : IIntegrationEvent;

/// <summary>
/// AGV を動かそうとしたが、全台の計画に入らない AGV（マニュアル、ロック、切り離し）なので、交通整理が断った（切り替えと入れ違いになった）。
/// わけをログに残す（画面には、それぞれの流れの知らせ（搬送の中断など）で出す。2026-12-21）。
/// </summary>
/// <param name="Control">断られたときの、その AGV のコントロールステータス。</param>
public sealed record AgvMoveRefused(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Destination, ControlStatus Control) : IIntegrationEvent;

/// <summary>システムの運転状態がスタートになった（搬送計画は、不足と回収の判断を1回行う）。</summary>
public sealed record OperationStarted(EventMetadata Metadata) : IIntegrationEvent;

/// <summary>運転状態を停止にしたとき、AGV を止める待機パネルも受け渡しパネルも空いていなかったので、その場で止めた（画面で知らせる）。</summary>
public sealed record NoParkingSpace(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>
/// 割り当てたあとの搬送を取りやめた。要求元は、届ける途中の数から外して判断をやり直す。
/// </summary>
/// <param name="Agv">止まった AGV。</param>
/// <param name="Loaded">AGV がものを積んだまま止まったか（届けるか返すまで、その AGV にほかの搬送は割り当てない）。</param>
/// <param name="CargoLost">受け渡しの途中で中断した搬送を取りやめたので、その受け渡しの消耗品の所在がわからなくなった（要求元が所在不明にする）。</param>
public sealed record TransportCanceled(EventMetadata Metadata, TransportId Transport, string Requester, AgvSerialNumber Agv, bool Loaded, bool CargoLost = false) : IIntegrationEvent;

/// <summary>
/// 割り当て前の搬送を取りやめた（待ち行列から外した。AGV は、まだ割り当てていないので、止まった AGV も積んだものもない）。
/// 取りやめたのが頼んだ側でないとき（画面からの取りやめ）も、要求元が、頼んだ搬送の覚えと予約を片づけられるように知らせる（2026-12-14）。
/// </summary>
public sealed record TransportCanceledBeforeAssignment(EventMetadata Metadata, TransportId Transport, string Requester) : IIntegrationEvent;
