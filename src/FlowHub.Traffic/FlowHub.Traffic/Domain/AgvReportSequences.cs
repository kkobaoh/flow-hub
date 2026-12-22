using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>通知の連番で見た、その通知の扱い。</summary>
internal enum SequenceVerdict
{
    /// <summary>受ける（新しい通知か、連番のない通知）。</summary>
    Accepted,

    /// <summary>同じ連番の通知が、もう届いている（AGV の送り直し）。</summary>
    Duplicate,

    /// <summary>すでに受けた通知より古い（遅れて届いた）。</summary>
    Stale,
}

/// <summary>
/// AGV ごとの、通知の連番の覚え（docs/agv-protocol.md「通知の連番」。2026-12-16）。番号のない通知（エラー、充電残量）の、古いもの・同じものを見分ける。
/// 連番は AGV が、すべての通知で1つずつ増やす。連番のない通知（連番を送らない AGV）は、いつも受けて、覚えも変えない。
/// </summary>
/// <remarks>
/// 覚えるのは、受けた充電残量の連番、受けたエラーの連番、エラーを解いた通知（アラームクリア・位置リセットの完了）の連番。0 は「まだない」。
/// 連番が 1 の通知（AGV が数え直した）と、前回受け取った番号なしでコマンドを取りに来たこと（AGV を再起動した）で、覚えを捨てて数え直す。
/// </remarks>
internal sealed record AgvReportSequences(long LastBattery, long LastError, long LastClear)
{
    /// <summary>まだ連番を受けていない。</summary>
    public static AgvReportSequences None { get; } = new(0, 0, 0);

    /// <summary>
    /// 充電残量の通知を受けるか。同じ連番なら重なり、それより前の連番なら古い。
    /// </summary>
    public (SequenceVerdict Verdict, AgvReportSequences Next) JudgeBattery(AgvReportSequence sequence) => sequence switch
    {
        AgvReportSequence.Unnumbered => (SequenceVerdict.Accepted, this),
        AgvReportSequence.Numbered { Value: var value } => Restarting(value).BatteryOf(value),
        _ => throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "知らない連番の形です。"),
    };

    /// <summary>
    /// エラーの通知を受けるか。同じ連番なら重なり。受けたエラーより前か、エラーを解いた通知（アラームクリア・位置リセットの完了）より前に送られたものなら古い
    /// （解いたあとに、古いエラーで止めないため）。
    /// </summary>
    public (SequenceVerdict Verdict, AgvReportSequences Next) JudgeError(AgvReportSequence sequence) => sequence switch
    {
        AgvReportSequence.Unnumbered => (SequenceVerdict.Accepted, this),
        AgvReportSequence.Numbered { Value: var value } => Restarting(value).ErrorOf(value),
        _ => throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "知らない連番の形です。"),
    };

    /// <summary>エラーを解いた通知（アラームクリア・位置リセットの完了）を受けた。その連番を覚える。</summary>
    public AgvReportSequences Cleared(AgvReportSequence sequence) => sequence switch
    {
        AgvReportSequence.Unnumbered => this,
        AgvReportSequence.Numbered { Value: var value } => Restarting(value).ClearOf(value),
        _ => throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "知らない連番の形です。"),
    };

    /// <summary>連番が 1 なら、AGV が数え直した（再起動した）ので、覚えを捨てる。</summary>
    private AgvReportSequences Restarting(long value) => value == 1 ? None : this;

    private AgvReportSequences ClearOf(long value) => this with { LastClear = Math.Max(LastClear, value) };

    private (SequenceVerdict, AgvReportSequences) BatteryOf(long value) =>
        value == LastBattery ? (SequenceVerdict.Duplicate, this)
        : value < LastBattery ? (SequenceVerdict.Stale, this)
        : (SequenceVerdict.Accepted, this with { LastBattery = value });

    private (SequenceVerdict, AgvReportSequences) ErrorOf(long value) =>
        value == LastError ? (SequenceVerdict.Duplicate, this)
        : value < LastError || value < LastClear ? (SequenceVerdict.Stale, this)
        : (SequenceVerdict.Accepted, this with { LastError = value });
}
