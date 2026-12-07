using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;

namespace FlowHub.PathPlanning;

/// <summary>
/// 止まらない計画。AGV に順番を付け、先の AGV から順に、時刻つきで経路を決める。あとの AGV は、先の AGV を避ける。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>動かせない AGV（障害物）と、すでに渡した動作（取り消せない）は、一番先に固定する。</item>
/// <item>まだ計画していない AGV の今いるノードは、先の AGV にとって「ずっと塞がれている」とみなす。そのせいで行けなければ、
/// 塞いでいる AGV の順番を繰り上げて、先に計画してから、もう一度試す。</item>
/// <item>行き先に着いた AGV と、行き先のない AGV は、そのノードに止まり続けるものとする。</item>
/// <item>繰り上げる AGV が、行き先がなく動かせるなら、移動コストが一番近い、空いている待機パネルへどかす（同じ近さなら ID の順）。
/// 空いている待機パネルがなければ、どかさない。</item>
/// <item>計画できなければ、マップの上に経路がないなら「経路がない」、あるなら「塞がれていて行けない」とし、今いるノードに止まり続けるものとする。</item>
/// <item>塞がれていて行けない AGV どうしが、互いを塞いでいたら（輪になっていたら）、輪の中の1台を、移動コストが一番近い、空いている待機パネルに
/// 寄り道させてから行き先へ向かわせる。寄り道させる AGV は、搬送のない移動を先に、必要時刻の遅い順、同じなら ID の順に試し、
/// 計画できた AGV が増えたものを選ぶ。どれも増えなければ、寄り道させない。</item>
/// </list>
/// </remarks>
/// <param name="clock">改善にかける時間を測る時計。省略したら、システムの時計。</param>
public sealed class PrioritizedPlanner(TimeProvider? clock = null) : IPathPlanner
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// 決めた順番で止まらない計画を立て、改善にかけてよい時間があれば、順番を入れ替えて改善する。
    /// </summary>
    /// <remarks>
    /// 改善は、順番の隣り合う2台の入れ替えを、前から決まった順に試し、よくなれば採用して続ける。よくならなくなるか、
    /// 時間の上限が来たら止める。よさは、計画できた AGV の数（多いほど）、必要時刻に対する遅れの合計（少ないほど）、
    /// 到着時刻の合計（少ないほど）の順に比べる。結果の並びは、頼みの並び順のまま。
    /// </remarks>
    public PlanningResult Plan(PlanningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (best, detours) = ResolveMutualBlocks(request);
        if (request.ImprovementBudget <= TimeSpan.Zero || request.Agents.Count < 2)
        {
            return best;
        }

        var started = _clock.GetTimestamp();
        bool TimeIsUp() => _clock.GetElapsedTime(started) >= request.ImprovementBudget;

        var order = request.Agents.ToList();
        var bestScore = Score.Of(best, request.Agents);
        var improved = true;
        while (improved && !TimeIsUp())
        {
            improved = false;
            for (var index = 0; index + 1 < order.Count && !TimeIsUp(); index++)
            {
                if (order[index].Goal is NoGoal && order[index + 1].Goal is NoGoal)
                {
                    continue; // 行き先のない AGV どうしは、入れ替えても変わらない
                }

                if (order[index].KeepOrder || order[index + 1].KeepOrder)
                {
                    continue; // 順番を保つ AGV は、入れ替えない
                }

                var candidateOrder = order.ToList();
                (candidateOrder[index], candidateOrder[index + 1]) = (candidateOrder[index + 1], candidateOrder[index]);
                if (!new Run(new PlanningRequest(request.Map, candidateOrder, request.Obstacles, TimeSpan.Zero, request.Horizon), detours).TryExecute(out var candidate))
                {
                    continue; // この順番では、寄り道が成り立たない
                }

                var score = Score.Of(candidate, request.Agents);
                if (score.CompareTo(bestScore) < 0)
                {
                    (best, bestScore, order, improved) = (candidate, score, candidateOrder, true);
                }
            }
        }

        // 結果の並びは、頼みの並び順にそろえる
        var position = request.Agents.Select((agent, index) => (agent.Id, index)).ToDictionary(x => x.Id, x => x.index);
        return best with { Plans = best.Plans.OrderBy(plan => position[plan.AgentId]).ToArray() };
    }

    /// <summary>
    /// 決めた順番で止まらない計画を立て、互いを塞いで行けない AGV がいたら、1台ずつ待機パネルに寄り道させて解く。
    /// </summary>
    /// <returns>計画と、寄り道させた AGV（選んだ理由つき）。</returns>
    private static (PlanningResult Result, IReadOnlyList<Detour> Detours) ResolveMutualBlocks(PlanningRequest request)
    {
        if (!new Run(request, []).TryExecute(out var best))
        {
            throw new InvalidOperationException("寄り道のない計画が立てられませんでした。");
        }

        var detours = new List<Detour>();
        var improved = true;
        while (improved)
        {
            improved = false;
            var notPlanned = Score.Of(best, request.Agents).NotPlanned;
            foreach (var candidate in DetourCandidates(best, request.Agents))
            {
                Detour[] tried = [.. detours, candidate];
                if (new Run(request, tried).TryExecute(out var result) && Score.Of(result, request.Agents).NotPlanned < notPlanned)
                {
                    (best, improved) = (result, true);
                    detours.Add(candidate);
                    break;
                }
            }
        }

        return (best, detours);
    }

    /// <summary>
    /// 寄り道を試す AGV。塞がれていて行けない AGV のうち、塞いでいる相手をたどると自分に戻る（互いを塞いでいる輪の中の）もの。
    /// 搬送のない移動を先に、必要時刻の遅い順、同じなら ID の順。
    /// </summary>
    private static IEnumerable<Detour> DetourCandidates(PlanningResult result, IReadOnlyList<PlanningAgent> agents)
    {
        var blockedBy = result.Plans.Where(plan => plan.Status == PlanStatus.Blocked).ToDictionary(plan => plan.AgentId, plan => plan.BlockedBy);

        bool InCycle(string start)
        {
            var seen = new HashSet<string>();
            var pending = new Stack<string>(blockedBy[start]);
            while (pending.TryPop(out var current))
            {
                if (current == start)
                {
                    return true;
                }

                if (seen.Add(current) && blockedBy.TryGetValue(current, out var next))
                {
                    foreach (var id in next)
                    {
                        pending.Push(id);
                    }
                }
            }

            return false;
        }

        return agents
            .Where(agent => blockedBy.ContainsKey(agent.Id) && InCycle(agent.Id))
            .OrderBy(agent => agent.Due is DueIn)
            .ThenByDescending(agent => agent.Due is DueIn { Remaining: var remaining } ? remaining : TimeSpan.Zero)
            .ThenBy(agent => agent.Id, StringComparer.Ordinal)
            .Select(agent => new Detour(agent.Id, agent.Due is DueIn
                ? "互いを塞いで行けない AGV のうち、搬送のない移動がないので、搬送の必要時刻の遅い順に選びました"
                : "互いを塞いで行けない AGV のうち、搬送のない移動を先に選びました"));
    }

    /// <summary>寄り道させる AGV と、その AGV を選んだ理由。</summary>
    private sealed record Detour(string AgentId, string Why);

    /// <summary>
    /// 計画のよさ。計画できなかった AGV の数、必要時刻に対する遅れの合計、到着時刻の合計（すべて小さいほどよい）。
    /// </summary>
    private readonly record struct Score(int NotPlanned, long LatenessTicks, long ArrivalTicks) : IComparable<Score>
    {
        public int CompareTo(Score other) =>
            NotPlanned != other.NotPlanned ? NotPlanned.CompareTo(other.NotPlanned)
            : LatenessTicks != other.LatenessTicks ? LatenessTicks.CompareTo(other.LatenessTicks)
            : ArrivalTicks.CompareTo(other.ArrivalTicks);

        public static Score Of(PlanningResult result, IReadOnlyList<PlanningAgent> agents)
        {
            var byId = agents.ToDictionary(agent => agent.Id);
            var notPlanned = 0;
            long lateness = 0;
            long arrivals = 0;
            foreach (var plan in result.Plans)
            {
                var agent = byId[plan.AgentId];
                if (agent.Goal is AgentGoal && plan.Status != PlanStatus.Planned)
                {
                    notPlanned++;
                    continue;
                }

                if (plan.Status != PlanStatus.Planned || plan.Actions.Count == 0)
                {
                    continue;
                }

                var arrival = plan.Actions[^1].End;
                arrivals += arrival.Ticks;
                if (agent.Due is DueIn { Remaining: var due } && arrival > due)
                {
                    lateness += (arrival - due).Ticks;
                }
            }

            return new Score(notPlanned, lateness, arrivals);
        }
    }

    /// <summary>1回の計画。</summary>
    private sealed class Run
    {
        private static readonly PlanningResult Empty = new([], new Dictionary<string, IReadOnlyList<string>>());

        private readonly PlanningRequest _request;
        private readonly MotionGraph _graph;

        /// <summary>入れないノードを取り除いたグラフ（取り除くノードの組ごと）。</summary>
        private readonly Dictionary<string, MotionGraph> _restrictedGraphs = [];
        private readonly Occupancy _occupancy = new();
        private readonly long _horizon;
        private readonly Dictionary<string, AgentState> _agents = [];
        private readonly HashSet<string> _inProgress = [];
        private readonly HashSet<string> _goals;
        private readonly IReadOnlyList<Detour> _detours;

        /// <param name="detours">待機パネルに寄り道させる AGV。</param>
        public Run(PlanningRequest request, IReadOnlyList<Detour> detours)
        {
            _request = request;
            _detours = detours;
            _graph = new MotionGraph(request.Map);
            _horizon = request.Horizon.Ticks;
            _goals = request.Agents.Select(a => a.Goal).OfType<AgentGoal>().Select(goal => goal.NodeId).ToHashSet();
        }

        /// <summary>
        /// 計画を立てる。寄り道させる AGV は、ほかの AGV より先に待機パネルへ動かし、ほかの AGV を計画し終えてから、待機パネルから行き先へ向かわせる。
        /// </summary>
        /// <returns>寄り道が成り立たなければ false（空いている待機パネルへ行けない、待機パネルから行き先へ行けない）。</returns>
        public bool TryExecute(out PlanningResult result)
        {
            result = Empty;
            foreach (var obstacle in _request.Obstacles)
            {
                foreach (var node in obstacle.OccupiedNodes)
                {
                    _occupancy.Reserve(node, new Reservation(obstacle.AgentId, 0, Occupancy.Forever, Provisional: false));
                }
            }

            // すでに渡した動作を、先に固定する。そのあとの今いるノードは、計画するまで仮に「ずっと塞いでいる」とする
            foreach (var agent in _request.Agents)
            {
                var committed = Schedule(agent.Pose, 0, agent.Committed, agent.Motion);
                var (node, since) = ReserveTimeline(agent.Id, agent.Pose.NodeId, 0, committed);
                var end = committed.Count > 0 ? committed[^1].End : 0;
                var pose = committed.Aggregate(agent.Pose, After);
                _agents[agent.Id] = new AgentState(agent, committed, pose, end, since);
                _occupancy.Reserve(node, new Reservation(agent.Id, since, Occupancy.Forever, Provisional: true));
            }

            // 寄り道させる AGV を、先に待機パネルへ動かす。ほかの AGV を計画している間は、待機パネルに止まり続けるものとし、順番の繰り上げの相手にしない
            var aside = new List<(Detour Detour, AgentState State, IReadOnlyList<TimedStep> ToStandby, string Standby)>();
            foreach (var detour in _detours)
            {
                var state = _agents[detour.AgentId];
                _occupancy.RemoveProvisional(detour.AgentId);
                if (state.Agent.Goal is not AgentGoal || NearestFreeStandby(state) is not { } standby)
                {
                    return false;
                }

                var (node, since) = ReserveTimeline(detour.AgentId, state.Pose.NodeId, state.OccupiedSince, standby.Steps);
                _occupancy.Reserve(node, new Reservation(detour.AgentId, since, Occupancy.Forever, Provisional: true));
                _inProgress.Add(detour.AgentId);
                var waiting = state with { Pose = standby.Steps.Aggregate(state.Pose, After), EndTime = standby.Steps[^1].End, OccupiedSince = since };
                _agents[detour.AgentId] = waiting;
                aside.Add((detour, waiting, standby.Steps, standby.Node));
            }

            foreach (var agent in _request.Agents)
            {
                if (_agents[agent.Id].Status is null && !_inProgress.Contains(agent.Id))
                {
                    PlanAgent(_agents[agent.Id]);
                }
            }

            // 寄り道させた AGV を、待機パネルから行き先へ向かわせる
            foreach (var (detour, state, toStandby, standby) in aside)
            {
                _inProgress.Remove(detour.AgentId);
                _occupancy.RemoveProvisional(detour.AgentId);
                if (state.Agent.Goal is not AgentGoal goal || Search(state, goal, ignoreProvisional: false) is not { } onward)
                {
                    return false;
                }

                Settle(state, PlanStatus.Planned, onward);
                state.Planned = [.. toStandby, .. onward];
                state.Detour = new DetourVia(standby, $"{detour.Why}。寄り道する先は、移動コストが一番近い、空いている待機パネル {standby} です。");
            }

            var plans = _request.Agents
                .Select(agent => _agents[agent.Id])
                .Select(state => new AgentPlan(
                    state.Agent.Id,
                    state.Status!.Value,
                    state.Committed.Concat(state.Planned).Select(s => new TimedAction(s.Action, TimeSpan.FromTicks(s.Start), TimeSpan.FromTicks(s.End))).ToArray())
                {
                    BlockedBy = state.Status == PlanStatus.Blocked ? BlockersOf(state) : [],
                    Detour = state.Detour,
                })
                .ToArray();
            result = new PlanningResult(plans, _occupancy.PassingOrder());
            return true;
        }

        /// <summary>
        /// 塞がれていて行けない AGV を塞いでいる AGV（全台を計画し終えてから求める）。ほかの AGV をすべて無視したときの、
        /// 行き先までの一番近い経路の上（行き先を含む）に、止まり続けることになっている AGV（ID の順）。
        /// </summary>
        private string[] BlockersOf(AgentState state)
        {
            if (state.Agent.Goal is not AgentGoal goal
                || SafeIntervalSearch.Search(GraphFor(state), new Occupancy(), ignoreProvisional: false, state.Agent.Motion, state.Pose, state.EndTime, goal, _horizon) is not { } steps)
            {
                return [];
            }

            return steps
                .Select(step => step.Action is MoveAction move ? move.To : null)
                .OfType<string>()
                .SelectMany(_occupancy.StayingOwnersAt)
                .Where(owner => owner != state.Agent.Id)
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        /// <param name="evacuate">通り道を塞いでいるので繰り上げた。行き先がなく動かせるなら、待機パネルへどかす。</param>
        private void PlanAgent(AgentState state, bool evacuate = false)
        {
            var agent = state.Agent;
            _occupancy.RemoveProvisional(agent.Id);
            if (agent.Goal is not AgentGoal goal)
            {
                if (!(evacuate && agent.Movable && TryEvacuate(state)))
                {
                    Settle(state, PlanStatus.Stays, []);
                }

                return;
            }

            var steps = Search(state, goal, ignoreProvisional: false);
            if (steps is null && TryPromoteBlockers(state, goal))
            {
                steps = Search(state, goal, ignoreProvisional: false);
            }

            if (steps is not null)
            {
                Settle(state, PlanStatus.Planned, steps);
                return;
            }

            var graph = GraphFor(state);
            Settle(state, graph.Contains(goal.NodeId) && graph.CanReach(state.Pose, goal) ? PlanStatus.Blocked : PlanStatus.NoRoute, []);
        }

        /// <summary>
        /// まだ計画していない AGV がいなければ行けるなら、その AGV たちの順番を繰り上げて、先に計画する。
        /// 繰り上げる AGV が、今繰り上げている途中の AGV（輪になる）なら、繰り上げない。
        /// </summary>
        private bool TryPromoteBlockers(AgentState state, AgentGoal goal)
        {
            var withoutPending = Search(state, goal, ignoreProvisional: true);
            if (withoutPending is null)
            {
                return false;
            }

            var blockers = withoutPending
                .SelectMany(step => step.Action is MoveAction move ? [move.From, move.To] : Array.Empty<string>())
                .SelectMany(_occupancy.ProvisionalOwnersAt)
                .Where(owner => owner != state.Agent.Id)
                .Distinct()
                .ToArray();
            if (blockers.Length == 0 || blockers.Any(_inProgress.Contains))
            {
                return false;
            }

            // 繰り上げた AGV を計画している間は、この AGV が今いるノードを、仮に塞いでおく
            _inProgress.Add(state.Agent.Id);
            _occupancy.Reserve(state.Pose.NodeId, new Reservation(state.Agent.Id, state.OccupiedSince, Occupancy.Forever, Provisional: true));
            foreach (var blocker in _request.Agents.Select(a => a.Id).Where(blockers.Contains))
            {
                if (_agents[blocker].Status is null)
                {
                    PlanAgent(_agents[blocker], evacuate: true);
                }
            }

            _occupancy.RemoveProvisional(state.Agent.Id);
            _inProgress.Remove(state.Agent.Id);
            return true;
        }

        /// <summary>
        /// 移動コストが一番近い、空いている待機パネルへどかす。空いているとは、どの AGV も使わず、誰の行き先でもないこと。
        /// </summary>
        /// <returns>どかす計画ができたら true。</returns>
        private bool TryEvacuate(AgentState state)
        {
            if (NearestFreeStandby(state) is not { } best)
            {
                return false;
            }

            Settle(state, PlanStatus.Planned, best.Steps);
            return true;
        }

        /// <summary>
        /// 移動コストが一番近い、空いている待機パネルと、そこまでの動作（同じ近さなら ID の順）。今いるノードは選ばない。行けるものがなければ null。
        /// </summary>
        private (string Node, IReadOnlyList<TimedStep> Steps)? NearestFreeStandby(AgentState state)
        {
            var best = _request.Map.Nodes
                .Where(node => node.IsStandby && node.Id != state.Pose.NodeId && !_goals.Contains(node.Id) && _occupancy.IsUnused(node.Id))
                .Select(node => (Node: node.Id, Steps: Search(state, new AgentGoal(node.Id, ArrivalHeading.Any), ignoreProvisional: false)))
                .Where(candidate => candidate.Steps is { Count: > 0 })
                .OrderBy(candidate => candidate.Steps![^1].End)
                .ThenBy(candidate => candidate.Node, StringComparer.Ordinal)
                .FirstOrDefault();
            return best.Steps is { } steps ? (best.Node, steps) : null;
        }

        private IReadOnlyList<TimedStep>? Search(AgentState state, AgentGoal goal, bool ignoreProvisional)
        {
            var graph = GraphFor(state);
            return graph.Contains(goal.NodeId)
                ? SafeIntervalSearch.Search(graph, _occupancy, ignoreProvisional, state.Agent.Motion, state.Pose, state.EndTime, goal, _horizon)
                : null;
        }

        /// <summary>その AGV が使えるグラフ。入れないノードを取り除く（今いるノードは残すので、そこからは出られる）。</summary>
        private MotionGraph GraphFor(AgentState state)
        {
            var removed = state.Agent.ForbiddenNodes.Where(node => node != state.Pose.NodeId).Order(StringComparer.Ordinal).ToArray();
            if (removed.Length == 0)
            {
                return _graph;
            }

            var key = string.Join('\n', removed);
            if (!_restrictedGraphs.TryGetValue(key, out var graph))
            {
                graph = new MotionGraph(_request.Map.Without(removed));
                _restrictedGraphs[key] = graph;
            }

            return graph;
        }

        /// <summary>計画を決めて、使うノードの時間帯を予約する。最後のノードには止まり続ける。</summary>
        private void Settle(AgentState state, PlanStatus status, IReadOnlyList<TimedStep> steps)
        {
            var (node, since) = ReserveTimeline(state.Agent.Id, state.Pose.NodeId, state.OccupiedSince, steps);
            _occupancy.Reserve(node, new Reservation(state.Agent.Id, since, Occupancy.Forever, Provisional: false));
            state.Status = status;
            state.Planned = steps;
        }

        /// <summary>
        /// 動作の並びが使うノードの時間帯を予約する。動いている間は、出発したノードと着くノードの両方を使う。
        /// </summary>
        /// <returns>最後にいるノードと、そこを使い始めた時刻。</returns>
        private (string Node, long Since) ReserveTimeline(string owner, string startNode, long since, IReadOnlyList<TimedStep> steps)
        {
            var node = startNode;
            foreach (var step in steps)
            {
                if (step.Action is MoveAction move)
                {
                    _occupancy.Reserve(node, new Reservation(owner, since, step.End, Provisional: false));
                    node = move.To;
                    since = step.Start;
                }
            }

            return (node, since);
        }

        /// <summary>すでに渡した動作に、時刻を付ける（すぐに続けて行うものとする）。</summary>
        private static List<TimedStep> Schedule(AgentPose start, long startTime, IReadOnlyList<AgentAction> actions, AgentMotion motion)
        {
            var steps = new List<TimedStep>();
            var pose = start;
            var time = startTime;
            foreach (var action in actions)
            {
                if (action is MoveAction move && move.From != pose.NodeId || action is RotateAction rotate && rotate.NodeId != pose.NodeId)
                {
                    throw new ArgumentException($"すでに渡した動作が、AGV の位置（{pose.NodeId}）からつながっていません。", nameof(actions));
                }

                var end = time + MotionGraph.DurationTicks(action, pose.Heading, motion);
                steps.Add(new TimedStep(action, time, end));
                pose = After(pose, new TimedStep(action, time, end));
                time = end;
            }

            return steps;
        }

        private static AgentPose After(AgentPose pose, TimedStep step) => step.Action switch
        {
            MoveAction move => new AgentPose(move.To, pose.Heading),
            RotateAction rotate => new AgentPose(rotate.NodeId, rotate.ToHeading),
            _ => pose,
        };
    }

    /// <summary>計画の途中の、AGV ごとの様子。</summary>
    /// <param name="Pose">すでに渡した動作を終えたあとの姿勢。</param>
    /// <param name="EndTime">すでに渡した動作を終える時刻。</param>
    /// <param name="OccupiedSince">今いる（渡した動作を終えたあとの）ノードを使い始めた時刻。</param>
    private sealed record AgentState(PlanningAgent Agent, IReadOnlyList<TimedStep> Committed, AgentPose Pose, long EndTime, long OccupiedSince)
    {
        public PlanStatus? Status { get; set; }

        public IReadOnlyList<TimedStep> Planned { get; set; } = [];

        public PlanDetour Detour { get; set; } = new NoDetour();
    }
}
