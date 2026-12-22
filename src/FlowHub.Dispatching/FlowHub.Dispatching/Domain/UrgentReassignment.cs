using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 急ぎの搬送へ、まだ積んでいない AGV を付け替えるかを決める（docs/domain/dispatching.md「急ぎの搬送への付け替え」）。副作用のない計算。
/// </summary>
internal static class UrgentReassignment
{
    /// <summary>
    /// 付け替える AGV と、外す搬送を選ぶ。外せるのは、急ぎの搬送より優先度が低く、外してよい段階の搬送だけ。
    /// 外す搬送の優先度が一番低いもの、同じなら急ぎの搬送元に近い AGV、累計の走行距離が短い AGV、シリアルナンバーの順に選ぶ。
    /// </summary>
    /// <param name="urgent">急ぎの搬送の優先度。</param>
    /// <param name="request">急ぎの搬送の割り当ての依頼。</param>
    /// <param name="busy">搬送中の AGV と、その搬送。</param>
    /// <param name="costOf">AGV から急ぎの搬送元までの移動コスト。経路が見つからなければ null。</param>
    /// <returns>選んだ AGV と外す搬送。付け替えられなければ null。</returns>
    public static (AgvCandidate Agv, Transport Transport)? Choose(
        TransportPriority urgent,
        AssignmentRequest request,
        IEnumerable<(AgvCandidate Agv, Transport Transport)> busy,
        Func<AgvCandidate, TimeSpan?> costOf)
    {
        ArgumentNullException.ThrowIfNull(urgent);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(busy);
        ArgumentNullException.ThrowIfNull(costOf);

        // 移動コストの計算（経路探索）は重いので、外せる搬送の AGV だけで求める
        return busy
            .Where(pair => pair.Transport.CanBeReleased
                && TransportPriorityOrder.Compare(urgent, pair.Transport.Request.Priority) < 0
                && pair.Agv.CanBeReassignedTo(request))
            .Select(pair => (pair.Agv, pair.Transport, Cost: costOf(pair.Agv)))
            .Where(item => item.Cost is not null)
            .OrderByDescending(item => item.Transport.Request.Priority, TransportPriorityOrder.Comparer)
            .ThenBy(item => item.Cost)
            .ThenBy(item => item.Agv.CumulativeDistanceMm)
            .ThenBy(item => item.Agv.Id.Value, StringComparer.Ordinal)
            .Select(item => ((AgvCandidate Agv, Transport Transport)?)(item.Agv, item.Transport))
            .FirstOrDefault();
    }
}
