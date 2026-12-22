using System.Diagnostics;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PerformanceTests;

/// <summary>全台の経路の計画を立て直す時間（docs/domain/system.md「応答時間」：1秒以内。plan.md PF-1）。</summary>
public class FleetPlanningTimeTests(ITestOutputHelper output)
{
    private const int Size = 20;
    private const int Agvs = 100;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);
    private static readonly AgentMotion Motion = new(500, 250, 90);

    private static PlanningRequest Request()
    {
        var map = new PlanningMap(
            Enumerable.Range(0, Size * Size).Select(i => new PlanningNode(Grid.Id(i / Size, i % Size), CanRotate: true, ForwardEntryOnly: false, BackwardExitOnly: false)),
            Grid.Edges(Size).Select(e => new PlanningEdge(e.From, e.To, Grid.DistanceMm, e.Heading, OneWay: false)));
        var agents = Grid.Trips(Size, Agvs)
            .Select((trip, index) => new PlanningAgent($"AGV-{index + 1:D3}", new AgentPose(trip.Start, 90), Motion, new AgentGoal(trip.Goal, ArrivalHeading.Any), Committed: [], Movable: false)
            {
                Due = DueTime.In(TimeSpan.FromMinutes(5 + (index % 10))),
            })
            .ToArray();
        return new PlanningRequest(map, agents, Obstacles: [], ImprovementBudget: TimeSpan.FromMilliseconds(200), Horizon: TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void AGV100台の全台の計画を1秒以内に立て直す()
    {
        var planner = new PrioritizedPlanner();
        var request = Request();
        planner.Plan(request); // 初めての呼び出し（JIT）は数えない

        var watch = Stopwatch.StartNew();
        var result = planner.Plan(request);
        watch.Stop();

        output.WriteLine($"AGV {Agvs}台、パネル {Size * Size}枚：{watch.Elapsed.TotalMilliseconds:F0}ms（計画できた AGV {result.Plans.Count(p => p.Status == PlanStatus.Planned)}台）");
        Assert.True(watch.Elapsed <= Target, $"全台の計画に {watch.Elapsed.TotalMilliseconds:F0}ms かかりました（目標 {Target.TotalMilliseconds:F0}ms 以内）。");
    }
}
