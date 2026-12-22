using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 待ちの輪を解くために逃がす AGV が、渡した区間をまだ走っているときと、逃がすと戻れないときのテスト（ランダムな現場のテストで見つけた。2026-12-22）。
/// 渡した区間は取り消せないので、逃がす経路は、その区間を終えた姿勢から始める。
/// 通路：N →(180度) M →(180度) S で、M の東（90度）に待機パネル P。
/// </summary>
public class EscapeWhileMovingTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>1回めの計画で AG0001 に決めた動作をさせ、そのあとは、2台が互いを塞いでいて行けないとする。</summary>
    private sealed class BlockedAfterFirstPlanner(AgentAction first) : IPathPlanner
    {
        private bool _planned;

        public PlanningResult Plan(PlanningRequest request)
        {
            var plans = request.Agents.Select(agent => PlanOf(agent, request)).ToArray();
            _planned |= plans.Any(p => p.Status == PlanStatus.Planned);
            return new PlanningResult(plans, new Dictionary<string, IReadOnlyList<string>>());
        }

        private AgentPlan PlanOf(PlanningAgent agent, PlanningRequest request) =>
            agent.Goal is NoGoal ? new AgentPlan(agent.Id, PlanStatus.Stays, [])
            : !_planned ? new AgentPlan(agent.Id, PlanStatus.Planned, [new TimedAction(first, TimeSpan.Zero, TimeSpan.Zero)])
            : new AgentPlan(agent.Id, PlanStatus.Blocked, []) { BlockedBy = [.. request.Agents.Select(a => a.Id).Where(id => id != agent.Id)] };
    }

    /// <summary>AG0001 が渡した区間を走っている間に、2台が互いを塞ぎ、待ちの輪を見張る時間が2回たつまで進める。</summary>
    private static async Task<(TrafficService Service, MotionCommand First)> EscapingAsync(Pose agv1, string destination, AgentAction first, IMapEditor? map = null)
    {
        var clock = TrafficFactory.Clock();
        var service = TrafficFactory.Create(map ?? TrafficFactory.CorridorWithStandby(), new IgnoringPublisher(), clock, fleetPlanner: new BlockedAfterFirstPlanner(first));
        await service.ReadyAgvAsync(Agv1, agv1);
        await service.ReadyAgvAsync(Agv2, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, new PanelId(destination), MoveDeadline.None, "move-1", None);
        var motion = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().Single();
        await service.MoveAgvAsync(Agv2, new PanelId("S"), MoveDeadline.None, "move-2", None);
        for (var count = 0; count < 2; count++)
        {
            clock.Advance(new TrafficPlanningOptions().WaitCycleDelay);
            await service.WhenTimersIdleAsync();
        }

        return (service, motion);
    }

    [Fact]
    public async Task 回転の途中のAGVは回り終えた向きから逃がす()
    {
        // 東（P のほう）を向いていて、南へ回っている途中。今の向きから求めると、回転なしで P へ前進させてしまい、南の S へ進む
        var (service, first) = await EscapingAsync(new Pose("M", 90), "S", new RotateAction("M", 180));
        using var _ = service;

        await service.HandleRotationCompletedAsync(Agv1, first.Number, 180, None);

        var escape = (await service.HandleCommandRequestAsync(Agv1, first.Number, None)).OfType<MotionCommand>().Single();
        Assert.Equal([new RotateCommand(90)], escape.Steps);
    }

    [Fact]
    public async Task 前進の途中のAGVは着くパネルから逃がす()
    {
        var (service, first) = await EscapingAsync(new Pose("S", 0), "N", new MoveAction(AgentDirection.Forward, "S", "M", 800));
        using var _ = service;

        await service.HandleMoveCompletedAsync(Agv1, first.Number, MoveDirection.Forward, new PanelId("M"), None);

        var escape = (await service.HandleCommandRequestAsync(Agv1, first.Number, None)).OfType<MotionCommand>().Single();
        Assert.Equal([new RotateCommand(90)], escape.Steps);
        Assert.Equal(["M", "P"], service.GetAgv(Agv1).ReservedPanels.Select(p => p.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 行き先へ戻れない待機パネルへは逃がさない()
    {
        // 待機パネル P へは、M から一方通行で X へ出て入る。X から戻る道は、AG0001 が走れない特殊消耗品受け渡しパネル Y だけ
        static Panel Normal(string id) => new(new PanelId(id), PanelType.Normal, HasChargingPin: false);
        static Connection Line(string from, string to, int heading, bool oneWay = false) => new(new PanelId(from), new PanelId(to), 800, new Heading(heading), oneWay);
        var map = TrafficFactory.MapOf(
            [
                Normal("N"), Normal("M"), Normal("S"), Normal("X"),
                new Panel(new PanelId("P"), PanelType.Standby, HasChargingPin: false),
                new Panel(new PanelId("Y"), PanelType.SpecialTransfer, HasChargingPin: false) { CarrierLoweringHeading = LoweringHeading.At(new Heading(0)) },
            ],
            [Line("N", "M", 180), Line("M", "S", 180), Line("M", "X", 90, oneWay: true), Line("X", "P", 90), Line("X", "Y", 0, oneWay: true), Line("Y", "N", 270, oneWay: true)]);
        var (service, first) = await EscapingAsync(new Pose("M", 90), "S", new RotateAction("M", 180), map);
        using var _ = service;

        await service.HandleRotationCompletedAsync(Agv1, first.Number, 180, None);

        Assert.Empty(await service.HandleCommandRequestAsync(Agv1, first.Number, None));
        Assert.Equal([new PanelId("M")], service.GetAgv(Agv1).ReservedPanels);
        Assert.Equal(AgvWaiting.Blocked, service.GetAgv(Agv1).Waiting);
    }
}
