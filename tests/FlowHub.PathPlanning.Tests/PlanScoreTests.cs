using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 計画のよさ（計画の改善で比べる）のテスト。計画できなかった AGV の数、必要時刻に対する遅れの合計、到着時刻の合計の順に比べる。
/// </summary>
public class PlanScoreTests
{
    private static PlanningAgent Agent(string id, PlanningGoal goal, DueTime? due = null) =>
        new(id, new AgentPose("A", 0), Motion, goal, [], Movable: true) { Due = due ?? DueTime.None };

    private static AgentGoal GoalAt(string node) => new(node, ArrivalHeading.Any);

    private static AgentPlan Arrives(string id, double seconds) =>
        new(id, PlanStatus.Planned, [new TimedAction(new MoveAction(AgentDirection.Forward, "A", "B", 800), TimeSpan.Zero, Seconds(seconds))]);

    private static PlanningResult Result(params AgentPlan[] plans) => new(plans, new Dictionary<string, IReadOnlyList<string>>());

    [Fact]
    public void 行き先があるのに計画できなかったAGVだけを数える()
    {
        PlanningAgent[] agents = [Agent("AG0001", GoalAt("B")), Agent("AG0002", GoalAt("B")), Agent("AG0003", PlanningGoal.None)];
        var result = Result(
            new AgentPlan("AG0001", PlanStatus.Blocked, []),
            new AgentPlan("AG0002", PlanStatus.NoRoute, []),
            new AgentPlan("AG0003", PlanStatus.Stays, []));

        Assert.Equal(new PlanScore(2, 0, 0), PlanScore.Of(result, agents));
    }

    [Fact]
    public void 到着時刻は最後の動作の終わりを足し動作のない計画は数えない()
    {
        PlanningAgent[] agents = [Agent("AG0001", GoalAt("B")), Agent("AG0002", GoalAt("B")), Agent("AG0003", GoalAt("A"))];
        var result = Result(Arrives("AG0001", 2), Arrives("AG0002", 3), new AgentPlan("AG0003", PlanStatus.Planned, []));

        Assert.Equal(new PlanScore(0, 0, Seconds(5).Ticks), PlanScore.Of(result, agents));
    }

    [Fact]
    public void 遅れは必要時刻を過ぎたぶんだけでちょうどなら遅れない()
    {
        PlanningAgent[] agents =
        [
            Agent("AG0001", GoalAt("B"), DueTime.In(Seconds(1))),
            Agent("AG0002", GoalAt("B"), DueTime.In(Seconds(3))),
            Agent("AG0003", GoalAt("B"), DueTime.In(Seconds(4))),
        ];
        var result = Result(Arrives("AG0001", 3), Arrives("AG0002", 3), Arrives("AG0003", 3));

        Assert.Equal(new PlanScore(0, Seconds(2).Ticks, Seconds(9).Ticks), PlanScore.Of(result, agents));
    }

    [Fact]
    public void 計画できなかった数を先に次に遅れを最後に到着時刻を比べる()
    {
        Assert.True(new PlanScore(0, 100, 100).CompareTo(new PlanScore(1, 0, 0)) < 0);
        Assert.True(new PlanScore(1, 0, 100).CompareTo(new PlanScore(1, 1, 0)) < 0);
        Assert.True(new PlanScore(1, 1, 0).CompareTo(new PlanScore(1, 1, 1)) < 0);
        Assert.Equal(0, new PlanScore(1, 1, 1).CompareTo(new PlanScore(1, 1, 1)));
    }
}
