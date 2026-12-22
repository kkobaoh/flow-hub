using System.Diagnostics;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.PerformanceTests;

/// <summary>
/// AGV からの通知を受けてから、取りに来ている GET に次のコマンドを返すまで（docs/domain/system.md「応答時間」：200ms 以内。plan.md PF-2）。
/// AGV 100台を格子の工場で一斉に走らせ、AGV と同じ公開の入り口（<see cref="AgvLink"/>）で、動作の完了を知らせては次のコマンドを取りに行く。
/// この目標は、全台の計画の立て直しを含まないもの。通知の中で全台を立て直したとき（塞がれた AGV がいるときに着いた、
/// 止まり続ける AGV をほかの AGV が待っていた、など）は、全台の計画の目標（1秒以内）で測る。
/// </summary>
public class AgvNotificationTimeTests(ITestOutputHelper output)
{
    private const int Size = 20;
    private const int Agvs = 100;
    private static readonly TimeSpan Target = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ReplanTarget = TimeSpan.FromSeconds(1);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>計画を頼まれた回数を数えるもの（計画は中身に任せる）。</summary>
    private sealed class CountingPlanner(IPathPlanner inner) : IPathPlanner
    {
        public int Count { get; private set; }

        public PlanningResult Plan(PlanningRequest request)
        {
            Count++;
            return inner.Plan(request);
        }
    }

    /// <summary>走らせている AGV の様子（最後に受け取ったコマンドの番号と、まだ終えたと知らせていない動作）。</summary>
    private sealed class Driven(AgvSerialNumber id, PanelId goal)
    {
        public AgvSerialNumber Id { get; } = id;

        public PanelId Goal { get; } = goal;

        public long LastReceived { get; set; } = -1;

        public long Motion { get; set; }

        public Queue<AgvStep> Steps { get; } = new();
    }

    private static async Task<(AgvLink Link, Driven[] Agvs, CountingPlanner Planner)> StartAsync()
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            Enumerable.Range(0, Size * Size).Select(i => new Panel(new PanelId(Grid.Id(i / Size, i % Size)), PanelType.Normal, false)),
            Grid.Edges(Size).Select(e => new Connection(new PanelId(e.From), new PanelId(e.To), Grid.DistanceMm, new Heading(e.Heading), OneWay: false))).Snapshot!);
        var planner = new CountingPlanner(new PrioritizedPlanner(TimeProvider.System));
        var traffic = new TrafficService(store, store, new IgnoringPublisher(), TimeProvider.System, new RoutePlanner(), planner);
        var link = new AgvLink(traffic);
        var trips = Grid.Trips(Size, Agvs);
        var agvs = new Driven[Agvs];
        for (var index = 0; index < Agvs; index++)
        {
            var agv = agvs[index] = new Driven(new AgvSerialNumber($"AGV-{index + 1:D3}"), new PanelId(trips[index].Goal));
            traffic.RegisterAgv(agv.Id, new AgvMotion(500, 250, 90));
            await traffic.ResetPositionAsync(agv.Id, new KnownAgvPosition(new PanelId(trips[index].Start), new Heading(90)), None);
            var reset = Assert.Single(await link.TakeCommandsAsync(agv.Id, agv.LastReceived, None));
            agv.LastReceived = reset.Number;
            await link.ReportAsync(agv.Id, new AgvPositionResetCompletedReport(reset.Number), None);
        }

        for (var index = 0; index < Agvs; index++)
        {
            await traffic.MoveAgvAsync(agvs[index].Id, agvs[index].Goal, MoveDeadline.At(DateTimeOffset.MaxValue), "perf", None);
        }

        return (link, agvs, planner);
    }

    /// <summary>取りに行き、動作コマンドがあれば、受け取ったと知らせて、その動作を覚える。</summary>
    private static async Task TakeAsync(AgvLink link, Driven agv)
    {
        foreach (var command in await link.TakeCommandsAsync(agv.Id, agv.LastReceived, None))
        {
            agv.LastReceived = command.Number;
            if (command is AgvMotionCommand motion)
            {
                await link.ReportAsync(agv.Id, new AgvMotionReceivedReport(motion.Number), None);
                agv.Motion = motion.Number;
                foreach (var step in motion.Steps)
                {
                    agv.Steps.Enqueue(step);
                }
            }
        }
    }

    private static AgvReport Done(long motion, AgvStep step) => step switch
    {
        AgvForwardStep forward => new AgvMovedReport(motion, AgvMoveDirection.Forward, forward.To),
        AgvBackwardStep backward => new AgvMovedReport(motion, AgvMoveDirection.Backward, backward.To),
        AgvRotateStep rotate => new AgvRotatedReport(motion, rotate.Heading),
        _ => throw new InvalidOperationException($"この見本では出ない動作です：{step}"),
    };

    [Fact]
    public async Task AGV100台が走っていても通知を受けてから次のコマンドを返すまでが200ms以内()
    {
        var (link, agvs, planner) = await StartAsync();
        foreach (var agv in agvs)
        {
            await TakeAsync(link, agv);
        }

        // 1回ごとに、1台が動作を1つ終えたと知らせ、すぐに次のコマンドを取りに行く。そこまでの時間を測る
        var times = new List<TimeSpan>();
        var replans = new List<TimeSpan>();
        var watch = new Stopwatch();
        for (var round = 0; round < 400 && agvs.Any(a => a.Steps.Count > 0); round++)
        {
            foreach (var agv in agvs.Where(a => a.Steps.Count > 0))
            {
                var step = agv.Steps.Dequeue();
                var plansBefore = planner.Count;
                watch.Restart();
                await link.ReportAsync(agv.Id, Done(agv.Motion, step), None);
                await TakeAsync(link, agv);
                watch.Stop();
                (planner.Count > plansBefore ? replans : times).Add(watch.Elapsed);
            }

            foreach (var agv in agvs.Where(a => a.Steps.Count == 0))
            {
                await TakeAsync(link, agv); // 順番待ちで渡してもらえていなかった区間
            }
        }

        var measured = times.Skip(Agvs).OrderBy(t => t).ToArray(); // 初めの1周（JIT）は数えない
        var slowest = measured[^1];
        var slowestReplan = replans.Count == 0 ? TimeSpan.Zero : replans.Max();
        output.WriteLine(
            $"AGV {Agvs}台の通知 {measured.Length}回：中央 {measured[measured.Length / 2].TotalMilliseconds:F1}ms、" +
            $"99% {measured[(int)(measured.Length * 0.99)].TotalMilliseconds:F1}ms、最大 {slowest.TotalMilliseconds:F1}ms。" +
            $"全台の計画を立て直した通知 {replans.Count}回：最大 {slowestReplan.TotalMilliseconds:F1}ms");
        Assert.True(slowest <= Target, $"通知から次のコマンドまで、最大 {slowest.TotalMilliseconds:F0}ms かかりました（目標 {Target.TotalMilliseconds:F0}ms 以内）。");
        Assert.True(slowestReplan <= ReplanTarget, $"全台の計画を立て直した通知から次のコマンドまで、最大 {slowestReplan.TotalMilliseconds:F0}ms かかりました（目標 {ReplanTarget.TotalMilliseconds:F0}ms 以内）。");
    }
}
