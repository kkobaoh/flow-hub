using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>
/// 計画のよさ（計画の改善で比べる）。計画できなかった AGV の数、必要時刻に対する遅れの合計、到着時刻の合計（すべて小さいほどよい。この順に比べる）。
/// </summary>
internal readonly record struct PlanScore(int NotPlanned, long LatenessTicks, long ArrivalTicks) : IComparable<PlanScore>
{
    public int CompareTo(PlanScore other) =>
        NotPlanned != other.NotPlanned ? NotPlanned.CompareTo(other.NotPlanned)
        : LatenessTicks != other.LatenessTicks ? LatenessTicks.CompareTo(other.LatenessTicks)
        : ArrivalTicks.CompareTo(other.ArrivalTicks);

    /// <summary>
    /// 計画のよさを数える。計画できなかったのは、行き先があるのに計画できなかった AGV。到着時刻は、計画できて動作のある AGV の最後の動作の終わり。
    /// 遅れは、必要時刻を過ぎて着くぶん。
    /// </summary>
    public static PlanScore Of(PlanningResult result, IReadOnlyList<PlanningAgent> agents)
    {
        var byId = agents.ToDictionary(agent => agent.Id);
        var notPlanned = 0;
        long lateness = 0;
        long arrivals = 0;
        foreach (var plan in result.Plans)
        {
            var agent = byId[plan.AgentId];
            if (agent.Goal is AgentGoal && plan.Status != PlanStatus.Planned)
            {
                notPlanned++;
                continue;
            }

            if (plan.Status != PlanStatus.Planned || plan.Actions.Count == 0)
            {
                continue;
            }

            var arrival = plan.Actions[^1].End;
            arrivals += arrival.Ticks;
            if (agent.Due is DueIn { Remaining: var due } && arrival > due)
            {
                lateness += (arrival - due).Ticks;
            }
        }

        return new PlanScore(notPlanned, lateness, arrivals);
    }
}
