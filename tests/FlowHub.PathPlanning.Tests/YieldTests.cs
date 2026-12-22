using FlowHub.PathPlanning.Contracts;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 行き先へ行けないまま、ほかの AGV を塞いでいる AGV を、待機パネルへ退かせるテスト（docs/domain/traffic.md「行けないまま塞いでいる AGV」）。
/// </summary>
/// <remarks>
/// 通路 M1 - M2 - M3（東西）。北に受け渡しパネル D1・D2・D3、M1 の西に待機パネル S1、M3 の東に待機パネル S2。
/// </remarks>
public class YieldTests
{
    private static PlanningAgent Mover(string id, string node, string goal, double due = 5, bool mayYield = true) =>
        new(id, new AgentPose(node, 0), Motion, new AgentGoal(goal, ArrivalHeading.Any), Committed: [], Movable: false)
        {
            Due = DueTime.In(TimeSpan.FromMinutes(due)),
            MayYield = mayYield,
        };

    private static PlanningMap Aisle(bool withStandby = true)
    {
        var nodes = new List<PlanningNode> { Normal("M1"), Normal("M2"), Normal("M3"), Transfer("D1"), Transfer("D2"), Transfer("D3") };
        var edges = new List<PlanningEdge> { Edge("M1", "M2", 90), Edge("M2", "M3", 90), Edge("M1", "D1", 0), Edge("M2", "D2", 0), Edge("M3", "D3", 0) };
        if (withStandby)
        {
            nodes.AddRange([Standby("S1"), Standby("S2")]);
            edges.AddRange([Edge("M1", "S1", 270), Edge("M3", "S2", 90)]);
        }

        return new PlanningMap(nodes, edges);
    }

    /// <summary>D3 で止まった AGV。D3 へ向かう AGV は、どうしても行けない。</summary>
    private static readonly PlanningObstacle[] DeadAtD3 = [new("AG0009", ["D3"])];

    [Theory]
    [InlineData(1, 9)] // 塞いでいる AGV のほうが、計画の順番が先
    [InlineData(9, 1)]
    public void 行けないまま塞いでいるAGVは待機パネルへ退きほかのAGVが行ける(double blockerDue, double otherDue)
    {
        var agents = new[] { Mover("AG0001", "D1", goal: "D3", blockerDue), Mover("AG0002", "D2", goal: "D1", otherDue) }.OrderBy(a => a.Id == "AG0001" ? blockerDue : otherDue).ToArray();

        var result = Plan(Aisle(), agents, DeadAtD3);

        var blocker = PlanOf(result, "AG0001");
        Assert.Equal(PlanStatus.Blocked, blocker.Status); // 行き先へは、まだ行けない
        Assert.Equal(["M1", "S1"], MovesTo(blocker));
        var yielded = Assert.IsType<DetourVia>(blocker.Detour);
        Assert.Equal("S1", yielded.Standby);
        Assert.Contains("ほかの AGV を塞いでいる", yielded.Reason, StringComparison.Ordinal);
        Assert.Equal(PlanStatus.Planned, PlanOf(result, "AG0002").Status);
        Assert.Equal("D1", MovesTo(PlanOf(result, "AG0002"))[^1]);
        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["D1"]);
    }

    [Fact]
    public void だれも塞いでいなければ退かせない()
    {
        var result = Plan(Aisle(), [Mover("AG0001", "D1", goal: "D3")], DeadAtD3);

        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
        Assert.Empty(PlanOf(result, "AG0001").Actions);
    }

    [Fact]
    public void 退かせてもだれも行けるようにならなければ退かせない()
    {
        // D2 へ行きたい AG0002 は、AG0001 が退いても、D2 で止まった AGV のせいで行けない
        var result = Plan(
            Aisle(),
            [Mover("AG0001", "M1", goal: "D3"), Mover("AG0002", "D1", goal: "D2")],
            [new PlanningObstacle("AG0009", ["D3"]), new PlanningObstacle("AG0008", ["D2"])]);

        Assert.All(result.Plans, plan => Assert.Empty(plan.Actions));
    }

    [Fact]
    public void 退かせてよくないAGVや空いている待機パネルがなければ退かせない()
    {
        var fixedOne = Plan(Aisle(), [Mover("AG0001", "D1", goal: "D3", mayYield: false), Mover("AG0002", "D2", goal: "D1")], DeadAtD3);
        Assert.All(fixedOne.Plans, plan => Assert.Equal((PlanStatus.Blocked, 0), (plan.Status, plan.Actions.Count)));

        var noStandby = Plan(Aisle(withStandby: false), [Mover("AG0001", "D1", goal: "D3"), Mover("AG0002", "D2", goal: "D1")], DeadAtD3);
        Assert.All(noStandby.Plans, plan => Assert.Equal((PlanStatus.Blocked, 0), (plan.Status, plan.Actions.Count)));
    }

    [Fact]
    public void 塞いでいるAGVの出口の前で待つAGVがいても両方を退かせて待っていたAGVが行ける()
    {
        // D2 の AG0001 は D3 へ行けない。AG0002 は D2 へ行きたくて、出口の M2 で待っている
        var result = Plan(Aisle(), [Mover("AG0001", "D2", goal: "D3", 1), Mover("AG0002", "M2", goal: "D2", 2)], DeadAtD3);

        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
        Assert.IsType<DetourVia>(PlanOf(result, "AG0001").Detour);
        Assert.Equal(PlanStatus.Planned, PlanOf(result, "AG0002").Status);
        Assert.Equal("D2", MovesTo(PlanOf(result, "AG0002"))[^1]);
    }

    [Theory]
    [InlineData(true)] // 出られる待機パネルが、遠くにある
    [InlineData(false)] // 出られる待機パネルがない
    public void 入ったら行き先へ出られない待機パネルへは退かせない(bool hasFartherStandby)
    {
        // 一番近い S1 へは一方通行で、入ったら、ほかの AGV がいなくなっても D3 へ行けない
        var nodes = new List<PlanningNode> { Normal("M1"), Normal("M2"), Normal("M3"), Transfer("D1"), Transfer("D2"), Transfer("D3"), Standby("S1") };
        var edges = new List<PlanningEdge> { Edge("M1", "M2", 90), Edge("M2", "M3", 90), Edge("M1", "D1", 0), Edge("M2", "D2", 0), Edge("M3", "D3", 0), Edge("M1", "S1", 270, oneWay: true) };
        if (hasFartherStandby)
        {
            nodes.Add(Standby("S2"));
            edges.Add(Edge("M3", "S2", 90));
        }

        var result = Plan(new PlanningMap(nodes, edges), [Mover("AG0001", "D1", goal: "D3", 1), Mover("AG0002", "D2", goal: "D1", 9)], DeadAtD3);

        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
        Assert.Equal(hasFartherStandby ? ["M1", "M2", "M3", "S2"] : [], MovesTo(PlanOf(result, "AG0001")));
        Assert.Equal(hasFartherStandby ? PlanStatus.Planned : PlanStatus.Blocked, PlanOf(result, "AG0002").Status);
    }
}
