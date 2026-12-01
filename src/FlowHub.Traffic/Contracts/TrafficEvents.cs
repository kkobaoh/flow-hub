using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>AGV が頼まれたパネルに着いた。</summary>
public sealed record AgvArrived(EventMetadata Metadata, AgvId Agv, PanelId Panel) : IIntegrationEvent;

/// <summary>キャリアが下がった。</summary>
public sealed record CarrierLowered(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>キャリアが上がった。</summary>
public sealed record CarrierRaised(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>AGV が緊急停止中になった（緊急停止、または位置はずれていない種類のエラー）。</summary>
public sealed record AgvStopped(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>AGV のアラームクリアが完了し、続きを走れるようになった。</summary>
public sealed record AgvResumed(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>AGV が「異常」になった（位置リセットが必要）。</summary>
public sealed record AgvFaulted(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>AGV の位置リセットが完了した（AGV は待機中になった）。</summary>
public sealed record AgvPositionResetCompleted(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>マニュアルで並べた1つずつの動作を、渡すときに予約が取れなかったので、そこで止めて残りを捨てた（画面で知らせる）。</summary>
public sealed record ManualStepsDropped(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>充電ポート（充電ピンのあるパネル）にいた AGV が離れて、予約を外した（ほかの AGV が向かえるようになった）。</summary>
public sealed record ChargingPortReleased(EventMetadata Metadata, PanelId Panel) : IIntegrationEvent;

/// <summary>AGV の充電残量が変わった。</summary>
public sealed record AgvBatteryChanged(EventMetadata Metadata, AgvId Agv, int Percent) : IIntegrationEvent;

/// <summary>未登録の AGV が初めて GET してきたので、種類を決めないまま登録した（人が種類とキャリアの種類を入れるまで、動かさない）。</summary>
public sealed record AgvAutoRegistered(EventMetadata Metadata, AgvId Agv) : IIntegrationEvent;

/// <summary>
/// AGV からの通知を、受け付けずに無視した。ログに残す（理由が意味のわからない通知か予期しない通知なら、画面でも警告する）。
/// </summary>
/// <param name="Report">無視した通知の種類。</param>
/// <param name="Number">通知に載っていたコマンドの番号。</param>
/// <param name="Reason">無視した理由。</param>
public sealed record AgvReportIgnored(EventMetadata Metadata, AgvId Agv, AgvReportKind Report, long Number, IgnoredReportReason Reason) : IIntegrationEvent;

/// <summary>AGV からの、コマンドの番号の載った完了の通知の種類。</summary>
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
}
