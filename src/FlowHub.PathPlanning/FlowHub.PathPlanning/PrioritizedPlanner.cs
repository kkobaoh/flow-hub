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
/// <item>それでも行けない AGV が、ほかの行けない AGV を塞いでいたら、待機パネルへ退かせる。計画できた AGV が増えるときだけで、
/// 行けるようになった AGV を塞いでいたものだけを退かせる。退いたあとに行き先へ行ければ向かわせ、行けなければ待機パネルで待たせる。</item>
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
    /// 到着時刻の合計（少ないほど）の順に比べる（<see cref="PlanScore"/>）。結果の並びは、頼みの並び順のまま。
    /// </remarks>
    public PlanningResult Plan(PlanningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var planningStarted = _clock.GetTimestamp();
        var graphs = new MotionGraphs(request.Map);
        var (best, detours, trials) = ResolveMutualBlocks(request, graphs, () => _clock.GetElapsedTime(planningStarted) >= request.DetourBudget);
        (best, detours) = LetBlockersYield(request, graphs, (best, detours));
        if (request.ImprovementBudget <= TimeSpan.Zero || request.Agents.Count < 2)
        {
            return best with { DetourTrials = trials };
        }

        var started = _clock.GetTimestamp();
        bool TimeIsUp() => _clock.GetElapsedTime(started) >= request.ImprovementBudget;

        var order = request.Agents.ToList();
        var bestScore = PlanScore.Of(best, request.Agents);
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
                if (!new Run(new PlanningRequest(request.Map, candidateOrder, request.Obstacles, TimeSpan.Zero, request.Horizon), graphs, detours, notPlannedLimit: bestScore.NotPlanned + 1).TryExecute(out var candidate))
                {
                    continue; // この順番では、寄り道が成り立たないか、行けない AGV が増える
                }

                var score = PlanScore.Of(candidate, request.Agents);
                if (score.CompareTo(bestScore) < 0)
                {
                    (best, bestScore, order, improved) = (candidate, score, candidateOrder, true);
                }
            }
        }

        // 結果の並びは、頼みの並び順にそろえる
        var position = request.Agents.Index().ToDictionary(x => x.Item.Id, x => x.Index);
        return best with { Plans = best.Plans.OrderBy(plan => position[plan.AgentId]).ToArray(), DetourTrials = trials };
    }

    /// <summary>
    /// 決めた順番で止まらない計画を立て、互いを塞いで行けない AGV がいたら、1台ずつ待機パネルに寄り道させて解く。
    /// </summary>
    /// <param name="detourTimeIsUp">寄り道の候補を試してよい時間が過ぎたか。過ぎたら、候補を1つ試し終えたところでやめる。</param>
    /// <returns>計画と、寄り道させた AGV（選んだ理由つき）と、候補を試し切ったか。</returns>
    private static (PlanningResult Result, IReadOnlyList<Detour> Detours, DetourTrials Trials) ResolveMutualBlocks(PlanningRequest request, MotionGraphs graphs, Func<bool> detourTimeIsUp)
    {
        if (!new Run(request, graphs, [], notPlannedLimit: int.MaxValue).TryExecute(out var best))
        {
            throw new InvalidOperationException("寄り道のない計画が立てられませんでした。");
        }

        var detours = new List<Detour>();
        var first = request.FirstDetourCandidate;
        var improved = true;
        while (improved)
        {
            improved = false;
            var notPlanned = PlanScore.Of(best, request.Agents).NotPlanned;
            Detour[] candidates = [.. MutualBlocks.DetourCandidates(best, request.Agents)];
            for (var index = 0; index < candidates.Length; index++)
            {
                if ((index > 0 || detours.Count > 0) && detourTimeIsUp())
                {
                    return (best, detours, DetourTrials.CutOff((first + index) % candidates.Length));
                }

                var candidate = candidates[(first + index) % candidates.Length];
                Detour[] tried = [.. detours, candidate];
                if (new Run(request, graphs, tried, notPlanned).TryExecute(out var result))
                {
                    (best, improved) = (result, true);
                    detours.Add(candidate);
                    first = 0; // 候補が変わったので、はじめから試す
                    break;
                }
            }
        }

        return (best, detours, DetourTrials.Completed);
    }

    /// <summary>
    /// 行き先へ行けないまま、ほかの行けない AGV を塞いでいる AGV を、待機パネルへ退かせる。まず塞いでいるものをすべて退かせてみて、
    /// 計画できた AGV が増えたら、行けるようになった AGV を塞いでいたものだけに絞る（絞っても増えたままなら、そちらを使う）。
    /// </summary>
    private static (PlanningResult Result, IReadOnlyList<Detour> Detours) LetBlockersYield(PlanningRequest request, MotionGraphs graphs, (PlanningResult Result, IReadOnlyList<Detour> Detours) before)
    {
        var notPlanned = PlanScore.Of(before.Result, request.Agents).NotPlanned;
        (PlanningResult Result, IReadOnlyList<Detour> Detours)? Try(Func<string, bool> freed)
        {
            var yields = MutualBlocks.YieldCandidates(before.Result, request.Agents, freed);
            IReadOnlyList<Detour> detours = [.. before.Detours, .. yields];
            return yields.Count > 0 && new Run(request, graphs, detours, notPlanned).TryExecute(out var result)
                ? (result, detours)
                : null;
        }

        if (Try(_ => true) is not { } all)
        {
            return before;
        }

        var planned = all.Result.Plans.Where(plan => plan.Status == PlanStatus.Planned).Select(plan => plan.AgentId).ToHashSet();
        return Try(planned.Contains) ?? all;
    }

    /// <summary>
    /// 1回の計画。段階は、障害物を固定する → すでに渡した動作を固定する → 寄り道させる AGV を待機パネルへ動かす →
    /// 順番に計画する（塞いでいる AGV は繰り上げる）→ 寄り道させた AGV を行き先へ向かわせる → 結果にまとめる。
    /// </summary>
    private sealed class Run
    {
        private static readonly PlanningResult Empty = new([], new Dictionary<string, IReadOnlyList<string>>());

        private readonly PlanningRequest _request;
        private readonly MotionGraphs _graphs;
        private readonly Occupancy _occupancy = new();
        private readonly long _horizon;
        private readonly Dictionary<string, AgentState> _agents = [];
        private readonly HashSet<string> _inProgress = [];
        private readonly HashSet<string> _goals;
        private readonly IReadOnlyList<Detour> _detours;
        private readonly int _notPlannedLimit;

        /// <summary>計画し終えた AGV のうち、行き先があるのに行けないものの数（<see cref="PlanScore.NotPlanned"/> と同じ数え方）。</summary>
        private int _notPlanned;

        /// <param name="detours">待機パネルに寄り道させる AGV。</param>
        /// <param name="graphs">マップから作ったグラフ（同じ頼みの、ほかの回の計画と共有する）。</param>
        /// <param name="notPlannedLimit">
        /// 行けない AGV がこの数に達したら、残りを計画せずにやめる（今の計画よりよくならないとわかった試しに、時間を使わないため）。
        /// </param>
        public Run(PlanningRequest request, MotionGraphs graphs, IReadOnlyList<Detour> detours, int notPlannedLimit)
        {
            _notPlannedLimit = notPlannedLimit;
            _request = request;
            _detours = detours;
            _graphs = graphs;
            _horizon = request.Horizon.Ticks;
            _goals = request.Agents.Select(a => a.Goal).OfType<AgentGoal>().Select(goal => goal.NodeId).ToHashSet();
        }

        /// <summary>
        /// 計画を立てる。寄り道させる AGV は、ほかの AGV より先に待機パネルへ動かし、ほかの AGV を計画し終えてから、待機パネルから行き先へ向かわせる。
        /// </summary>
        /// <returns>
        /// 寄り道が成り立たないか（空いている待機パネルへ行けない、待機パネルから行き先へ行けない）、行けない AGV が決めた数に達したら false。
        /// </returns>
        public bool TryExecute(out PlanningResult result)
        {
            result = Empty;
            ReserveObstacles();
            FixCommitted();
            if (!TrySendAside(out var aside))
            {
                return false;
            }

            PlanInOrder();
            if (GivesUp || !TrySendOnward(aside) || GivesUp)
            {
                return false;
            }

            result = Collect();
            return true;
        }

        /// <summary>行けない AGV が、やめると決めた数に達したか。</summary>
        private bool GivesUp => _notPlanned >= _notPlannedLimit;

        /// <summary>動かせない AGV（障害物）が塞いでいるノードを、ずっと使うものとして予約する。</summary>
        private void ReserveObstacles()
        {
            foreach (var obstacle in _request.Obstacles)
            {
                foreach (var node in obstacle.OccupiedNodes)
                {
                    _occupancy.Reserve(node, new Reservation(obstacle.AgentId, 0, Occupancy.Forever, Provisional: false));
                }
            }
        }

        /// <summary>すでに渡した動作を、先に固定する。そのあとの今いるノードは、計画するまで仮に「ずっと塞いでいる」とする。</summary>
        private void FixCommitted()
        {
            foreach (var agent in _request.Agents)
            {
                var committed = Timeline.Schedule(agent.Pose, 0, agent.Committed, agent.Motion);
                var (node, since) = _occupancy.ReserveTimeline(agent.Id, agent.Pose.NodeId, 0, committed);
                var end = committed.Count > 0 ? committed[^1].End : 0;
                var pose = committed.Aggregate(agent.Pose, Timeline.After);
                _agents[agent.Id] = new AgentState(agent, committed, pose, end, since);
                _occupancy.Reserve(node, new Reservation(agent.Id, since, Occupancy.Forever, Provisional: true));
            }
        }

        /// <summary>
        /// 寄り道させる AGV を、先に待機パネルへ動かす。ほかの AGV を計画している間は、待機パネルに止まり続けるものとし、順番の繰り上げの相手にしない。
        /// </summary>
        /// <returns>行き先がないか、空いている待機パネルへ行けない AGV（退くだけでよいものを除く）があれば false。</returns>
        private bool TrySendAside(out List<SentAside> aside)
        {
            aside = [];
            foreach (var detour in _detours.Where(detour => !detour.Yields))
            {
                if (SendAside(detour) is not { } sent)
                {
                    return false;
                }

                aside.Add(sent);
            }

            // 退かせる AGV は、ほかの退かせる AGV が先に退かないと出られないことがあるので、だれも退けなくなるまで繰り返す。
            // 退けなかった AGV は、ほかの AGV と同じく、今いるところから順番に計画する
            var waiting = _detours.Where(detour => detour.Yields).ToList();
            var progressed = true;
            while (progressed)
            {
                progressed = false;
                foreach (var detour in waiting.ToArray())
                {
                    if (SendAside(detour) is { } sent)
                    {
                        aside.Add(sent);
                        waiting.Remove(detour);
                        progressed = true;
                    }
                }
            }

            return true;
        }

        /// <summary>1台を、空いている一番近い待機パネルへ動かす。</summary>
        /// <returns>動かした様子。行き先がないか、空いている待機パネルへ行けなければ null（今いるところを仮に塞いだまま、変えない）。</returns>
        private SentAside? SendAside(Detour detour)
        {
            var state = _agents[detour.AgentId];
            _occupancy.RemoveProvisional(detour.AgentId);
            if (state.Agent.Goal is not AgentGoal goal || NearestFreeStandby(state, detour.Yields ? goal : null) is not { } standby)
            {
                _occupancy.Reserve(state.Pose.NodeId, new Reservation(detour.AgentId, state.OccupiedSince, Occupancy.Forever, Provisional: true));
                return null;
            }

            var (node, since) = _occupancy.ReserveTimeline(detour.AgentId, state.Pose.NodeId, state.OccupiedSince, standby.Steps);
            _occupancy.Reserve(node, new Reservation(detour.AgentId, since, Occupancy.Forever, Provisional: true));
            _inProgress.Add(detour.AgentId);
            var parked = state with { Pose = standby.Steps.Aggregate(state.Pose, Timeline.After), EndTime = standby.Steps[^1].End, OccupiedSince = since };
            _agents[detour.AgentId] = parked;
            return new SentAside(detour, parked, standby.Steps, standby.Node);
        }

        /// <summary>寄り道させる AGV のほかを、頼みの並び順に計画する（繰り上げで計画済みの AGV は飛ばす）。</summary>
        private void PlanInOrder()
        {
            foreach (var agent in _request.Agents)
            {
                if (GivesUp)
                {
                    return;
                }

                if (!_agents[agent.Id].IsSettled && !_inProgress.Contains(agent.Id))
                {
                    PlanAgent(_agents[agent.Id]);
                }
            }
        }

        /// <summary>寄り道させた AGV を、待機パネルから行き先へ向かわせる。</summary>
        /// <returns>待機パネルから行き先へ行けない AGV（退くだけでよいものを除く。そこで待たせる）があれば false。</returns>
        private bool TrySendOnward(IReadOnlyList<SentAside> aside)
        {
            foreach (var (detour, state, toStandby, standby) in aside)
            {
                _inProgress.Remove(detour.AgentId);
                _occupancy.RemoveProvisional(detour.AgentId);
                var onward = state.Agent.Goal is AgentGoal goal ? Search(state, goal, ignoreProvisional: false) : null;
                if (onward is null && !detour.Yields)
                {
                    return false;
                }

                Settle(state, onward is null ? PlanStatus.Blocked : PlanStatus.Planned, onward ?? []);
                state.Planned = [.. toStandby, .. onward ?? []];
                state.Detour = new DetourVia(standby, $"{detour.Why}。{(onward is null ? "退く先" : "寄り道する先")}は、移動コストが一番近い、空いている待機パネル {standby} です。");
            }

            return true;
        }

        /// <summary>AGV ごとの計画（頼みの並び順）と、ノードごとの通る順番にまとめる。</summary>
        private PlanningResult Collect()
        {
            var plans = _request.Agents
                .Select(agent => _agents[agent.Id])
                .Select(state => new AgentPlan(
                    state.Agent.Id,
                    state.Status,
                    state.Committed.Concat(state.Planned).Select(s => new TimedAction(s.Action, TimeSpan.FromTicks(s.Start), TimeSpan.FromTicks(s.End))).ToArray())
                {
                    BlockedBy = state.Status == PlanStatus.Blocked ? BlockersOf(state) : [],
                    Detour = state.Detour,
                })
                .ToArray();
            return new PlanningResult(plans, _occupancy.PassingOrder());
        }

        /// <summary>
        /// 塞がれていて行けない AGV を塞いでいる AGV（全台を計画し終えてから求める）。ほかの AGV をすべて無視したときの、
        /// 行き先までの一番近い経路の上（行き先を含む）に、止まり続けることになっている AGV（ID の順）。
        /// </summary>
        private string[] BlockersOf(AgentState state)
        {
            if (state.Agent.Goal is not AgentGoal goal
                || SearchIgnoringOthers(state, goal) is not { } steps)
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
                if (!_agents[blocker].IsSettled)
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
        /// <param name="onwardGoal">
        /// 渡せば、ほかの AGV がいなくても、そこからこの行き先へ出られない待機パネルは選ばない（退いたら二度と着けなくなるため）。
        /// 今いるところからも行けないなら、どこへ退いても変わらないので、確かめない。
        /// </param>
        private (string Node, IReadOnlyList<TimedStep> Steps)? NearestFreeStandby(AgentState state, AgentGoal? onwardGoal = null)
        {
            var mustLeadOn = onwardGoal is not null && SearchIgnoringOthers(state, onwardGoal) is not null;
            var free = _request.Map.Nodes
                .Where(node => node.IsStandby && node.Id != state.Pose.NodeId && !_goals.Contains(node.Id) && _occupancy.IsUnused(node.Id))
                .Select(node => node.Id)
                .ToHashSet();

            // 近い順に1つずつ見つける。一番近いもの（同じ時刻に着くものがあれば、ID の一番早いもの）が決まったら、その先は探さない
            (string Node, long Arrival, IReadOnlyList<TimedStep> Steps)? best = null;
            foreach (var candidate in SafeIntervalSearch.Nearest(GraphFor(state), _occupancy, state.Agent.Motion, state.Pose, state.EndTime, free, _horizon))
            {
                if (best is { } found && (candidate.Arrival > found.Arrival || string.CompareOrdinal(candidate.Node, found.Node) > 0))
                {
                    if (candidate.Arrival > found.Arrival)
                    {
                        break;
                    }

                    continue;
                }

                if (!mustLeadOn
                    || SearchIgnoringOthers(state with { Pose = candidate.Steps.Aggregate(state.Pose, Timeline.After), EndTime = candidate.Arrival }, onwardGoal!) is not null)
                {
                    best = candidate;
                }
            }

            return best is { } nearest ? (nearest.Node, nearest.Steps) : null;
        }

        /// <summary>ほかの AGV がいないとしたときの、行き先までの動作。マップの作りと向きのせいで行けなければ null。</summary>
        private IReadOnlyList<TimedStep>? SearchIgnoringOthers(AgentState state, AgentGoal goal) =>
            SafeIntervalSearch.Search(GraphFor(state), new Occupancy(), ignoreProvisional: false, state.Agent.Motion, state.Pose, state.EndTime, goal, _horizon);

        private IReadOnlyList<TimedStep>? Search(AgentState state, AgentGoal goal, bool ignoreProvisional)
        {
            var graph = GraphFor(state);
            return graph.Contains(goal.NodeId)
                ? SafeIntervalSearch.Search(graph, _occupancy, ignoreProvisional, state.Agent.Motion, state.Pose, state.EndTime, goal, _horizon)
                : null;
        }

        /// <summary>その AGV が使えるグラフ。入れないノードを取り除く（今いるノードは残すので、そこからは出られる）。</summary>
        private MotionGraph GraphFor(AgentState state) =>
            _graphs.Without(state.Agent.ForbiddenNodes.Where(node => node != state.Pose.NodeId));

        /// <summary>計画を決めて、使うノードの時間帯を予約する。最後のノードには止まり続ける。</summary>
        private void Settle(AgentState state, PlanStatus status, IReadOnlyList<TimedStep> steps)
        {
            var (node, since) = _occupancy.ReserveTimeline(state.Agent.Id, state.Pose.NodeId, state.OccupiedSince, steps);
            _occupancy.Reserve(node, new Reservation(state.Agent.Id, since, Occupancy.Forever, Provisional: false));
            state.Settle(status, steps);
            _notPlanned += state.Agent.Goal is AgentGoal && status != PlanStatus.Planned ? 1 : 0;
        }
    }

    /// <summary>1つの頼みで使う、マップから作ったグラフ（作るのも、行き先までの下限を求めるのも、何度も繰り返さないように共有する）。</summary>
    private sealed class MotionGraphs(PlanningMap map)
    {
        private readonly MotionGraph _full = new(map);

        /// <summary>入れないノードを取り除いたグラフ（取り除くノードの組ごと）。</summary>
        private readonly Dictionary<string, MotionGraph> _restricted = [];

        /// <summary>そのノードを取り除いたグラフ（何も取り除かなければ、マップの全体）。</summary>
        public MotionGraph Without(IEnumerable<string> nodes)
        {
            var removed = nodes.Order(StringComparer.Ordinal).ToArray();
            if (removed.Length == 0)
            {
                return _full;
            }

            var key = string.Join('\n', removed);
            if (!_restricted.TryGetValue(key, out var graph))
            {
                graph = new MotionGraph(map.Without(removed));
                _restricted[key] = graph;
            }

            return graph;
        }
    }

    /// <summary>待機パネルへ先に動かした、寄り道させる AGV。</summary>
    /// <param name="State">待機パネルに着いたあとの様子。</param>
    /// <param name="ToStandby">待機パネルまでの動作。</param>
    /// <param name="Standby">寄り道する待機パネル。</param>
    private sealed record SentAside(Detour Detour, AgentState State, IReadOnlyList<TimedStep> ToStandby, string Standby);

    /// <summary>計画の途中の、AGV ごとの様子。</summary>
    /// <param name="Pose">すでに渡した動作を終えたあとの姿勢。</param>
    /// <param name="EndTime">すでに渡した動作を終える時刻。</param>
    /// <param name="OccupiedSince">今いる（渡した動作を終えたあとの）ノードを使い始めた時刻。</param>
    private sealed record AgentState(PlanningAgent Agent, IReadOnlyList<TimedStep> Committed, AgentPose Pose, long EndTime, long OccupiedSince)
    {
        private PlanStatus? _status;

        /// <summary>計画の結果が決まったか（<see cref="Settle"/> を呼んだか）。</summary>
        public bool IsSettled => _status is not null;

        /// <summary>計画の結果。決まる前に読むのは、呼ぶ側の誤り。</summary>
        public PlanStatus Status => _status ?? throw new InvalidOperationException($"{Agent.Id} の計画の結果は、まだ決まっていません。");

        public IReadOnlyList<TimedStep> Planned { get; set; } = [];

        public PlanDetour Detour { get; set; } = new NoDetour();

        public void Settle(PlanStatus status, IReadOnlyList<TimedStep> steps)
        {
            _status = status;
            Planned = steps;
        }
    }
}
