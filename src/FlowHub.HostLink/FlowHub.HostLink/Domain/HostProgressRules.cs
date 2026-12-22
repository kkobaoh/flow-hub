using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>受けた頼みの進み具合（最後に報告したもの）と、終わったか。</summary>
/// <param name="Waiting">待っているわけ（進み具合が「待っている」のときだけ）。</param>
/// <param name="Ended">もう終わったか（終わった、取りやめた。再起動で搬送が残らなかったものも）。</param>
internal sealed record HostProgress(HostTransportProgress Progress, HostWaitingReason Waiting, bool Ended);

/// <summary>
/// 受けた頼みの進み具合の進め方（副作用のない計算）。ワークの頼み（<see cref="HostCommand"/>）と、消耗品の入れ物の頼み（<see cref="HostContainerCommand"/>）で共通。
/// docs/domain/host-link.md「上位への報告」。
/// </summary>
internal static class HostProgressRules
{
    /// <summary>
    /// 終わった頼みの覚え（コマンド ID ごと）を残す期間。終わってから、この期間がたったら消す（ちょうどで消す）。
    /// 同じコマンド ID に前の答えを返すのは、上位の送り直しを捨てるためで、送り直しは数日のうちに起きるため（docs/domain/host-link.md。2026-12-16 に推奨で決定）。
    /// </summary>
    public static readonly TimeSpan EndedRetention = TimeSpan.FromDays(30);

    /// <summary>覚えを消してよいか：終わっていて、終わってから <see cref="EndedRetention"/> がたった。終わっていない頼みは消さない。</summary>
    /// <param name="endedAt">終わった時刻（終わった頼みの、進み具合を最後に変えた時刻）。</param>
    public static bool IsForgettable(bool ended, DateTimeOffset endedAt, DateTimeOffset now) => ended && now - endedAt >= EndedRetention;

    /// <summary>
    /// 進み具合を進める。もう終わった頼みと、同じ進み具合（待っているなら、同じわけ）は、変えずに null を返す
    /// （同じ知らせが重なって届いても、遅れて届いても、結果が変わらない）。終わった・取りやめたで、終わりにする。
    /// </summary>
    public static HostProgress? Advance(HostProgress current, HostTransportProgress progress, HostWaitingReason waiting)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Ended || (current.Progress == progress && current.Waiting == waiting))
        {
            return null;
        }

        return new HostProgress(progress, waiting, progress is HostTransportProgress.Completed or HostTransportProgress.Canceled);
    }

    /// <summary>
    /// AGV を割り当てた：まだ積んでいない頼み（受けた、待っている）だけを「AGV を割り当てた」に進める。もう先へ進んだ頼みと、付け替えのあとに割り当て直された頼みは、
    /// 変えずに null を返す（遅れて届いた知らせで、進み具合を戻さない）。
    /// </summary>
    /// <exception cref="InvalidOperationException">知らない進み具合のとき。</exception>
    public static HostProgress? AssignAgv(HostProgress current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current.Progress switch
        {
            HostTransportProgress.Accepted or HostTransportProgress.Waiting => Advance(current, HostTransportProgress.AgvAssigned, HostWaitingReason.NotWaiting),
            HostTransportProgress.AgvAssigned or HostTransportProgress.Loaded or HostTransportProgress.Unloaded
                or HostTransportProgress.Interrupted or HostTransportProgress.Completed or HostTransportProgress.Canceled => null,
            _ => throw new InvalidOperationException($"知らない進み具合です（{current.Progress}）。"),
        };
    }
}
