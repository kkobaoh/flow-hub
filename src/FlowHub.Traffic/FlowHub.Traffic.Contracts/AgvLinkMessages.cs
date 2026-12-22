using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV とやり取りする窓口（外部との窓口のプロジェクト）に見せる、交通整理の公開の形（docs/agv-protocol.md の中身を、値の型で表したもの）。
/// 交通整理の内部の型（コマンドや走行の型）は外に出さず、この形に写して渡す。
/// </summary>
/// <remarks>通信の形（JSON や DTO）への変換は、窓口の側で行う。</remarks>
public abstract record AgvOutgoingCommand(long Number);

/// <summary>動作コマンド（1つの区間ぶんの、前進・後退・回転の並び）。</summary>
public sealed record AgvMotionCommand(long Number, IReadOnlyList<AgvStep> Steps) : AgvOutgoingCommand(Number)
{
    public bool Equals(AgvMotionCommand? other) => other is not null && Number == other.Number && Steps.SequenceEqual(other.Steps);

    public override int GetHashCode() => Number.GetHashCode();
}

/// <summary>緊急停止。</summary>
public sealed record AgvEmergencyStopCommand(long Number) : AgvOutgoingCommand(Number);

/// <summary>アラームクリア。</summary>
public sealed record AgvAlarmClearCommand(long Number) : AgvOutgoingCommand(Number);

/// <summary>位置リセット（パネルと絶対角度）。</summary>
public sealed record AgvPositionResetCommand(long Number, PanelId Panel, Heading Heading) : AgvOutgoingCommand(Number);

/// <summary>キャリアを下げる（決まった高さまでか、AGV が測るか）。</summary>
public sealed record AgvLowerCarrierCommand(long Number, CarrierLowering Height) : AgvOutgoingCommand(Number);

/// <summary>キャリアを下げる高さ。</summary>
public abstract record CarrierLowering
{
    /// <summary>高さが決まっていないので、AGV が測る。</summary>
    public static CarrierLowering Measure { get; } = new MeasureCarrierHeight();

    public static CarrierLowering To(int heightMm) => new LowerCarrierTo(heightMm);
}

/// <summary>高さが決まっていないので、AGV が測る。</summary>
public sealed record MeasureCarrierHeight : CarrierLowering;

/// <summary>決まった高さ（mm。1 以上）まで下げる。</summary>
public sealed record LowerCarrierTo : CarrierLowering
{
    public LowerCarrierTo(int HeightMm)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(HeightMm);
        this.HeightMm = HeightMm;
    }

    public int HeightMm { get; }
}

/// <summary>キャリアを上げる。</summary>
public sealed record AgvRaiseCarrierCommand(long Number) : AgvOutgoingCommand(Number);

/// <summary>動作コマンドの中の、1つの動作。</summary>
public abstract record AgvStep;

/// <summary>前進。Special なら、特殊消耗品受け渡しパネルへの出入り。</summary>
public sealed record AgvForwardStep(int DistanceMm, PanelId To, bool Special) : AgvStep;

/// <summary>後退。Special なら、特殊消耗品受け渡しパネルへの出入り。</summary>
public sealed record AgvBackwardStep(int DistanceMm, PanelId To, bool Special) : AgvStep;

/// <summary>回転（その場で、決まった向きへ）。</summary>
public sealed record AgvRotateStep(Heading Heading) : AgvStep;

/// <summary>自由な角度への回転。</summary>
public sealed record AgvFreeRotateStep(Heading Heading) : AgvStep;

/// <summary>特殊消耗品受け渡しパネルでの回転（キャリアを下ろす角度へ）。</summary>
public sealed record AgvRotateSpecialStep(Heading Heading) : AgvStep;

/// <summary>AGV から届く通知。</summary>
public abstract record AgvReport
{
    /// <summary>AGV が添えた通知の連番（docs/agv-protocol.md「通知の連番」。添えていなければ、連番なし）。</summary>
    public AgvReportSequence Sequence { get; init; } = AgvReportSequence.NotNumbered;
}

/// <summary>
/// AGV が通知に添える連番（1 から。AGV ごとに、すべての通知で1つずつ増える。2026-12-16）。
/// 古い通知と、同じ通知の重なりを見分けるのに使う。連番を送らない AGV の通知は「連番なし」で、今までどおりに扱う。
/// </summary>
public abstract record AgvReportSequence
{
    private AgvReportSequence()
    {
    }

    /// <summary>連番なし（連番を送らない AGV）。</summary>
    public static AgvReportSequence NotNumbered { get; } = new Unnumbered();

