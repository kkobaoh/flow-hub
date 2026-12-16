using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>
/// 上位からの搬送の頼みの、運ぶものによらない決まり（副作用のない計算）。ワークの頼み（<see cref="HostTransportRules"/>）と、
/// 消耗品の入れ物の頼み（<see cref="HostContainerTransportRules"/>）で共通。docs/domain/host-link.md「上位からの搬送の頼み」。
/// </summary>
internal static class HostRequestRules
{
    /// <summary>
    /// 同じコマンド ID の頼みが、もう一度届いた：中身が同じなら前の答え（2度運ばない。基本の原則3）、違えば「同じコマンド ID で、中身が違う」で断る
    /// （今の様子では判断し直さない）。
    /// </summary>
    public static HostRequestAnswer Remembered<TRequest>(TRequest remembered, HostRequestAccepted answer, TRequest request)
        where TRequest : class
    {
        ArgumentNullException.ThrowIfNull(remembered);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(request);
        return remembered.Equals(request) ? answer : new HostRequestRefused(HostRequestRefusal.CommandIdReused);
    }

    /// <summary>このシステムが決める搬送と同じ物差しの優先度（1 が一番先。省いたら順位なし）。</summary>
    public static TransportPriority PriorityOf(WorkPriority priority) => priority switch
    {
        RankedPriority { Order: var rank } => TransportPriority.Rank(rank),
        UnrankedPriority => TransportPriority.Unranked,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>必要時刻（省いたら、頼みを受けた時刻）。</summary>
    public static DateTimeOffset NeededByOf(HostNeededBy neededBy, DateTimeOffset now) => neededBy switch
    {
        NeededByGiven { Time: var at } => at,
        NeededByNotGiven => now,
        _ => throw new ArgumentOutOfRangeException(nameof(neededBy), neededBy, "知らない必要時刻です。"),
    };

    /// <summary>受けた頼みの、待っているわけ（運転状態が停止なら、そのこと。停止のあいだの頼みも、受け付けて待たせる）。</summary>
    public static HostWaitingReason WaitingOf(bool running) => running ? HostWaitingReason.NotWaiting : HostWaitingReason.OperationStopped;
}
