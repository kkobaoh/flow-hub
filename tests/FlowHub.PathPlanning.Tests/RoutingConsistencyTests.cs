using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 1台の経路（Routing）と全台の経路の計画（PathPlanning）が、動き方・所要時間・同じコストの選び方でそろっていることのテスト（R4）。
/// 同じ小さなマップを両方に流し、ほかの AGV がいないときの計画が、1台の経路と同じ動作の並びと所要時間になることを確かめる。
/// </summary>
public class RoutingConsistencyTests
{
    private const double Forward = 500;
    private const double Backward = 250;
    private const double Rotation = 90;

    /// <summary>ノード：(ID, 回転できるか, 前進でだけ入れるか, 後退でだけ出られるか)。つながり：(From, To, 距離, 向き, 一方通行)。</summary>
    private sealed record SmallMap(
        IReadOnlyList<(string Id, bool CanRotate, bool ForwardEntryOnly, bool BackwardExitOnly)> Nodes,
        IReadOnlyList<(string From, string To, int DistanceMm, int Heading, bool OneWay)> Edges);

    private static (string Id, bool, bool, bool) Normal(string id) => (id, true, false, false);

    private static (string Id, bool, bool, bool) DeadEnd(string id) => (id, false, true, true);

    public static TheoryData<string, string, int, string, int?> Cases() => new()
    {
        // マップ、出発、出発の向き、行き先、着いたときの向き（null は問わない）
        { "straight", "A", 0, "C", null },
        { "straight", "A", 90, "C", null }, // 向きを変えてから進むか、後退で進むか
        { "straight", "C", 180, "A", 0 }, // 着いたときの向きを決める
        { "square", "A", 0, "D", null }, // 同じコストの道が2つある
        { "square", "D", 180, "A", null },
        { "deadEnd", "A", 0, "T", null }, // 行き止まりには前進で入る
        { "deadEnd", "T", 90, "B", null }, // 行き止まりからは後退で出る
        { "oneWay", "A", 0, "C", null },
        { "oneWay", "C", 180, "A", null },
    };

    private static SmallMap MapOf(string name) => name switch
    {
        "straight" => new(
            [Normal("A"), Normal("B"), Normal("C")],
            [("A", "B", 800, 0, false), ("B", "C", 1200, 0, false)]),
        "square" => new(
            [Normal("A"), Normal("B"), Normal("C"), Normal("D")],
            [("A", "B", 800, 0, false), ("B", "D", 800, 90, false), ("A", "C", 800, 90, false), ("C", "D", 800, 0, false)]),
        "deadEnd" => new(
            [Normal("A"), Normal("B"), DeadEnd("T")],
            [("A", "B", 800, 0, false), ("B", "T", 600, 90, false)]),
        "oneWay" => new(
            [Normal("A"), Normal("B"), Normal("C"), Normal("D")],
            [("A", "B", 800, 0, true), ("B", "C", 800, 0, true), ("C", "D", 800, 90, false), ("D", "A", 1600, 180, false)]),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "知らないマップです。"),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ほかのAGVがいなければ全台の計画は1台の経路と同じ動作と所要時間になる(string map, string start, int heading, string goal, int? arrival)
    {
        var small = MapOf(map);

        var route = new RoutePlanner().Plan(new RouteRequest(
            new RouteGraph(
                small.Nodes.Select(n => new RouteNode(n.Id, n.CanRotate, n.ForwardEntryOnly, n.BackwardExitOnly)),
                small.Edges.Select(e => new RouteEdge(e.From, e.To, e.DistanceMm, e.Heading, e.OneWay))),
            new Pose(start, heading),
            goal,
            arrival is { } degrees ? GoalHeading.Exactly(degrees) : GoalHeading.Any,
            new MotionProfile(Forward, Backward, Rotation)));

        var plan = new PrioritizedPlanner().Plan(new PlanningRequest(
            new PlanningMap(
                small.Nodes.Select(n => new PlanningNode(n.Id, n.CanRotate, n.ForwardEntryOnly, n.BackwardExitOnly)),
                small.Edges.Select(e => new PlanningEdge(e.From, e.To, e.DistanceMm, e.Heading, e.OneWay))),
            [new PlanningAgent(
                "AG0001",
                new AgentPose(start, heading),
                new AgentMotion(Forward, Backward, Rotation),
                new AgentGoal(goal, arrival is { } exact ? ArrivalHeading.Exactly(exact) : ArrivalHeading.Any),
                Committed: [],
                Movable: true)],
            [],
            TimeSpan.Zero,
            TimeSpan.FromMinutes(10))).Plans.Single();

        Assert.True(route.Found);
        Assert.Equal(PlanStatus.Planned, plan.Status);
        Assert.Equal(route.Steps.Select(Describe), plan.Actions.Select(a => Describe(a.Action)));
        Assert.Equal(route.Cost, plan.Actions.Count == 0 ? TimeSpan.Zero : plan.Actions[^1].End - plan.Actions[0].Start);
    }

    private static string Describe(RouteStep step) => step switch
    {
        MoveStep move => $"{move.Direction} {move.From}->{move.To}",
        RotateStep rotate => $"Rotate {rotate.NodeId} {rotate.ToHeading}",
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, "知らない動作です。"),
    };

    private static string Describe(AgentAction action) => action switch
    {
        MoveAction move => $"{move.Direction} {move.From}->{move.To}",
        RotateAction rotate => $"Rotate {rotate.NodeId} {rotate.ToHeading}",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "知らない動作です。"),
    };
}
