using FlowHub.PathPlanning.Contracts;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 互いを塞いで行けない AGV の片方を、待機パネルに寄り道させて解くテスト（docs/domain/traffic.md「互いを塞いで行けない AGV」）。
/// </summary>
/// <remarks>
/// 交差点 M の北（0度）に受け渡しパネル D1、南（180度）に受け渡しパネル ST、東（90度）に待機パネル S1、西（270度）に待機パネル S2（S1 より遠い）。
/// </remarks>
public class DetourTests
{
    private static PlanningAgent Mover(string id, string node, int heading, string goal, double? dueMinutes = null) =>
        new(id, new AgentPose(node, heading), Motion, new AgentGoal(goal, ArrivalHeading.Any), Committed: [], Movable: false)
        {
            Due = dueMinutes is { } minutes ? DueTime.In(TimeSpan.FromMinutes(minutes)) : DueTime.None,
        };

    private static PlanningMap Cross(bool withS1 = true, bool withS2 = true)
    {
        var nodes = new List<PlanningNode> { Normal("M"), Transfer("D1"), Transfer("ST") };
        var edges = new List<PlanningEdge> { Edge("M", "D1", 0), Edge("M", "ST", 180) };
        if (withS1)
        {
            nodes.Add(Standby("S1"));
            edges.Add(Edge("M", "S1", 90));
        }

        if (withS2)
        {
            nodes.Add(Standby("S2"));
            edges.Add(Edge("M", "S2", 270, distance: 1200));
        }

        return new PlanningMap(nodes, edges);
    }

