using FlowHub.Routing.Contracts;

namespace FlowHub.Routing;

/// <summary>
/// 姿勢（ノードと向き）を状態とし、移動コスト（所要時間）が最小の経路を求める。
/// </summary>
/// <remarks>
/// 移動コスト ＝ 前進の距離 ÷ 前進速度 ＋ 後退の距離 ÷ 後退速度 ＋ 回転の角度（近い回り）÷ 回転速度。
/// 移動コストが同じ経路が複数あるときは、回転の回数が少ないほう、それも同じなら後退の回数が少ないほうを選ぶ。
/// すべて同じなら、出発から順に、動作のあとにいるノードの ID（同じなら向き）を比べ、はじめに違うところで小さいほうを選ぶ（辺を渡した順に頼らない）。
/// 移動コストは、小数の誤差で「同じ」を見落とさないように、動作ごとに tick（100ナノ秒）の整数にしてから足す。
/// 調べる順は、移動コストに、行き先までの移動時間の下限（<see cref="RouteGraph.LowerBoundsTo"/>）を足したものの小さい順（A*）。
/// </remarks>
public sealed class RoutePlanner : IRoutePlanner
{
    public RouteResult Plan(RouteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var graph = request.Graph;
        if (!graph.Contains(request.Start.NodeId) || !graph.Contains(request.GoalNodeId))
        {
            return RouteResult.Fail(RouteFailure.UnknownNode);
        }

        var toGoal = graph.LowerBoundsTo(request.GoalNodeId, request.Motion);
        if (!toGoal.TryGetValue(request.Start.NodeId, out var fromStart))
        {
            return RouteResult.Fail(RouteFailure.NoRoute); // 向きを考えなくても、つながっていない
        }

        var costs = new Dictionary<Pose, PathCost> { [request.Start] = PathCost.Zero };
        var arrivals = new Dictionary<Pose, List<Arrival>>(); // 姿勢ごとの、いちばんよい着き方（同じよさのものは、すべて）
        var goals = new List<Pose>(); // いちばんよい、着いた姿勢（向きを問わなければ、いくつもありうる）
        var queue = new PriorityQueue<Pose, PathCost>();
        queue.Enqueue(request.Start, PathCost.Zero.Plus(fromStart));

        while (queue.TryDequeue(out var current, out var estimate))
        {
            if (goals.Count > 0 && estimate.CompareTo(costs[goals[0]]) > 0)
            {
                break; // 同じよさの着き方は、すべて調べた
            }

            var cost = costs[current];
            if (estimate.CompareTo(cost.Plus(toGoal[current.NodeId])) > 0)
            {
                continue; // より安い経路で、すでに処理済み
            }

            if (IsGoal(current, request))
            {
                goals.Add(current);
                continue;
            }

            foreach (var (step, stepCost) in NextSteps(current, request))
            {
                var next = step.After;
                if (!toGoal.TryGetValue(next.NodeId, out var remaining))
                {
                    continue; // そこからは、行き先へ着けない
                }

                var nextCost = cost.Add(step, stepCost);
                if (costs.TryGetValue(next, out var known) && known.CompareTo(nextCost) is var compared && compared <= 0)
                {
                    // 同じよさの着き方も覚える（コストの増えない動作は、行き来をくり返す形になりうるので、はじめのものだけ）
                    if (compared == 0 && nextCost.CompareTo(cost) > 0)
                    {
                        arrivals[next].Add(new Arrival(current, step));
                    }

                    continue;
                }

                costs[next] = nextCost;
                arrivals[next] = [new Arrival(current, step)];
                queue.Enqueue(next, nextCost.Plus(remaining));
            }
        }

        return goals.Count == 0
            ? RouteResult.Fail(RouteFailure.NoRoute)
            : RouteResult.Success(FirstInOrder(request.Start, goals, arrivals), TimeSpan.FromTicks(costs[goals[0]].Ticks));
    }

    /// <summary>姿勢への着き方（どの姿勢から、どの動作で）。</summary>
    private readonly record struct Arrival(Pose From, RouteStep Step);

    private static bool IsGoal(Pose pose, RouteRequest request) =>
        pose.NodeId == request.GoalNodeId
        && request.GoalHeading.Accepts(pose.Heading);

