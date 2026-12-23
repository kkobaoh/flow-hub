using System.Diagnostics;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Traffic.Contracts;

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

    /// <summary>
    /// 渋滞：格子の上下に行き止まりが並び、上と下の2台が、互いのいる行き止まりを行き先にしている（50組）。右の端の待機パネルは組より少ないので、
    /// 解けない組が残り、寄り道の候補を何度も試す。
    /// </summary>
    private static PlanningRequest JamRequest(TimeSpan detourBudget)
    {
        const int Columns = Agvs / 2;
        const int Rows = 8;
        const int Standbys = 20;
        var nodes = new List<PlanningNode>();
        var edges = new List<PlanningEdge>();
        static PlanningNode Normal(string id, bool standby = false) => new(id, CanRotate: true, ForwardEntryOnly: false, BackwardExitOnly: false, IsStandby: standby);
        static PlanningNode DeadEnd(string id) => new(id, CanRotate: false, ForwardEntryOnly: true, BackwardExitOnly: true);
        for (var column = 0; column < Columns; column++)
        {
            nodes.AddRange([DeadEnd($"N{column}"), DeadEnd($"S{column}")]);
            edges.Add(new PlanningEdge($"P0-{column}", $"N{column}", 800, 0, OneWay: false));
            edges.Add(new PlanningEdge($"P{Rows - 1}-{column}", $"S{column}", 800, 180, OneWay: false));
            for (var row = 0; row < Rows; row++)
            {
                nodes.Add(Normal($"P{row}-{column}"));
                if (row > 0)
                {
                    edges.Add(new PlanningEdge($"P{row - 1}-{column}", $"P{row}-{column}", 800, 180, OneWay: false));
                }

                if (column > 0)
                {
                    edges.Add(new PlanningEdge($"P{row}-{column - 1}", $"P{row}-{column}", 800, 90, OneWay: false));
                }
            }
        }

        for (var index = 0; index < Standbys; index++)
        {
            nodes.Add(Normal($"W{index}", standby: true));
            edges.Add(new PlanningEdge(index == 0 ? $"P0-{Columns - 1}" : $"W{index - 1}", $"W{index}", 800, 90, OneWay: false));
        }

        PlanningAgent Swapper(int number, string from, int heading, string to) =>
            new($"AGV-{number:D3}", new AgentPose(from, heading), Motion, new AgentGoal(to, ArrivalHeading.Any), Committed: [], Movable: false)
            {
                Due = DueTime.In(TimeSpan.FromMinutes(5 + (number % 10))),
            };
        var agents = Enumerable.Range(0, Columns)
            .SelectMany(column => new[] { Swapper((2 * column) + 1, $"N{column}", 0, $"S{column}"), Swapper((2 * column) + 2, $"S{column}", 180, $"N{column}") })
            .ToArray();
        return new PlanningRequest(new PlanningMap(nodes, edges), agents, Obstacles: [], ImprovementBudget: TimeSpan.FromMilliseconds(200), Horizon: TimeSpan.FromMinutes(10))
        {
            DetourBudget = detourBudget,
        };
    }

    [Fact]
    public void AGV100台が互いを塞いで渋滞していても全台の計画を1秒以内に立て直す()
    {
        var planner = new PrioritizedPlanner();
        var request = JamRequest(new TrafficPlanningOptions().DetourBudget);
        planner.Plan(request); // 初めての呼び出し（JIT）は数えない

        var watch = Stopwatch.StartNew();
        var result = planner.Plan(request);
        watch.Stop();

        output.WriteLine($"渋滞した AGV {Agvs}台：{watch.Elapsed.TotalMilliseconds:F0}ms（計画できた AGV {result.Plans.Count(p => p.Status == PlanStatus.Planned)}台、寄り道の試し {result.DetourTrials}）");
        Assert.True(watch.Elapsed <= Target, $"全台の計画に {watch.Elapsed.TotalMilliseconds:F0}ms かかりました（目標 {Target.TotalMilliseconds:F0}ms 以内）。");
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