    [Fact]
    public void 互いの位置を行き先にした2台は必要時刻の遅いほうを一番近い待機パネルに寄り道させて両方行ける()
    {
        var result = Plan(Cross(), [Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5), Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9)]);

        var agv1 = PlanOf(result, "AG0001");
        var agv2 = PlanOf(result, "AG0002");
        Assert.Equal(PlanStatus.Planned, agv1.Status);
        Assert.Equal(PlanStatus.Planned, agv2.Status);
        Assert.Equal(["M", "ST"], MovesTo(agv1));
        Assert.Equal(["M", "S1", "M", "D1"], MovesTo(agv2));
        Assert.IsType<NoDetour>(agv1.Detour);
        var detour = Assert.IsType<DetourVia>(agv2.Detour);
        Assert.Equal("S1", detour.Standby);
        Assert.Contains("必要時刻", detour.Reason, StringComparison.Ordinal);
        Assert.Contains("S1", detour.Reason, StringComparison.Ordinal);
        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["ST"]); // AG0002 が出てから、AG0001 が入る
        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["D1"]);
    }

    [Fact]
    public void 寄り道するのは頼みの並び順によらず必要時刻の遅いほう()
    {
        var result = Plan(Cross(), [Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9), Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5)]);

        Assert.IsType<DetourVia>(PlanOf(result, "AG0002").Detour);
        Assert.IsType<NoDetour>(PlanOf(result, "AG0001").Detour);
    }

    [Fact]
    public void 搬送のない移動を搬送より先に寄り道させ同じならIDの順に選ぶ()
    {
        var noDue = Plan(Cross(), [Mover("AG0001", "D1", 0, goal: "ST"), Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9)]);
        Assert.Contains("搬送のない", Assert.IsType<DetourVia>(PlanOf(noDue, "AG0001").Detour).Reason, StringComparison.Ordinal);
        Assert.Equal(PlanStatus.Planned, PlanOf(noDue, "AG0002").Status);

        var same = Plan(Cross(), [Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 5), Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5)]);
        Assert.IsType<DetourVia>(PlanOf(same, "AG0001").Detour);
        Assert.IsType<NoDetour>(PlanOf(same, "AG0002").Detour);
    }

    [Fact]
    public void 近い待機パネルがふさがっていれば次に近い空いている待機パネルに寄り道する()
    {
        var result = Plan(
            Cross(),
            [Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5), Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9)],
            [new PlanningObstacle("AG0009", ["S1"])]);

        Assert.Equal("S2", Assert.IsType<DetourVia>(PlanOf(result, "AG0002").Detour).Standby);
        Assert.Equal(PlanStatus.Planned, PlanOf(result, "AG0001").Status);
    }

    /// <summary>見るたびに1秒進む時計（決まった回数だけ試して打ち切るため）。</summary>
    private sealed class SteppingClock : TimeProvider
    {
        private long _seconds;

        public override long TimestampFrequency => 1;

        public override long GetTimestamp() => ++_seconds;
    }

    private static PlanningResult PlanWithLimit(PlanningMap map, int firstCandidate) =>
        new PrioritizedPlanner(new SteppingClock()).Plan(
            new PlanningRequest(map, [Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5), Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9)], [], ImprovementBudget: TimeSpan.Zero, Horizon)
            {
                DetourBudget = TimeSpan.FromSeconds(1),
                FirstDetourCandidate = firstCandidate,
            });

    [Fact]
    public void 寄り道の試しは時間の上限で打ち切り続きの候補の位置を返す()
    {
        var map = Cross(withS1: false, withS2: false); // どちらを寄り道させても解けない

        var first = PlanWithLimit(map, firstCandidate: 0);
        var second = PlanWithLimit(map, firstCandidate: 1);

        Assert.Equal(DetourTrials.CutOff(next: 1), first.DetourTrials);
        Assert.Equal(DetourTrials.CutOff(next: 0), second.DetourTrials); // 最後の候補の次は、はじめの候補に戻る
        Assert.Equal(PlanStatus.Blocked, PlanOf(first, "AG0001").Status);
        Assert.Equal(DetourTrials.Completed, Plan(map, [Mover("AG0001", "D1", 0, goal: "ST"), Mover("AG0002", "ST", 180, goal: "D1")]).DetourTrials);
    }

    [Fact]
    public void 続きの候補から試すと寄り道させるAGVもそこから選ぶ()
    {
        var result = PlanWithLimit(Cross(), firstCandidate: 1);

        Assert.IsType<DetourVia>(PlanOf(result, "AG0001").Detour); // はじめの候補は、必要時刻の遅い AG0002
        Assert.Equal(PlanStatus.Planned, PlanOf(result, "AG0002").Status);
        Assert.Equal(DetourTrials.Completed, result.DetourTrials);
    }

    [Fact]
    public void 空いている待機パネルがなければ寄り道させず塞がれていて行けないままにする()
    {
        var result = Plan(Cross(withS1: false, withS2: false), [Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5), Mover("AG0002", "ST", 180, goal: "D1", dueMinutes: 9)]);

        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0002").Status);
        Assert.Equal(["AG0002"], PlanOf(result, "AG0001").BlockedBy);
        Assert.IsType<NoDetour>(PlanOf(result, "AG0002").Detour);
    }

    [Fact]
    public void 動かせないAGVに塞がれているだけなら寄り道させない()
    {
        // AG0001 を塞いでいるのは障害物（寄り道しても行けない）。互いを塞いではいない
        var result = Plan(Cross(), [Mover("AG0001", "D1", 0, goal: "ST", dueMinutes: 5)], [new PlanningObstacle("AG0009", ["ST"])]);

        var plan = PlanOf(result, "AG0001");
        Assert.Equal(PlanStatus.Blocked, plan.Status);
        Assert.Empty(plan.Actions);
        Assert.IsType<NoDetour>(plan.Detour);
    }

    [Fact]
    public void 三台が輪になって互いを塞いでいても1台ずつ寄り道させて全台行ける()
    {
        // 交差点 M のまわりに行き止まり A、B、C と、待機パネル S1、S2。A→B、B→C、C→A へ行きたい
        var map = new PlanningMap(
            [Normal("M"), Normal("X"), Transfer("A"), Transfer("B"), Transfer("C"), Standby("S1"), Standby("S2")],
            [Edge("M", "A", 0), Edge("M", "B", 90), Edge("M", "X", 180), Edge("X", "C", 180), Edge("X", "S1", 90), Edge("X", "S2", 270)]);

        var result = Plan(map,
        [
            Mover("AG0001", "A", 0, goal: "B", dueMinutes: 5),
            Mover("AG0002", "B", 90, goal: "C", dueMinutes: 6),
            Mover("AG0003", "C", 180, goal: "A", dueMinutes: 7),
        ]);

        Assert.All(result.Plans, plan => Assert.Equal(PlanStatus.Planned, plan.Status));
        Assert.IsType<DetourVia>(PlanOf(result, "AG0003").Detour);
    }
}
