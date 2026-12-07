using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// デッドロックの保険：待ちの輪を見張り、続いたら知らせて計画を立て直し、それでも解けなければ1台を待機パネルへ逃がすことのテスト。
/// </summary>
/// <remarks>
/// 全台の計画が正しければ輪はできないので、計画の部品を「輪になる計画を返す」代わりに差し替える。
/// 一本道 P1 →(0度) P2 →(0度) P3 で、P2 の南（90度）に待機パネル S がある。
/// AG0001 は P1 から P3 へ、AG0002 は P3 から P1 へ向かい、それぞれ相手が予約している今いるパネルを待つ。
/// </remarks>
public class WaitCycleWatchTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly MotionProfile Motion = new(500, 250, 90);
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private static PanelId P(string id) => new(id);

    /// <summary>時刻を手で進められ、タイマーも、進めた時刻に合わせて動く。</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];

        public DateTimeOffset Now { get; private set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            Now += by;
            foreach (var timer in _timers.ToArray())
            {
                timer.FireIfDue();
            }
        }

        private sealed class ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state) : ITimer
        {
            private DateTimeOffset? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
                return true;
            }

            public void FireIfDue()
            {
                if (_due is { } due && clock.Now >= due)
                {
                    _due = null;
                    callback(state);
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 輪になる計画を返す代わり。AG0001 が P1、AG0002 が P3 にいるあいだは、AG0001 は P1→P2→P3、AG0002 は P3→P2→P1 へ、
    /// それぞれ1つの区間で進む計画にする。どちらかが動いたら（逃がしたあとなど）、本物の計画に任せる。
    /// </summary>
    private sealed class CrossingPlanner : IPathPlanner
    {
        private readonly PrioritizedPlanner _real = new(TimeProvider.System);

        public int Calls { get; private set; }

        public PlanningResult Plan(PlanningRequest request)
        {
            Calls++;
            var crossing = request.Agents.Any(a => a.Id == Agv1.Value && a.Pose.NodeId == "P1")
                && request.Agents.Any(a => a.Id == Agv2.Value && a.Pose.NodeId == "P3");
            if (!crossing)
            {
                return _real.Plan(request);
            }

            var plans = request.Agents.Select(agent => agent.Goal is NoGoal
                ? new AgentPlan(agent.Id, PlanStatus.Stays, [])
                : new AgentPlan(agent.Id, PlanStatus.Planned, agent.Id == Agv1.Value
                    ? [Move("P1", "P2"), Move("P2", "P3")]
                    : [Move("P3", "P2"), Move("P2", "P1")]))
                .ToArray();
            return new PlanningResult(plans, new Dictionary<string, IReadOnlyList<string>>());
        }

        private static TimedAction Move(string from, string to) =>
            new(new MoveAction(AgentDirection.Forward, from, to, 800), TimeSpan.Zero, TimeSpan.Zero);
    }

    private static IMapEditor Line()
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            [
                new Panel(P("P1"), PanelType.Normal, false),
                new Panel(P("P2"), PanelType.Normal, false),
                new Panel(P("P3"), PanelType.Normal, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("P1"), P("P2"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("P3"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("S"), 800, new Heading(90), OneWay: false),
            ]).Snapshot!);
        return store;
    }

    private static async Task ReadyAsync(TrafficService service, AgvSerialNumber agv, Pose pose)
    {
        service.RegisterAgv(agv, Motion);
        await service.ResetPositionAsync(agv, pose, None);
        await service.HandleCommandRequestAsync(agv, -1, None);
        await service.HandlePositionResetCompletedAsync(agv, 1, None);
    }

    /// <summary>AG0001（搬送中、必要時刻あり）と AG0002（搬送なし）が、互いに相手の今いるパネルを待っている。</summary>
    private static async Task<(TrafficService Service, ManualTimeProvider Clock, RecordingPublisher Events, CrossingPlanner Planner)> CrossingAsync()
    {
        var clock = new ManualTimeProvider();
        var events = new RecordingPublisher();
        var planner = new CrossingPlanner();
        var service = TrafficFactory.Create(Line(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: planner);
        await ReadyAsync(service, Agv1, new Pose("P1", 0));
        await ReadyAsync(service, Agv2, new Pose("P3", 180));
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None);
        events.Published.Clear();
        return (service, clock, events, planner);
    }

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv, long lastReceived) =>
        (await service.HandleCommandRequestAsync(agv, lastReceived, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 待ちの輪が決まった時間続いたら知らせて計画を立て直す()
    {
        var (_, clock, events, planner) = await CrossingAsync();
        var callsBefore = planner.Calls;

        clock.Advance(Delay - TimeSpan.FromSeconds(1));
        Assert.Empty(events.Published.OfType<WaitCycleDetected>());

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<WaitCycleDetected>()).Agvs);
        Assert.True(planner.Calls > callsBefore);
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    [Fact]
    public async Task 立て直しても解けなければ急がないAGVを一番近い空きの待機パネルへ逃がす()
    {
        var (service, clock, events, _) = await CrossingAsync();

        clock.Advance(Delay);
        clock.Advance(Delay);

        var escaped = Assert.Single(events.Published.OfType<AgvEscaped>());
        Assert.Equal((Agv2, P("S")), (escaped.Agv, escaped.Standby));
        Assert.Contains("搬送のない", escaped.Reason, StringComparison.Ordinal);
        Assert.NotNull(await MotionOf(service, Agv2, 1)); // 通る順番を待たずに、逃がす区間を渡す
    }

    [Fact]
    public async Task 逃がしたAGVは待機パネルに着いたらもとの行き先へ向かう計画に戻す()
    {
        var (service, clock, _, _) = await CrossingAsync();
        clock.Advance(Delay);
        clock.Advance(Delay);

        // AG0002 は P3 から P2 へ前進し、南へ回って S へ前進する
        long last = 1;
        while (service.GetAgv(Agv2).Position != AgvPosition.At(new PanelId("S"), new Heading(90)))
        {
            var motion = await MotionOf(service, Agv2, last);
            Assert.NotNull(motion);
            last = motion.Number;
            foreach (var step in motion.Steps)
            {
                switch (step)
                {
                    case ForwardCommand forward:
                        await service.HandleMoveCompletedAsync(Agv2, motion.Number, MoveDirection.Forward, forward.To, None);
                        break;
                    case RotateCommand rotate:
                        await service.HandleRotationCompletedAsync(Agv2, motion.Number, rotate.Heading, None);
                        break;
                    default:
                        throw new InvalidOperationException($"想定していない動作です：{step}");
                }
            }
        }

        Assert.Equal(P("P1"), service.DestinationOf(Agv2));
        Assert.NotNull(await MotionOf(service, Agv1, 1)); // 輪が解けて、AG0001 も進める
    }

    [Fact]
    public async Task 運転状態が停止のあいだは逃がさずスタートのあとに試し直す()
    {
        var (service, clock, events, _) = await CrossingAsync();
        service.SetEvacuationEnabled(false); // 運転状態を停止にした（システムの判断で動かさない）

        clock.Advance(Delay);
        clock.Advance(Delay);
        Assert.Single(events.Published.OfType<WaitCycleDetected>()); // 知らせと立て直しは行う
        Assert.Empty(events.Published.OfType<AgvEscaped>());
        Assert.Empty(events.Published.OfType<EscapeImpossible>());

        service.SetEvacuationEnabled(true); // スタート
        clock.Advance(Delay);

        Assert.Equal(Agv2, Assert.Single(events.Published.OfType<AgvEscaped>()).Agv);
    }

    [Fact]
    public async Task 輪が解けたら見張りをやめる()
    {
        var (service, clock, events, _) = await CrossingAsync();

        await service.StopAgvAsync(Agv2, "cancel", None); // AG0002 の行き先をなくす（待たなくなる）
        clock.Advance(Delay);

        Assert.Empty(events.Published.OfType<WaitCycleDetected>());
    }

    [Fact]
    public async Task どのAGVも逃がせなければ最初の1回だけ知らせて試し直す()
    {
        var (service, clock, events, _) = await CrossingAsync();
        await ReadyAsync(service, new AgvSerialNumber("AG0003"), new Pose("S", 90)); // 待機パネルがふさがっている

        clock.Advance(Delay);
        clock.Advance(Delay);
        clock.Advance(Delay);

        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<EscapeImpossible>()).Agvs);
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    /// <summary>
    /// 寄り道で解かない計画の代わり。本物の計画が寄り道で解いたら、寄り道のない「互いを塞いでいて行けない」結果に差し替える
    /// （寄り道が成り立たないのに逃がせる場面は、本物の計画では作りにくいため）。
    /// </summary>
    private sealed class NoDetourPlanner : IPathPlanner
    {
        private readonly PrioritizedPlanner _real = new(TimeProvider.System);

        public PlanningResult Plan(PlanningRequest request)
        {
            var result = _real.Plan(request);
            if (!result.Plans.Any(plan => plan.Detour is DetourVia))
            {
                return result;
            }

            var ids = request.Agents.Select(agent => agent.Id).ToArray();
            var plans = request.Agents.Select(agent => new AgentPlan(agent.Id, PlanStatus.Blocked, []) { BlockedBy = [.. ids.Where(id => id != agent.Id)] }).ToArray();
            return new PlanningResult(plans, request.Agents.ToDictionary(agent => agent.Pose.NodeId, agent => (IReadOnlyList<string>)[agent.Id]));
        }
    }

    /// <summary>交差点 M の北に受け渡しパネル D1、南に受け渡しパネル ST、東に待機パネル S。</summary>
    private static IMapEditor Cross()
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            [
                new Panel(P("M"), PanelType.Normal, false),
                new Panel(P("D1"), PanelType.Transfer, false),
                new Panel(P("ST"), PanelType.Transfer, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("M"), P("D1"), 800, new Heading(0), OneWay: false),
                new Connection(P("M"), P("ST"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(90), OneWay: false),
            ]).Snapshot!);
        return store;
    }

    [Fact]
    public async Task 互いに相手のいる行き止まりを行き先にした2台は寄り道で解き待ちの輪にしない()
    {
        var clock = new ManualTimeProvider();
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(Cross(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay });
        await ReadyAsync(service, Agv1, new Pose("D1", 0));
        await ReadyAsync(service, Agv2, new Pose("ST", 180));
        service.SetHasTransport(Agv1, true);
        service.SetHasTransport(Agv2, true);

        await service.MoveAgvAsync(Agv1, P("ST"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("D1"), MoveDeadline.At(Start.AddMinutes(60)), "transport-2", None);
        await service.MapPublishedAsync(None); // 立て直しても、同じ寄り道は知らせ直さない
        clock.Advance(Delay);
        clock.Advance(Delay);

        var detoured = Assert.Single(events.Published.OfType<AgvDetoured>());
        Assert.Equal((Agv2, P("S")), (detoured.Agv, detoured.Standby)); // 必要時刻が遅いほう
        Assert.Contains("必要時刻", detoured.Reason, StringComparison.Ordinal);
        Assert.Equal([P("ST"), P("M"), P("S"), P("M"), P("D1")], service.GetAgv(Agv2).RoutePanels); // 経路が待機パネルを通る（同じ区間を2回並べない）
        Assert.IsType<NotWaiting>(service.GetAgv(Agv2).Waiting);
        Assert.Empty(events.Published.OfType<WaitCycleDetected>());
        Assert.Empty(events.Published.OfType<AgvEscaped>());
    }

    [Fact]
    public async Task 互いに相手のいる行き止まりを行き先にして計画が立たない2台も待ちの輪として逃がす()
    {
        var clock = new ManualTimeProvider();
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(Cross(), events, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: new NoDetourPlanner());
        await ReadyAsync(service, Agv1, new Pose("D1", 0));
        await ReadyAsync(service, Agv2, new Pose("ST", 180));
        service.SetHasTransport(Agv1, true);
        service.SetHasTransport(Agv2, true);

        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv1, P("ST"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None));
        Assert.Equal(MoveResult.Waiting, await service.MoveAgvAsync(Agv2, P("D1"), MoveDeadline.At(Start.AddMinutes(60)), "transport-2", None));
        clock.Advance(Delay);
        Assert.Equal([Agv1, Agv2], Assert.Single(events.Published.OfType<WaitCycleDetected>()).Agvs);
        clock.Advance(Delay);

        var escaped = Assert.Single(events.Published.OfType<AgvEscaped>());
        Assert.Equal((Agv2, P("S")), (escaped.Agv, escaped.Standby)); // 必要時刻が遅いほう
        Assert.Contains("必要時刻", escaped.Reason, StringComparison.Ordinal);
    }
}
