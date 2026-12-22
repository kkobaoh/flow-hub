using FlowHub.PathPlanning.Contracts;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 通り道を塞いでいる、行き先のない動かせる AGV を、待機パネルへどかすテスト。
/// </summary>
public class EvacuationTests
{
    private static PlanningAgent Mover(string id, string node, int heading, string goal) =>
        new(id, new AgentPose(node, heading), Motion, new AgentGoal(goal, ArrivalHeading.Any), Committed: [], Movable: false);

    private static PlanningAgent Idle(string id, string node, int heading, bool movable = true) =>
        new(id, new AgentPose(node, heading), Motion, PlanningGoal.None, Committed: [], Movable: movable);

    /// <summary>
    /// N →(180度) M →(180度) S の通路。M の東（90度）に待機パネル P1、西（270度）に待機パネル P2（P1 より遠い）。
    /// </summary>
    private static PlanningMap Corridor(bool farStandbyOnly = false) =>
        new(
            [Normal("N"), Normal("M"), Normal("S"), Standby("P1"), Standby("P2")],
            [
                Edge("N", "M", 180),
                Edge("M", "S", 180),
                Edge("M", "P1", 90, distance: farStandbyOnly ? 2000 : 800),
                Edge("M", "P2", 270, distance: 1200),
            ]);

    [Fact]
    public void 通り道を塞いでいる動かせるAGVは一番近い空いている待機パネルへどかしてから通る()
    {
        var result = Plan(Corridor(), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        var evacuated = PlanOf(result, "AG0002");
        Assert.Equal(PlanStatus.Planned, evacuated.Status);
        Assert.Equal(new MoveAction(AgentDirection.Forward, "M", "P1", 800), evacuated.Actions[^1].Action);
        Assert.Equal(PlanStatus.Planned, PlanOf(result, "AG0001").Status);
        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 一番近い待機パネルは移動コストで測る()
    {
        // P1 は 2000mm 先、P2 は 1200mm 先（ただし向きを変える回転が要る）。所要時間で比べる
        var result = Plan(Corridor(farStandbyOnly: true), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        // P1：前進 2000mm = 4秒。P2：180度の回転 2秒 ＋ 前進 1200mm 2.4秒 = 4.4秒。P1 のほうが近い
        Assert.Equal(new MoveAction(AgentDirection.Forward, "M", "P1", 2000), PlanOf(result, "AG0002").Actions[^1].Action);
    }

    [Fact]
    public void 動かせないAGVはどかさない()
    {
        var result = Plan(Corridor(), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90, movable: false));

        Assert.Equal(PlanStatus.Stays, PlanOf(result, "AG0002").Status);
        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
    }

    [Fact]
    public void ほかのAGVが止まり続ける待機パネルは使わない()
    {
        // P1 には AG0003 が止まっている。AG0002 は P2 へどく
        var result = Plan(Corridor(), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90), Idle("AG0003", "P1", 90, movable: false));

        var evacuated = PlanOf(result, "AG0002");
        Assert.Equal("P2", ((MoveAction)evacuated.Actions[^1].Action).To);
    }

    [Fact]
    public void ほかのAGVがこれから出ていく待機パネルは使わない()
    {
        // M の東の Y から、待機パネル P1 へ入れる。P1 にいる AG0003 は、Y を通って Z へ出ていく。
        // 出ていくのを待って P1 へ入るほうが、西の遠い P2 へ行くより早く着くが、P1 は空いているとはみなさない
        var map = new PlanningMap(
            [Normal("N"), Normal("M"), Normal("S"), Normal("Y"), Normal("Z"), Standby("P1"), Standby("P2")],
            [Edge("N", "M", 180), Edge("M", "S", 180), Edge("M", "Y", 90), Edge("Y", "Z", 0), Edge("Y", "P1", 180), Edge("M", "P2", 270, distance: 20000)]);

        var result = Plan(map, Mover("AG0003", "P1", 180, goal: "Z"), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        Assert.Equal("P2", ((MoveAction)PlanOf(result, "AG0002").Actions[^1].Action).To);
    }

    [Fact]
    public void ほかのAGVの行き先の待機パネルは使わない()
    {
        // AG0003 が P1 へ向かう。AG0002 は P2 へどく
        var map = new PlanningMap(
            [Normal("N"), Normal("M"), Normal("S"), Normal("E"), Standby("P1"), Standby("P2")],
            [Edge("N", "M", 180), Edge("M", "S", 180), Edge("M", "P1", 90), Edge("M", "P2", 270, distance: 1200), Edge("S", "E", 90)]);

        var result = Plan(map, Mover("AG0003", "S", 0, goal: "P1"), Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        Assert.Equal("P2", ((MoveAction)PlanOf(result, "AG0002").Actions[^1].Action).To);
    }

    [Fact]
    public void 空いている待機パネルがなければどかさず塞がれていて行けないとする()
    {
        var map = new PlanningMap([Normal("N"), Normal("M"), Normal("S")], [Edge("N", "M", 180), Edge("M", "S", 180)]);

        var result = Plan(map, Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        Assert.Equal(PlanStatus.Stays, PlanOf(result, "AG0002").Status);
        Assert.Equal(PlanStatus.Blocked, PlanOf(result, "AG0001").Status);
    }

    [Fact]
    public void 受け渡しパネルにはどかさない()
    {
        var map = new PlanningMap(
            [Normal("N"), Normal("M"), Normal("S"), Transfer("T")],
            [Edge("N", "M", 180), Edge("M", "S", 180), Edge("M", "T", 90)]);

        var result = Plan(map, Mover("AG0001", "N", 180, goal: "S"), Idle("AG0002", "M", 90));

        Assert.Equal(PlanStatus.Stays, PlanOf(result, "AG0002").Status);
    }

    [Fact]
    public void 塞いでいなければどかさない()
    {
        var result = Plan(Corridor(), Mover("AG0001", "N", 180, goal: "M"), Idle("AG0002", "S", 0));

        Assert.Equal(PlanStatus.Stays, PlanOf(result, "AG0002").Status);
        Assert.Empty(PlanOf(result, "AG0002").Actions);
    }
}