    /// <summary>連番（1 以上）。</summary>
    public static AgvReportSequence Of(long value) => new Numbered(value);

    /// <summary>連番なし。</summary>
    public sealed record Unnumbered : AgvReportSequence
    {
        internal Unnumbered()
        {
        }
    }

    /// <summary>連番（1 以上）。</summary>
    public sealed record Numbered : AgvReportSequence
    {
        public Numbered(long value)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Value = value;
        }

        public long Value { get; }
    }
}

/// <summary>動作コマンドを受け取った。</summary>
public sealed record AgvMotionReceivedReport(long Number) : AgvReport;

/// <summary>前進か後退を終えて、パネルに着いた。</summary>
public sealed record AgvMovedReport(long Number, AgvMoveDirection Direction, PanelId Panel) : AgvReport;

/// <summary>回転を終えた。</summary>
public sealed record AgvRotatedReport(long Number, Heading Heading) : AgvReport;

/// <summary>キャリアを下げ終えた。</summary>
public sealed record AgvCarrierLoweredReport(long Number) : AgvReport;

/// <summary>キャリアを上げ終えた。</summary>
public sealed record AgvCarrierRaisedReport(long Number) : AgvReport;

/// <summary>キャリアを下げる高さを測った。</summary>
public sealed record AgvCarrierHeightMeasuredReport(long Number, int HeightMm) : AgvReport;

/// <summary>アラームクリアを終えた。</summary>
public sealed record AgvAlarmClearedReport(long Number) : AgvReport;

/// <summary>位置リセットを終えた。</summary>
public sealed record AgvPositionResetCompletedReport(long Number) : AgvReport;

/// <summary>エラーで止まった。</summary>
public sealed record AgvErrorReport(AgvReportedError Kind) : AgvReport;

/// <summary>充電残量（0〜100 %）と、添えてあれば充電しているか。</summary>
public sealed record AgvBatteryReport(int Percent) : AgvReport
{
    /// <summary>充電しているか（AGV が添えていなければ、わからない）。</summary>
    public AgvChargingReport Charging { get; init; } = AgvChargingReport.NotReported;
}

/// <summary>進んだ向き。</summary>
public enum AgvMoveDirection
{
    Forward,
    Backward,
}

/// <summary>AGV が通知してくるエラーの種類。</summary>
public enum AgvReportedError
{
    /// <summary>十字の検出漏れ。</summary>
    CrossMissed,

    /// <summary>十字の誤検出。</summary>
    CrossFalselyDetected,

    /// <summary>バンパースイッチが押された。</summary>
    BumperPressed,

    /// <summary>通信が切れた（通信が戻ったときに通知される）。</summary>
    CommunicationLost,

    /// <summary>充電切れ。</summary>
    BatteryDepleted,

    /// <summary>モーターのドライバーのエラー。</summary>
    MotorDriverError,

    /// <summary>ハードウェアのエラー。</summary>
    HardwareError,

    /// <summary>サーバー要求エラー停止。</summary>
    ServerRequestedStop,
}

/// <summary>AGV からの GET を受けたときの、その AGV の扱い。</summary>
public enum AgvLinkContact
{
    /// <summary>動かす AGV（種類が決まっている）。</summary>
    Registered,

    /// <summary>種類が決まっていない（切り離しの AGV と同じに答える）。</summary>
    Unconfigured,
}

/// <summary>AGV からの通知を受けたときの、その AGV の扱い。</summary>
public enum AgvLinkSender
{
    /// <summary>動かす AGV。通知を受け付ける。</summary>
    Registered,

    /// <summary>種類が決まっていない AGV。通知は受けて無視する。</summary>
    Unconfigured,

    /// <summary>知らない AGV（登録しない）。</summary>
    Unknown,
}

/// <summary>AGV の今の位置（パネルと絶対角度）。</summary>
public sealed record AgvLinkPosition(PanelId Panel, Heading Heading);

/// <summary>AGV に教える位置の答え（わかっている位置か、わからないか）。</summary>
public abstract record AgvLinkPositionAnswer
{
    private AgvLinkPositionAnswer()
    {
    }

    /// <summary>位置がわからない（まだ位置リセットをしていない、所在がわからない）。</summary>
    public static AgvLinkPositionAnswer Unknown { get; } = new UnknownPosition();

    /// <summary>最後に把握していた位置。</summary>
    public sealed record Known(AgvLinkPosition Position) : AgvLinkPositionAnswer;

    /// <summary>位置がわからない。</summary>
    public sealed record UnknownPosition : AgvLinkPositionAnswer
    {
        internal UnknownPosition()
        {
        }
    }
}
