using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

/// <summary>
/// 上位への報告（docs/domain/host-link.md「上位への報告」）。連番と時刻を付ける。同じ報告は、同じ連番で送り直す（上位は、連番で重なりを捨てられる）。
/// </summary>
/// <param name="Sequence">連番（1 から。再起動しても続きから）。</param>
/// <param name="At">報告を作った時刻。</param>
public sealed record HostReport(long Sequence, DateTimeOffset At, HostReportContent Content);

/// <summary>報告の中身。</summary>
public abstract record HostReportContent
{
    private protected HostReportContent()
    {
    }
}

/// <summary>搬送の進み具合（コマンド ID を添える）。</summary>
public sealed record HostTransportProgressReport : HostReportContent
{
    /// <param name="waiting">待っているわけ（進み具合が「待っている」のときだけ。ほかは <see cref="HostWaitingReason.NotWaiting"/>）。</param>
    /// <exception cref="ArgumentException">進み具合が「待っている」なのにわけがない、または「待っている」でないのにわけがあるとき。</exception>
    public HostTransportProgressReport(HostCommandId command, HostTransportProgress progress, HostWaitingReason waiting)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireWaitingMatches(progress, waiting);
        Command = command;
        Progress = progress;
        Waiting = waiting;
    }

    /// <summary>待っていない進み具合。</summary>
    public HostTransportProgressReport(HostCommandId command, HostTransportProgress progress)
        : this(command, progress, HostWaitingReason.NotWaiting)
    {
    }

    public HostCommandId Command { get; }

    public HostTransportProgress Progress { get; }

    public HostWaitingReason Waiting { get; }

    /// <summary>待っているわけは、進み具合が「待っている」のときだけ添える（ワークと入れ物の進み具合の報告で共通の決まり）。</summary>
    /// <exception cref="ArgumentException">合わないとき。</exception>
    internal static void RequireWaitingMatches(HostTransportProgress progress, HostWaitingReason waiting)
    {
        if ((progress == HostTransportProgress.Waiting) != (waiting != HostWaitingReason.NotWaiting))
        {
            throw new ArgumentException("待っているわけは、進み具合が「待っている」のときだけ添えます。", nameof(waiting));
        }
    }
}

/// <summary>所在の変化（物の ID と、前の所在・今の所在）。</summary>
public sealed record HostWorkLocationReport(WorkId Work, HostWorkPlace Before, HostWorkPlace After) : HostReportContent;

/// <summary>
/// 人が、ワークの仮の ID を本当の ID に直した（ワークの報告を送るモードすべて。2026-12-16）。
/// 上位は、仮の ID で受けた報告を、新しい ID に読み替える。
/// </summary>
/// <param name="Previous">直す前の仮の ID。</param>
/// <param name="Work">直したあとの本当の ID。</param>
public sealed record HostWorkRenamedReport(WorkId Previous, WorkId Work) : HostReportContent;

/// <summary>ID の照合の結果：受け渡しで、約束と違う ID が届いた（約束したワークは所在不明にした）。</summary>
public sealed record HostIdMismatchReport(HostCommandId Command, WorkId Expected, WorkId Reported) : HostReportContent;

/// <summary>
/// 警報（画面で警告しているもの）。起きたときに1回報告する。消えたこと（アラームクリアが済んだ、など）は報告しない
/// （今の様子は、問い合わせで答える）。
/// </summary>
/// <param name="Detail">くわしいわけ（人が読む文。AGV の警報では、AGV の ID を含む）。</param>
public sealed record HostAlarmReport(HostAlarm Alarm, string Detail) : HostReportContent;

/// <summary>警報の種類。</summary>
public enum HostAlarm
{
    /// <summary>受け渡しが、決めた時間を過ぎても終わらない。</summary>
    TransferOverdue,

    /// <summary>記録と合わないので、受け渡しの許可を出さなかった（搬送は受け渡し待ちのまま止まる）。</summary>
    TransferNotGranted,

    /// <summary>装置かローダーへ、受け渡しの許可を送れなかった。</summary>
    TransferGrantFailed,

    /// <summary>AGV が「異常」になった（位置リセットが必要）。</summary>
    AgvError,

    /// <summary>AGV が緊急停止中になった（緊急停止、または位置はずれていない種類のエラー）。</summary>
    AgvEmergencyStopped,

    /// <summary>AGV との通信が切れているおそれがある（決めた時間、AGV から何も来ない）。</summary>
    AgvContactLost,

    /// <summary>
    /// 待たせる期限を過ぎたので、装置の知らせを待たずに、スタンダードと同じに運ぶ（コネクテッド。搬送先の装置が受け入れできない、
    /// 搬送元の装置の加工が終わっていない、で待たせていた頼み。docs/domain/host-link.md「待たせる期限」）。
    /// </summary>
    HoldLimitPassed,

    /// <summary>
    /// ワークが、装置の上で要確認になった（加工のリクエストを断られたか、返事がなかった。セルとしての報告。
    /// docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
    /// </summary>
    WorkNeedsCheck,

    /// <summary>ワークが、所在不明になった（セルとしての報告）。</summary>
    WorkLost,
}

