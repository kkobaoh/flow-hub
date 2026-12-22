using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>寄り道させる AGV と、その AGV を選んだ理由。</summary>
/// <param name="Yields">
/// 退くだけでもよいか。true なら、待機パネルから行き先へ行けなくても、そこで待つ（空いている待機パネルへ行けなければ、動かさない）。
/// false なら、待機パネルから行き先へ行けなければ、寄り道は成り立たない。
/// </param>
internal sealed record Detour(string AgentId, string Why, bool Yields = false);

/// <summary>互いを塞いで行けない AGV の見つけ方と、寄り道を試す AGV の選び方。</summary>
internal static class MutualBlocks
{
    /// <summary>
    /// 寄り道を試す AGV。塞がれていて行けない AGV のうち、塞いでいる相手をたどると自分に戻る（互いを塞いでいる輪の中の）もの。
    /// 搬送のない移動を先に、必要時刻の遅い順、同じなら ID の順。
    /// </summary>
    public static IEnumerable<Detour> DetourCandidates(PlanningResult result, IReadOnlyList<PlanningAgent> agents)
    {
        var blockedBy = result.Plans.Where(plan => plan.Status == PlanStatus.Blocked).ToDictionary(plan => plan.AgentId, plan => plan.BlockedBy);

        bool InCycle(string start)
        {
            var seen = new HashSet<string>();
            var pending = new Stack<string>(blockedBy[start]);
            while (pending.TryPop(out var current))
            {
                if (current == start)
                {
                    return true;
                }

                if (seen.Add(current) && blockedBy.TryGetValue(current, out var next))
                {
                    foreach (var id in next)
                    {
                        pending.Push(id);
                    }
                }
            }

            return false;
        }

        return agents
            .Where(agent => blockedBy.ContainsKey(agent.Id) && InCycle(agent.Id))
            .OrderBy(agent => agent.Due is DueIn)
            .ThenByDescending(agent => agent.Due is DueIn { Remaining: var remaining } ? remaining : TimeSpan.Zero)
            .ThenBy(agent => agent.Id, StringComparer.Ordinal)
            .Select(agent => new Detour(agent.Id, agent.Due is DueIn
                ? "互いを塞いで行けない AGV のうち、搬送のない移動がないので、搬送の必要時刻の遅い順に選びました"
                : "互いを塞いで行けない AGV のうち、搬送のない移動を先に選びました"));
    }

    /// <summary>
    /// 退かせる AGV。行き先へ行けず、退いてよく、<paramref name="freed"/> の AGV を塞いでいるもの（頼みの並び順）。
    /// </summary>
    /// <param name="freed">通したい AGV。</param>
    public static IReadOnlyList<Detour> YieldCandidates(PlanningResult result, IReadOnlyList<PlanningAgent> agents, Func<string, bool> freed)
    {
        var blocked = result.Plans.Where(plan => plan.Status == PlanStatus.Blocked).ToArray();
        var stuck = blocked.Select(plan => plan.AgentId).ToHashSet();
        var blocking = blocked.Where(plan => freed(plan.AgentId)).SelectMany(plan => plan.BlockedBy).ToHashSet();
        return [.. agents
            .Where(agent => agent.MayYield && stuck.Contains(agent.Id) && blocking.Contains(agent.Id))
            .Select(agent => new Detour(agent.Id, "行き先へ行けないまま、ほかの AGV を塞いでいるので、退かせます", Yields: true))];
    }
}
