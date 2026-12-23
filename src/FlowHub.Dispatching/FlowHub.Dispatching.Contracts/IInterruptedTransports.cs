using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 中断した搬送を、人が選んで進める口（docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。
/// </summary>
public interface IInterruptedTransports
{
    /// <summary>搬送の一覧（待ち行列にあるものと、AGV に割り当てているもの。中断したものも含む）を、搬送の番号の順に返す。終わった搬送と、取りやめた搬送は出さない。</summary>
    IReadOnlyList<TransportListing> ListTransports();

    /// <summary>中断した搬送をやり直す。AGV が動かせる（<see cref="InterruptedReadinessRule"/>）ときだけ受け付ける。</summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    Task<InterruptedTransportResult> RetryInterruptedAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>中断した搬送を取りやめる。AGV が動かせる（<see cref="InterruptedReadinessRule"/>）ときだけ受け付ける。</summary>
    /// <exception cref="InvalidOperationException">知らない搬送のとき。</exception>
    Task<InterruptedTransportResult> CancelInterruptedAsync(TransportId id, CancellationToken cancellationToken);
}

/// <summary>中断した搬送を、いまやり直すか取りやめてよいか（その搬送の AGV の様子から）。</summary>
public enum InterruptedReadiness
{
    /// <summary>選んでよい（AGV が待機中で、コントロールステータスがオート）。</summary>
    Ready,

    /// <summary>AGV が待機中でないので、選べない（位置リセットの前など）。</summary>
    AgvNotIdle,

    /// <summary>AGV のコントロールステータスがオートでないので、選べない。</summary>
    AgvNotAuto,
}

/// <summary>中断した搬送を、いまやり直すか取りやめてよいかの決まり（配車と画面で同じ決まりを使う）。</summary>
public static class InterruptedReadinessRule
{
    /// <param name="agv">その搬送を割り当てている AGV。</param>
    public static InterruptedReadiness Of(AgvView agv)
    {
        ArgumentNullException.ThrowIfNull(agv);
        return agv.State != AgvState.Idle ? InterruptedReadiness.AgvNotIdle
            : agv.Control != ControlStatus.Auto ? InterruptedReadiness.AgvNotAuto
            : InterruptedReadiness.Ready;
    }
}