    /// <summary>
    /// 経路のよさ。移動コスト（tick）、回転の回数、後退の回数の順に比べる（小さいほどよい）。
    /// </summary>
    private readonly record struct PathCost(long Ticks, int Rotations, int Backwards) : IComparable<PathCost>
    {
        public static readonly PathCost Zero = new(0, 0, 0);

        /// <summary>動作を1つ足す。所要時間（秒）は、tick の整数にしてから足す。</summary>
        public PathCost Add(RouteStep step, double seconds) => new(
            Ticks + MotionProfile.TicksOf(seconds),
            Rotations + (step is RotateStep ? 1 : 0),
            Backwards + (step is MoveStep { Direction: MoveDirection.Backward } ? 1 : 0));

        /// <summary>行き先までの移動時間の下限を足した見込み。</summary>
        public PathCost Plus(long remainingTicks) => this with { Ticks = Ticks + remainingTicks };

        public int CompareTo(PathCost other) =>
            (Ticks, Rotations, Backwards).CompareTo((other.Ticks, other.Rotations, other.Backwards));
    }

    private static IEnumerable<(RouteStep Step, double Cost)> NextSteps(Pose current, RouteRequest request)
    {
        var graph = request.Graph;
        var motion = request.Motion;
        var node = graph.Node(current.NodeId);

        // その場での回転
        if (node.CanRotate)
        {
            var targets = graph.HeadingsAt(current.NodeId).AsEnumerable();
            if (current.NodeId == request.GoalNodeId && request.GoalHeading is ExactGoalHeading { Degrees: var goalHeading })
            {
                targets = targets.Append(goalHeading);
            }

            foreach (var heading in targets.Distinct().Where(h => h != current.Heading))
            {
                var angle = Angles.Difference(current.Heading, heading);
                yield return (
                    new RotateStep(current.NodeId, heading, new Pose(current.NodeId, heading)),
                    angle / motion.RotationSpeedDegreesPerSecond);
            }
        }

        // 隣のノードへの移動（向きは変わらない）
        foreach (var traversal in graph.TraversalsFrom(current.NodeId))
        {
            var target = graph.Node(traversal.To);
            var after = new Pose(traversal.To, current.Heading);

            // 前進：向いている方向へ進む。後退でしか出られないノードからは前進できない。
            if (traversal.Heading == current.Heading && !node.BackwardExitOnly)
            {
                yield return (
                    new MoveStep(MoveDirection.Forward, current.NodeId, traversal.To, traversal.DistanceMm, after),
                    traversal.DistanceMm / motion.ForwardSpeedMmPerSecond);
            }

            // 後退：向いている方向の逆へ進む。前進でしか入れないノードへは後退で入れない。
            if (traversal.Heading == Angles.Reverse(current.Heading) && !target.ForwardEntryOnly)
            {
                yield return (
                    new MoveStep(MoveDirection.Backward, current.NodeId, traversal.To, traversal.DistanceMm, after),
                    traversal.DistanceMm / motion.BackwardSpeedMmPerSecond);
            }
        }
    }

    /// <summary>同じよさの経路のうち、動作のあとにいるノードの ID（同じなら向き）を出発から順に比べて、いちばん小さいもの。</summary>
    private static List<RouteStep> FirstInOrder(Pose start, List<Pose> goals, Dictionary<Pose, List<Arrival>> arrivals)
    {
        // 着いた姿勢から戻り、行き先へ着ける動作だけを、姿勢ごとに集める
        var onward = new Dictionary<Pose, List<RouteStep>>();
        var seen = goals.ToHashSet();
        var waiting = new Stack<Pose>(goals);
        while (waiting.TryPop(out var pose))
        {
            foreach (var (from, step) in arrivals.GetValueOrDefault(pose, []))
            {
                if (!onward.TryGetValue(from, out var steps))
                {
                    onward[from] = steps = [];
                }

                steps.Add(step);
                if (seen.Add(from))
                {
                    waiting.Push(from);
                }
            }
        }

        var route = new List<RouteStep>();
        for (var current = start; onward.TryGetValue(current, out var steps); current = route[^1].After)
        {
            route.Add(steps.OrderBy(step => step.After.NodeId, StringComparer.Ordinal).ThenBy(step => step.After.Heading).First());
        }

        return route;
    }
}