/// <summary>全体の状態（運転のスタートと停止）。</summary>
public sealed record HostOperationReport(HostOperationState State) : HostReportContent;

/// <summary>
/// 上位へ報告を送るポート。届いたら終える。届かなかったら例外にする（帳面が、決めた間隔で送り直す）。
/// 通信の形（JSON、HTTP、タイムアウト）は、実装（外部との窓口）が受け持つ。
/// </summary>
public interface IHostReportSink
{
    Task SendAsync(HostReport report, CancellationToken cancellationToken);

    /// <summary>
    /// 中身のない確かめを送る（送る報告がないあいだ、上位との通信が切れていないかを確かめる）。届いたら終える。届かなかったら例外にする。
    /// 報告の帳面の連番は使わない。
    /// </summary>
    Task CheckAsync(CancellationToken cancellationToken);
}

/// <summary>報告の帳面の決めごと（設定で決める）。</summary>
public sealed record HostReportSettings
{
    /// <summary>ためる報告の上限の既定値（docs/domain/host-link.md「上位への報告」）。</summary>
    public const int DefaultCapacity = 10_000;

    /// <param name="capacity">上位へ届く前の報告を、ためておく上限（件数。1 以上）。超えたら、古いものから捨てる。</param>
    /// <param name="retryInterval">届かなかったときに、送り直すまでの間隔。</param>
    /// <param name="sendTimeout">上位の返事を待つ時間（過ぎたら、届かなかったものとして送り直す）。</param>
    /// <exception cref="ArgumentOutOfRangeException">上限が 1 未満、または時間が 0 以下のとき。</exception>
    /// <param name="checkInterval">送る報告がないあいだ、中身のない確かめを上位へ送る間隔。</param>
    public HostReportSettings(int capacity, TimeSpan retryInterval, TimeSpan sendTimeout, TimeSpan checkInterval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retryInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sendTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(checkInterval, TimeSpan.Zero);
        Capacity = capacity;
        RetryInterval = retryInterval;
        SendTimeout = sendTimeout;
        CheckInterval = checkInterval;
    }

    /// <summary>確かめの間隔は既定（<see cref="DefaultCheckInterval"/>）。</summary>
    public HostReportSettings(int capacity, TimeSpan retryInterval, TimeSpan sendTimeout)
        : this(capacity, retryInterval, sendTimeout, DefaultCheckInterval)
    {
    }

    /// <summary>既定：上限 10,000 件、送り直しは 10 秒ごと（2026-12-14 に決定）、返事を待つのは 10 秒（外部との通信の決まりと同じ）、確かめは 30 秒ごと。</summary>
    public static HostReportSettings Default => new(DefaultCapacity, DefaultRetryInterval, TimeSpan.FromSeconds(10), DefaultCheckInterval);

    /// <summary>届かなかった報告を送り直す間隔の既定値（10 秒。上位は報告をもとに次の搬送を決めるので、遅れを短くする）。</summary>
    public static TimeSpan DefaultRetryInterval => TimeSpan.FromSeconds(10);

    /// <summary>送る報告がないあいだ、中身のない確かめを送る間隔の既定値（30 秒。2026-12-14 に決定）。</summary>
    public static TimeSpan DefaultCheckInterval => TimeSpan.FromSeconds(30);

    public int Capacity { get; }

    public TimeSpan RetryInterval { get; }

    public TimeSpan SendTimeout { get; }

    public TimeSpan CheckInterval { get; }
}

/// <summary>
/// 上位へ送る前の報告が、ためる上限を超えたので、古いものから捨てた（画面で知らせる。上位は、問い合わせで今の様子と突き合わせる）。
/// </summary>
/// <param name="Count">捨てた件数。</param>
/// <param name="FirstSequence">捨てた報告の、一番古い連番。</param>
/// <param name="LastSequence">捨てた報告の、一番新しい連番。</param>
public sealed record HostReportsDropped(EventMetadata Metadata, int Count, long FirstSequence, long LastSequence) : IIntegrationEvent;

/// <summary>
/// 上位へ報告を送れなくなった、または、また送れるようになった（画面で知らせる。送れないあいだも、受けた搬送は最後まで運び、報告はためておく）。
/// 送れなくなったときに1回、送れるようになったときに1回だけ出す。
/// </summary>
/// <param name="Connected">送れるようになったか（false なら、送れなくなった）。</param>
/// <param name="Detail">送れなかったわけ（送れるようになったときは空）。</param>
public sealed record HostConnectionChanged(EventMetadata Metadata, bool Connected, string Detail) : IIntegrationEvent;

/// <summary>
/// 上位へ報告か確かめが届いているか（docs/domain/host-link.md「上位との通信の方式」）。起動したら、すぐ報告か確かめを1回送り、その結果で決める。
/// </summary>
public enum HostReach
{
    /// <summary>まだわからない（起動してから、まだ報告も確かめも送り終えていない）。画面には「切れている」を出さず、上位の代わりに画面で指定することもしない。</summary>
    Unconfirmed,

    /// <summary>届いている（最後に送った報告か確かめが届いた）。</summary>
    Reachable,

    /// <summary>切れている（最後に送った報告か確かめが届かなかった）。</summary>
    Unreachable,
}
