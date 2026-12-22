using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>AGV が頼まれたパネルに着いた。</summary>
public sealed record AgvArrived(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Panel) : IIntegrationEvent;

/// <summary>キャリアが下がった。</summary>
public sealed record CarrierLowered(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>キャリアが上がった。</summary>
public sealed record CarrierRaised(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV が緊急停止中になった（緊急停止、または位置はずれていない種類のエラー）。</summary>
public sealed record AgvStopped(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV のアラームクリアが完了し、続きを走れるようになった。</summary>
public sealed record AgvResumed(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV が「異常」になった（位置リセットが必要）。</summary>
public sealed record AgvFaulted(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV の位置リセットが完了した（AGV は待機中になった）。</summary>
public sealed record AgvPositionResetCompleted(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>マニュアルで並べた1つずつの動作を、渡すときに予約が取れなかったので、そこで止めて残りを捨てた（画面で知らせる）。</summary>
public sealed record ManualStepsDropped(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>充電ポート（充電ピンのあるパネル）にいた AGV が離れて、予約を外した（ほかの AGV が向かえるようになった）。</summary>
public sealed record ChargingPortReleased(EventMetadata Metadata, PanelId Panel) : IIntegrationEvent;

/// <summary>AGV が、充電ピンのあるパネルに止まって決まった時間たっても充電していない（画面で知らせる。docs/domain/dispatching.md「充電しているかの見分け方」）。</summary>
public sealed record AgvChargingFailed(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Panel) : IIntegrationEvent;

/// <summary>
/// AGV から、決めた時間 GET も通知も来ない（通信が切れているおそれ。画面で知らせる。docs/domain/traffic.md「AGV との通信」）。
/// 予約と今の搬送はそのままにし、新しい搬送の割り当ての候補から外す。なったときに1回。
/// </summary>
/// <param name="LastContactAt">最後に GET か通知が来た時刻。</param>
public sealed record AgvContactLost(EventMetadata Metadata, AgvSerialNumber Agv, DateTimeOffset LastContactAt) : IIntegrationEvent;

/// <summary>通信が切れているおそれのあった AGV から、また GET か通知が来た（割り当ての候補に戻す）。</summary>
public sealed record AgvContactRestored(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>AGV の充電残量が変わった。</summary>
public sealed record AgvBatteryChanged(EventMetadata Metadata, AgvSerialNumber Agv, int Percent) : IIntegrationEvent;

/// <summary>未登録の AGV が初めて GET してきたので、種類を決めないまま登録した（人が種類とキャリアの種類を入れるまで、動かさない）。</summary>
public sealed record AgvAutoRegistered(EventMetadata Metadata, AgvSerialNumber Agv) : IIntegrationEvent;

/// <summary>
/// GET の「前回受け取った番号」に、まだ渡していない番号（今の番号より大きい）が載ってきたので、その次から番号を数え直した
/// （DB を戻したときなど。画面とログで知らせる。docs/domain/traffic.md「コマンドの番号」）。まだ受け取られていないコマンドは、数え直した番号で渡す。
/// </summary>
/// <param name="LastIssued">数え直す前の今の番号（最後に付けた番号。まだ付けていなければ 0）。</param>
/// <param name="LastReceived">AGV が知らせてきた、前回受け取った番号。次の番号は、この次から。</param>
public sealed record AgvCommandNumbersRecounted(EventMetadata Metadata, AgvSerialNumber Agv, long LastIssued, long LastReceived) : IIntegrationEvent;

/// <summary>
/// AGV からの通知を、受け付けずに無視した。ログに残す（理由が意味のわからない通知か予期しない通知なら、画面でも警告する）。
/// </summary>
/// <param name="Report">無視した通知の種類。</param>
/// <param name="Number">通知に載っていたコマンドの番号（エラーと充電残量は、番号がないので、通知の連番。連番もなければ 0）。</param>
/// <param name="Reason">無視した理由。</param>
public sealed record AgvReportIgnored(EventMetadata Metadata, AgvSerialNumber Agv, AgvReportKind Report, long Number, IgnoredReportReason Reason) : IIntegrationEvent;

/// <summary>AGV からの通知のうち、無視したことを知らせる種類（コマンドの番号の載った完了の通知と、連番で捨てたエラー・充電残量）。</summary>
public enum AgvReportKind
{
    /// <summary>移動の完了。</summary>
    Moved,

    /// <summary>回転の完了。</summary>
    Rotated,

    /// <summary>キャリアが下がった。</summary>
    CarrierLowered,

    /// <summary>キャリアが上がった。</summary>
    CarrierRaised,

    /// <summary>キャリアの高さを測った。</summary>
    CarrierHeightMeasured,

    /// <summary>アラームクリアの完了。</summary>
    AlarmCleared,

    /// <summary>位置リセットの完了。</summary>
    PositionResetCompleted,

    /// <summary>エラー（連番で、古い・重なったとして捨てたとき。番号の代わりに連番を添える。2026-12-16）。</summary>
    Error,

    /// <summary>充電残量（連番で、古い・重なったとして捨てたとき。番号の代わりに連番を添える。2026-12-16）。</summary>
    Battery,
}

/// <summary>AGV からの通知を無視した理由。</summary>
public enum IgnoredReportReason
{
    /// <summary>意味のわからない通知（送っていない番号など）。ログに残して、画面で警告する。</summary>
    Meaningless,

    /// <summary>予期しない通知（送っていないアラームクリアの完了など）。ログに残して、画面で警告する。</summary>
    Unexpected,

    /// <summary>重複して届いた通知。ログに残すだけ。</summary>
    Duplicate,

    /// <summary>古い通知（位置リセットで捨てた指示への通知）。ログに残すだけ。</summary>
    Stale,

    /// <summary>異常のときに届いた、中身の合わない通知。ログに残すだけ。</summary>
    InError,

    /// <summary>切り離し中の AGV からのエラー（マップの上にいないので、状態を変えない）。ログに残すだけ（2026-12-21）。</summary>
    Detached,
}

/// <summary>
/// 待ちの輪（AGV が互いを待って動けない）が、決まった時間続いた。画面で知らせ、全台の計画を立て直した。
/// </summary>
/// <param name="Agvs">輪の AGV（ID の順）。</param>
public sealed record WaitCycleDetected(EventMetadata Metadata, IReadOnlyList<AgvSerialNumber> Agvs) : IIntegrationEvent;

/// <summary>
/// 全台の計画で、互いを塞いで行けない AGV を解くために、この AGV を待機パネルに寄り道させてから行き先へ向かわせることにした。
/// ふつうの計画のうちなので、画面では知らせず、選んだ理由をログに残す。
/// </summary>
/// <param name="Reason">その AGV と待機パネルを選んだ理由。</param>
public sealed record AgvDetoured(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Standby, string Reason) : IIntegrationEvent;

/// <summary>
/// 計画を立て直しても待ちの輪が解けないので、輪の中の1台を待機パネルへ逃がした。待機パネルに着いたら、もとの行き先へ向かう。
/// </summary>
/// <param name="Reason">その AGV と待機パネルを選んだ理由。</param>
public sealed record AgvEscaped(EventMetadata Metadata, AgvSerialNumber Agv, PanelId Standby, string Reason) : IIntegrationEvent;

/// <summary>
/// 待ちの輪の中のどの AGV も、待機パネルへ逃がせない（逃がす先までの予約が取れないか、決まった回数逃がしても解けなかった）。人の操作が要る。
/// 輪が続くあいだは、決まった時間ごとに試し直す（知らせるのは最初の1回だけ）。
/// </summary>
/// <param name="Agvs">輪の AGV（ID の順）。</param>
public sealed record EscapeImpossible(EventMetadata Metadata, IReadOnlyList<AgvSerialNumber> Agvs) : IIntegrationEvent
{
    /// <summary>輪の AGV のうち、今の行き先のあいだに決まった回数逃がしても解けなかったので、もう逃がさないもの（ID の順）。</summary>
    public IReadOnlyList<AgvSerialNumber> GaveUp { get; init; } = [];
}
