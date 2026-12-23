using FlowHub.PathPlanning.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>待ちのグラフの作り方（docs/domain/traffic.md「デッドロックの防止」）。</summary>
internal static class WaitGraphs
{
    /// <summary>
    /// その AGV が、走る途中で待っているわけ（画面の AGV のカードに出す）。塞がれていて計画が立たなければ、塞がれている。
    /// 次の区間を渡してもらえずにいれば、区間のパネルの順に見て、最初にパネルを予約しているか、先に通る予定のほかの AGV と、そのパネル。
    /// マニュアルで1つずつ動かしている AGV と、逃がしている AGV は、通る順番を待たないので、予約だけを見る。
    /// </summary>
    /// <param name="gate">パネルごとの通る順番。計画がまだなければ null。</param>
    public static AgvWaiting WaitOf(AgvOperation agv, PanelReservations reservations, PassingOrderGate? gate)
    {
        ArgumentNullException.ThrowIfNull(agv);
        ArgumentNullException.ThrowIfNull(reservations);
        if (agv.PlanStatus == PlanStatus.Blocked)
        {
            return AgvWaiting.Blocked;
        }

        var id = agv.Travel.Id;
        var followsOrder = !agv.IgnoresPassingOrder;
        foreach (var panel in agv.Travel.WaitingPanels.Distinct())
        {
            if (reservations.OwnerOf(panel) is { } owner && owner != id)
            {
                return AgvWaiting.For(owner, panel);
            }

            if (followsOrder && gate?.Ahead(id, [panel]) is [var ahead, ..])
            {
                return AgvWaiting.For(ahead, panel);
            }
        }

        return AgvWaiting.None;
    }

    /// <summary>
    /// 待ちのグラフを作る。次の区間を渡してもらえずにいる AGV が、その区間のパネルを予約している AGV と、
    /// そのパネルを先に通る予定の AGV を待っている。マニュアルで1つずつ動かしている AGV と、逃がしている AGV は、通る順番を待たないので入れない。
    /// 塞がれていて計画が立たない AGV は、全台の計画が返した、塞いでいる AGV を待っている（計画で動かせない AGV は入れない）。
    /// </summary>
    /// <param name="gate">パネルごとの通る順番。計画がまだなければ null。</param>
    public static Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> Of(IEnumerable<AgvOperation> agvs, PanelReservations reservations, PassingOrderGate? gate)
    {
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(reservations);
        var order = gate?.ForOneReading();
        var graph = new Dictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>>();
        foreach (var agv in agvs)
        {
            var id = agv.Travel.Id;
            // 塞がれていても、待機パネルへ退く途中で順番を待っていれば、下の決まりで、その区間のパネルの相手を待っている
            if (agv.PlanStatus == PlanStatus.Blocked && !agv.IsFixedInPlan && agv.BlockedBy.Count > 0 && agv.Travel.WaitingPanels.Count == 0)
            {
                graph[id] = agv.BlockedBy;
                continue;
            }

            var panels = agv.Travel.WaitingPanels;
            if (panels.Count == 0 || agv.IgnoresPassingOrder)
            {
                continue; // 待っていないか、通る順番を待たない
            }

            var blockers = panels
                .Select(panel => reservations.OwnerOf(panel))
                .OfType<AgvSerialNumber>()
                .Concat(order?.Ahead(id, panels) ?? [])
                .Where(other => other != id)
                .Distinct()
                .ToArray();
            if (blockers.Length > 0)
            {
                graph[id] = blockers;
            }
        }

        return graph;
    }
}
