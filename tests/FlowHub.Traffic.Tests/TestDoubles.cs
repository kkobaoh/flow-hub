using FlowHub.BuildingBlocks.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 公開されたイベントを残す。タイマーの処理は別のスレッドでも公開するので、ロックで守り、写しを返す。
/// </summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    private readonly Lock _lock = new();
    private readonly List<IIntegrationEvent> _published = [];

    /// <summary>公開されたイベントの、今の時点の写し（公開された順）。</summary>
    public IReadOnlyList<IIntegrationEvent> Published
    {
        get
        {
            lock (_lock)
            {
                return [.. _published];
            }
        }
    }

    /// <summary>ここまでに残したイベントを捨てる（準備のあいだのイベントを、確かめる対象から外す）。</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _published.Clear();
        }
    }

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        lock (_lock)
        {
            _published.Add(integrationEvent);
        }

        return Task.CompletedTask;
    }
}

/// <summary>公開されたイベントを捨てる（イベントを確かめないテスト用）。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>全台の経路の計画の頼みを残す。計画は本物に任せる。</summary>
/// <summary>本物の1台の経路探索に、頼まれた回数を数えるのを足したもの。</summary>
internal sealed class CountingRoutePlanner : IRoutePlanner
{
    private readonly RoutePlanner _inner = new();

    public int Calls { get; private set; }

    public RouteResult Plan(RouteRequest request)
    {
        Calls++;
        return _inner.Plan(request);
    }
}

internal sealed class RecordingPlanner(TimeProvider timeProvider) : IPathPlanner
{
    private readonly PrioritizedPlanner _inner = new(timeProvider);

    public List<PlanningRequest> Requests { get; } = [];

    public PlanningResult Plan(PlanningRequest request)
    {
        Requests.Add(request);
        return _inner.Plan(request);
    }
}

/// <summary>
/// 本物の計画に、頼まれたときだけ寄り道を足す代わり（計画を立て直したときに、寄り道の知らせが公開されるかを確かめるため）。
/// </summary>
internal sealed class DetourOnDemandPlanner(TimeProvider timeProvider) : IPathPlanner
{
    private readonly PrioritizedPlanner _inner = new(timeProvider);

    /// <summary>寄り道させる AGV（待機パネル P へ）。null なら本物の計画のまま。</summary>
    public AgvSerialNumber? DetourFor { get; set; }

    public PlanningResult Plan(PlanningRequest request)
    {
        var result = _inner.Plan(request);
        return DetourFor is not { } agv
            ? result
            : result with { Plans = [.. result.Plans.Select(plan => plan.AgentId == agv.Value ? plan with { Detour = new DetourVia("P", "テストの寄り道") } : plan)] };
    }
}

/// <summary>
/// 輪になる計画を返す代わり。一本道 P1 →(0度) P2 →(0度) P3 で、1台めが P1、2台めが P3 にいるあいだは、
/// 1台めは P1→P2→P3、2台めは P3→P2→P1 へ、それぞれ1つの区間で進む計画にする。
/// どちらかが動いたら（逃がしたあとなど）、本物の計画に任せる。
/// </summary>
internal sealed class CrossingPlanner(AgvSerialNumber first, AgvSerialNumber second) : IPathPlanner
{
    private readonly PrioritizedPlanner _real = new(TimeProvider.System);

    public int Calls { get; private set; }

    public PlanningResult Plan(PlanningRequest request)
    {
        Calls++;
        var crossing = request.Agents.Any(a => a.Id == first.Value && a.Pose.NodeId == "P1")
            && request.Agents.Any(a => a.Id == second.Value && a.Pose.NodeId == "P3");
        if (!crossing)
        {
            return _real.Plan(request);
        }

        var plans = request.Agents.Select(agent => agent.Goal is NoGoal
            ? new AgentPlan(agent.Id, PlanStatus.Stays, [])
            : new AgentPlan(agent.Id, PlanStatus.Planned, agent.Id == first.Value
                ? [Move("P1", "P2"), Move("P2", "P3")]
                : [Move("P3", "P2"), Move("P2", "P1")]))
            .ToArray();
        return new PlanningResult(plans, new Dictionary<string, IReadOnlyList<string>>());
    }

    private static TimedAction Move(string from, string to) =>
        new(new MoveAction(AgentDirection.Forward, from, to, 800), TimeSpan.Zero, TimeSpan.Zero);
}

/// <summary>
/// 走っている途中で「互いを塞いでいて行けない」になる計画の代わり。はじめは、頼まれた1台を P4 → P3 へ走らせる計画にし、
/// その区間を渡したあとは、行き先のある AGV を、すべて互いに塞がれているものとする。
/// </summary>
internal sealed class BlockedWhileRunningPlanner : IPathPlanner
{
    public PlanningResult Plan(PlanningRequest request)
    {
        var running = request.Agents.Any(agent => agent.Committed.Count > 0);
        var going = request.Agents.Where(agent => agent.Goal is not NoGoal || agent.Committed.Count > 0).Select(agent => agent.Id).ToArray();
        var plans = request.Agents.Select(agent => agent.Goal is NoGoal ? new AgentPlan(agent.Id, PlanStatus.Stays, [])
            : running ? new AgentPlan(agent.Id, PlanStatus.Blocked, []) { BlockedBy = [.. going.Where(id => id != agent.Id)] }
            : new AgentPlan(agent.Id, PlanStatus.Planned, [new TimedAction(new MoveAction(AgentDirection.Forward, "P4", "P3", 800), TimeSpan.Zero, TimeSpan.Zero)])).ToArray();
        return new PlanningResult(plans, new Dictionary<string, IReadOnlyList<string>>());
    }
}

/// <summary>
/// 寄り道で解かない計画の代わり。本物の計画が寄り道で解いたら、寄り道のない「互いを塞いでいて行けない」結果に差し替える
/// （寄り道が成り立たないのに逃がせる場面は、本物の計画では作りにくいため）。
/// </summary>
internal sealed class NoDetourPlanner : IPathPlanner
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

/// <summary>
/// 種類を決めないままの登録の保存先の代わり。<see cref="Fails"/> のあいだは、保存せずに失敗する（残せなかったときのテスト用）。
/// </summary>
internal sealed class SwitchableAutoRegistrationStore : IAgvAutoRegistrationStore
{
    /// <summary>保存に失敗させるか。</summary>
    public bool Fails { get; set; }

    /// <summary>保存できた AGV（保存した順）。</summary>
    public List<AgvSerialNumber> Added { get; } = [];

    public Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (Fails)
        {
            return Task.FromException(new IOException("保存できません（テストの偽物）。"));
        }

        Added.Add(id);
        return Task.CompletedTask;
    }
}