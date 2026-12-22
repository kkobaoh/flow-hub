using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 待ちの輪から逃がすのを、同じ行き先のあいだに 3回までにすることのテスト（docs/domain/traffic.md「保険：デッドロックを検出して解消する」。2026-12-22 に決定）。
/// 通路：N →(180度) M →(180度) S で、M の東（90度）に待機パネル P1、西（270度）に待機パネル P2、S の東（90度）に待機パネル P3。
/// </summary>
public class EscapeLimitTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>行き先のある AGV は、いつも互いを塞いでいて行けないとする（逃がしても、また輪になる）。</summary>
    private sealed class AlwaysBlockedPlanner : IPathPlanner
    {
        public PlanningResult Plan(PlanningRequest request) => new(
            [
                .. request.Agents.Select(agent => agent.Goal is NoGoal
                    ? new AgentPlan(agent.Id, PlanStatus.Stays, [])
                    : new AgentPlan(agent.Id, PlanStatus.Blocked, []) { BlockedBy = [.. request.Agents.Select(a => a.Id).Where(id => id != agent.Id)] }),
            ],
            new Dictionary<string, IReadOnlyList<string>>());
    }

    private static PanelId P(string id) => new(id);

    private static async Task<(TrafficService Service, FakeTimeProvider Clock, RecordingPublisher Events)> BlockedPairAsync()
    {
        static Panel Panel(string id, PanelType type) => new(P(id), type, HasChargingPin: false);
        static Connection Line(string from, string to, int heading) => new(P(from), P(to), 800, new Heading(heading), OneWay: false);
        var map = TrafficFactory.MapOf(
            [
                Panel("N", PanelType.Normal), Panel("M", PanelType.Normal), Panel("S", PanelType.Normal),
                Panel("P1", PanelType.Standby), Panel("P2", PanelType.Standby), Panel("P3", PanelType.Standby),
            ],
            [Line("N", "M", 180), Line("M", "S", 180), Line("M", "P1", 90), Line("M", "P2", 270), Line("S", "P3", 90)]);
        var clock = TrafficFactory.Clock();
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(map, events, clock, fleetPlanner: new AlwaysBlockedPlanner());
        await service.ReadyAgvAsync(Agv1, new Pose("M", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "move-1", None);
        await service.MoveAgvAsync(Agv2, P("S"), MoveDeadline.None, "move-2", None);
        return (service, clock, events);
    }

    /// <summary>待ちの輪を見張る時間をいくつも進め、渡された区間は、そのつど走り終える。</summary>
    private static async Task RunAsync(TrafficService service, FakeTimeProvider clock, int delays)
    {
        for (var count = 0; count < delays; count++)
        {
            clock.Advance(new TrafficPlanningOptions().WaitCycleDelay);
            await service.WhenTimersIdleAsync();
            await FinishMotionsAsync(service, Agv1);
            await FinishMotionsAsync(service, Agv2);
        }
    }

    private static async Task FinishMotionsAsync(TrafficService service, AgvSerialNumber agv)
    {
        while ((await service.HandleCommandRequestAsync(agv, 1, None)).OfType<MotionCommand>().LastOrDefault() is { } motion && service.GetAgv(agv).State == AgvState.Moving)
        {
            foreach (var step in motion.Steps)
            {
                await (step switch
                {
                    ForwardCommand forward => service.HandleMoveCompletedAsync(agv, motion.Number, MoveDirection.Forward, forward.To, None),
                    BackwardCommand backward => service.HandleMoveCompletedAsync(agv, motion.Number, MoveDirection.Backward, backward.To, None),
                    RotateCommand rotate => service.HandleRotationCompletedAsync(agv, motion.Number, rotate.Heading, None),
                    _ => throw new InvalidOperationException($"想定していない動作です：{step}"),
                });
            }
        }
    }

    private static int EscapesOf(RecordingPublisher events, AgvSerialNumber agv) => events.Of<AgvEscaped>().Count(escaped => escaped.Agv == agv);

    [Fact]
    public async Task 同じ行き先のあいだに三回逃がしても解けなければやめて一度だけ知らせる()
    {
        var (service, clock, events) = await BlockedPairAsync();
        using var _ = service;

        await RunAsync(service, clock, delays: 40);

        Assert.Equal((3, 3), (EscapesOf(events, Agv1), EscapesOf(events, Agv2)));
        var impossible = Assert.Single(events.Of<EscapeImpossible>());
        Assert.Equal([Agv1, Agv2], impossible.Agvs);
        Assert.Equal([Agv1, Agv2], impossible.GaveUp);
        Assert.Equal(P("S"), service.DestinationOf(Agv1)); // 行き先は捨てず、その場で待つ
    }

    [Fact]
    public async Task 新しい行き先を頼まれたらまた逃がせる()
    {
        var (service, clock, events) = await BlockedPairAsync();
        using var _ = service;
        await RunAsync(service, clock, delays: 40);
        events.Clear();

        await service.MoveAgvAsync(Agv1, P("N"), MoveDeadline.None, "move-1b", None);
        await RunAsync(service, clock, delays: 40);

        Assert.Equal((3, 0), (EscapesOf(events, Agv1), EscapesOf(events, Agv2)));
    }
}
