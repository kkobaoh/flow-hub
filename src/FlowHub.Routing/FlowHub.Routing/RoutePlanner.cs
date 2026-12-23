using FlowHub.Routing.Contracts;

namespace FlowHub.Routing;

/// <summary>
/// 姿勢（ノードと向き）を状態とし、移動コスト（所要時間）が最小の経路を求める。
/// </summary>
/// <remarks>
/// 移動コスト ＝ 前進の距離 ÷ 前進速度 ＋ 後退の距離 ÷ 後退速度 ＋ 回転の角度（近い回り）÷ 回転速度。
/// 移動コストが同じ経路が複数あるときは、回転の回数が少ないほう、それも同じなら後退の回数が少ないほうを選ぶ。
/// それも同じなら、ノードの ID の順で決める（<see cref="Estimate"/>。グラフにノードや辺を渡した順には頼らない）。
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
        var previous = new Dictionary<Pose, (Pose From, RouteStep Step)>();
        var queue = new PriorityQueue<Pose, Estimate>();
        queue.Enqueue(request.Start, new Estimate(PathCost.Zero.Plus(fromStart), request.Start));

        while (queue.TryDequeue(out var current, out var estimate))
        {
            var cost = costs[current];
            if (estimate.Cost.CompareTo(cost.Plus(toGoal[current.NodeId])) > 0)
            {
                continue; // より安い経路で、すでに処理済み
            }

            if (IsGoal(current, request))
            {
                return RouteResult.Success(Reconstruct(current, previous), TimeSpan.FromTicks(cost.Ticks));
            }

            foreach (var (step, stepCost) in NextSteps(current, request))
            {
                var next = step.After;
                if (!toGoal.TryGetValue(next.NodeId, out var remaining))
                {
                    continue; // そこからは、行き先へ着けない
                }

                var nextCost = cost.Add(step, stepCost);
                var order = costs.TryGetValue(next, out var known) ? nextCost.CompareTo(known) : -1;
                if (order < 0)
                {
                    costs[next] = nextCost;
                    previous[next] = (current, step);
                    queue.Enqueue(next, new Estimate(nextCost.Plus(remaining), next));
                }
                else if (order == 0 && previous.TryGetValue(next, out var link) && Estimate.Compare(current, link.From) < 0)
                {
                    previous[next] = (current, step); // 同じよさなら、ID の早いところから来る
                }
            }
        }

        return RouteResult.Fail(RouteFailure.NoRoute);
    }

    private static bool IsGoal(Pose pose, RouteRequest request) =>
        pose.NodeId == request.GoalNodeId
        && request.GoalHeading.Accepts(pose.Heading);

    /// <summary>調べる順：行き先までの見込みのよい順。同じなら、ノードの ID、向きの順（いつも同じ順に調べ、同じ経路を選ぶため）。</summary>
    private readonly record struct Estimate(PathCost Cost, Pose Pose) : IComparable<Estimate>
    {
        public int CompareTo(Estimate other)
        {
            var cost = Cost.CompareTo(other.Cost);
            return cost != 0 ? cost : Compare(Pose, other.Pose);
        }

        public static int Compare(Pose a, Pose b)
        {
            var node = string.CompareOrdinal(a.NodeId, b.NodeId);
            return node != 0 ? node : a.Heading.CompareTo(b.Heading);
        }
    }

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

    private static List<RouteStep> Reconstruct(Pose goal, Dictionary<Pose, (Pose From, RouteStep Step)> previous)
    {
        var steps = new List<RouteStep>();
        var current = goal;
        while (previous.TryGetValue(current, out var link))
        {
            steps.Add(link.Step);
            current = link.From;
        }

        steps.Reverse();
        return steps;
    }
}
