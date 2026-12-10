using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 寄り道を試す AGV の選び方のテスト。塞がれていて行けない AGV のうち、互いを塞いでいる輪の中のもの。
/// 搬送のない移動を先に、必要時刻の遅い順、同じなら ID の順。
/// </summary>
public class MutualBlocksTests
{
    private static PlanningAgent Agent(string id, DueTime? due = null) =>
        new(id, new AgentPose("A", 0), Motion, new AgentGoal("B", ArrivalHeading.Any), [], Movable: true) { Due = due ?? DueTime.None };

    private static AgentPlan Blocked(string id, params string[] by) => new(id, PlanStatus.Blocked, []) { BlockedBy = by };

    private static PlanningResult Result(params AgentPlan[] plans) => new(plans, new Dictionary<string, IReadOnlyList<string>>());

    [Fact]
    public void 輪になっていない塞がれ方のAGVは選ばない()
    {
        PlanningAgent[] agents = [Agent("AG0001"), Agent("AG0002"), Agent("AG0003")];
        var result = Result(Blocked("AG0001", "AG0002"), Blocked("AG0002", "AG0003"), new AgentPlan("AG0003", PlanStatus.Planned, []));

        Assert.Empty(MutualBlocks.DetourCandidates(result, agents));
    }

    [Fact]
    public void 塞いでいる相手をたどって自分に戻るAGVだけを選ぶ()
    {
        PlanningAgent[] agents = [Agent("AG0001"), Agent("AG0002"), Agent("AG0003"), Agent("AG0004")];
        var result = Result(
            Blocked("AG0001", "AG0002"),
            Blocked("AG0002", "AG0003"),
            Blocked("AG0003", "AG0001"),
            Blocked("AG0004", "AG0001"));

        Assert.Equal(["AG0001", "AG0002", "AG0003"], MutualBlocks.DetourCandidates(result, agents).Select(d => d.AgentId));
    }

    [Fact]
    public void 搬送のない移動を先に必要時刻の遅い順に同じならIDの順に選ぶ()
    {
        PlanningAgent[] agents =
        [
            Agent("AG0001", DueTime.In(TimeSpan.FromSeconds(10))),
            Agent("AG0002", DueTime.In(TimeSpan.FromSeconds(30))),
            Agent("AG0003"),
            Agent("AG0004", DueTime.In(TimeSpan.FromSeconds(30))),
        ];
        var result = Result(
            Blocked("AG0001", "AG0002"),
            Blocked("AG0002", "AG0003"),
            Blocked("AG0003", "AG0004"),
            Blocked("AG0004", "AG0001"));

        var candidates = MutualBlocks.DetourCandidates(result, agents).ToArray();

        Assert.Equal(["AG0003", "AG0002", "AG0004", "AG0001"], candidates.Select(d => d.AgentId));
        Assert.Equal("互いを塞いで行けない AGV のうち、搬送のない移動を先に選びました", candidates[0].Why);
        Assert.Equal("互いを塞いで行けない AGV のうち、搬送のない移動がないので、搬送の必要時刻の遅い順に選びました", candidates[1].Why);
    }
}
