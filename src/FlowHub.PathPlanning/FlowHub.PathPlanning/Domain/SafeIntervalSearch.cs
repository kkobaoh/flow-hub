using System.Runtime.InteropServices;
using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>時刻つきの動作（tick）。</summary>
internal readonly record struct TimedStep(AgentAction Action, long Start, long End);

/// <summary>
/// 1台の、時刻つきの経路探索。ノードごとの「空いている時間帯」をもとに、先の AGV を避け、必要ならその場で待って進む。
/// </summary>
/// <remarks>
/// AGV が使うノード：止まっている（待っている）ときと回転中は、そのノード。隣へ前進・後退しているときは、出発したノードと着くノードの両方。
/// 一番早く着く経路を選び、同じ時刻なら回転の少ないほう、それも同じなら後退の少ないほうを選ぶ。
/// ただし、空いている時間帯ごとに一番早く着く道だけを残すので、途中で待つときは、回転や後退が最少とは限らない（着く時刻は一番早い）。
/// ゴールでは、そのあとずっと止まっていられる（空いている時間帯が終わらない）ことを求める。ゴールがずっとは空かないなら、探さずに諦める。
/// 着く時刻、回転、後退がすべて同じ経路がいくつかあるときは、ノードの ID の順で決める（<see cref="Estimate"/>。マップのパネルやつながりを渡した順には頼らない）。
/// 調べる順は、着いた時刻に、行き先までの移動時間の下限（<see cref="MotionGraph.LowerBounds"/>）を足したものの早い順（A*）。
/// </remarks>
internal static class SafeIntervalSearch
{
    /// <summary>
    /// これだけ調べても行き先に着かなければ、行き先の側から着けるかを確かめる。着けないのは、たいてい行き先の周りが塞がれているときなので、
    /// はじめは近くだけを確かめ（<see cref="NearbyLimit"/>）、それで決まらず、長く調べても着かないときに、もう1回、最後まで確かめる。
    /// </summary>
    private const int StatesBeforeNearbyCheck = 64;
    private const int NearbyLimit = 64;
    private const int StatesBeforeFullCheck = 1024;

    public static IReadOnlyList<TimedStep>? Search(
        MotionGraph graph,
        Occupancy occupancy,
        bool ignoreProvisional,
        AgentMotion motion,
        AgentPose start,
        long startTime,
        AgentGoal goal,
        long horizon)
    {
        if (!graph.Contains(start.NodeId) || !graph.Contains(goal.NodeId))
        {
            return null;
        }

        var goalNode = graph.IndexOf(goal.NodeId);
        var toGoal = graph.LowerBounds(goalNode, motion);
        if (toGoal[graph.IndexOf(start.NodeId)] == MotionGraph.Unreachable || occupancy.FreeIntervals(goal.NodeId, ignoreProvisional) is not [.., (_, Occupancy.Forever)])
        {
            return null; // どう進んでも着けないか、着いても止まり続けられない（ほかの AGV がずっと使う）
        }

        return Arrivals(graph, occupancy, ignoreProvisional, motion, start, startTime, node => node == goalNode, (goalNode, goal.Heading), toGoal, horizon).FirstOrDefault().Steps;
    }

    /// <summary>
    /// いくつもの行き先（向きは問わない）のうち、着けるものを、着く時刻の早い順に返す。1回の探索で、近いほうから見つける
    /// （行き先ごとに探し直さないため）。同じ時刻に着くものの順番は決めない。
    /// </summary>
    public static IEnumerable<(string Node, long Arrival, IReadOnlyList<TimedStep> Steps)> Nearest(
        MotionGraph graph,
        Occupancy occupancy,
        AgentMotion motion,
        AgentPose start,
        long startTime,
        IReadOnlySet<string> goals,
        long horizon)
    {
        var goalNodes = goals.Where(graph.Contains).Select(graph.IndexOf).ToHashSet();
        return goalNodes.Count == 0 || !graph.Contains(start.NodeId)
            ? []
            : Arrivals(graph, occupancy, ignoreProvisional: false, motion, start, startTime, goalNodes.Contains, exact: null, new long[graph.NodeCount], horizon)
                .Select(arrival => (graph.At(arrival.Node).Id, arrival.Time, arrival.Steps))
                .DistinctBy(arrival => arrival.Id);
    }

    /// <summary>止まり続けられる行き先への着き方を、よい順（着く時刻、回転、後退）に返す。</summary>
    /// <param name="exact">行き先が1つなら、そのノードと、着いたときの向き。いくつもあるなら null（向きは問わない）。</param>
    /// <param name="toGoal">ノードごとの、行き先までの移動時間の下限（わからなければ 0）。</param>
    private static IEnumerable<(int Node, long Time, IReadOnlyList<TimedStep> Steps)> Arrivals(
        MotionGraph graph,
        Occupancy occupancy,
        bool ignoreProvisional,
        AgentMotion motion,
        AgentPose start,
        long startTime,
        Func<int, bool> isGoal,
        (int Node, ArrivalHeading Heading)? exact,
        long[] toGoal,
        long horizon)
    {
        var free = new IReadOnlyList<(long Start, long End)>?[graph.NodeCount];
        IReadOnlyList<(long Start, long End)> FreeAt(int node) => free[node] ??= occupancy.FreeIntervals(graph.At(node).Id, ignoreProvisional);

        var startNode = graph.IndexOf(start.NodeId);
        var startInterval = IndexOf(FreeAt(startNode), startTime);
        if (startInterval < 0)
        {
            yield break;
        }

        var origin = new State(startNode, start.Heading, startInterval);
        using var scratch = graph.Scratches.Rent();
        var (best, queue) = (scratch.Best, scratch.Queue);
        best[origin] = new Arrival(new Label(startTime, 0, 0), origin, null, startTime);
        queue.Enqueue(origin, new Estimate(new Label(startTime + toGoal[startNode], 0, 0), origin));

        var expanded = 0;
        while (queue.TryDequeue(out var state, out var estimate))
        {
            if (++expanded is StatesBeforeNearbyCheck or StatesBeforeFullCheck
                && exact is { Node: var onlyGoal }
                && !LatestDepartures.MayReach(graph, FreeAt, motion, startNode, startInterval, startTime, onlyGoal, limit: expanded == StatesBeforeFullCheck ? int.MaxValue : NearbyLimit))
            {
                yield break;
            }

            var label = best[state].Label;
            var remaining = toGoal[state.Node];
            if (label.CompareTo(estimate.Label with { Time = estimate.Label.Time - remaining }) < 0)
            {
                continue; // よりよい到着で、すでに処理済み
            }

            var interval = FreeAt(state.Node)[state.Interval];
            if (isGoal(state.Node) && (exact is null || exact.Value.Heading.Accepts(state.Heading)) && interval.End == Occupancy.Forever)
            {
                yield return (state.Node, label.Time, Reconstruct(state, best));
            }

            // その場での回転（同じ空いている時間帯の中で）
            var node = graph.At(state.Node);
            foreach (var rotate in node.Rotations)
            {
                Rotate(rotate);
            }

            if (exact is ({ } goalNode, ExactArrivalHeading { Degrees: var goalHeading }) && state.Node == goalNode && node.CanRotate && !Array.Exists(node.Rotations, r => r.ToHeading == goalHeading))
            {
                Rotate(new RotateAction(node.Id, goalHeading)); // ゴールの向きは、ラインの向きになくても、向ける
            }

            // 隣のノードへの移動（必要なら、その場で待ってから）
            foreach (var (heading, to, move) in node.Moves)
            {
                if (heading != state.Heading || toGoal[to] == MotionGraph.Unreachable)
                {
                    continue;
                }

                var duration = MotionGraph.DurationTicks(move, state.Heading, motion);
                var target = FreeAt(to);
                for (var index = 0; index < target.Count; index++)
                {
                    var (targetStart, targetEnd) = target[index];
                    if (targetEnd <= label.Time)
                    {
                        continue;
                    }

                    var departure = Math.Max(label.Time, targetStart);
                    var arrival = departure + duration;
                    if (arrival > interval.End || arrival > horizon)
                    {
                        break; // 今のノードに、それ以上はいられない（あとの時間帯ほど遅くなる）
                    }

                    if (arrival <= targetEnd)
                    {
                        var backwards = label.Backwards + (move.Direction == AgentDirection.Backward ? 1 : 0);
                        Push(new State(to, state.Heading, index), new Label(arrival, label.Rotations, backwards), move, departure);
                    }
                }
            }

            void Rotate(RotateAction rotate)
            {
                if (rotate.ToHeading == state.Heading)
                {
                    return;
                }

                var end = label.Time + MotionGraph.DurationTicks(rotate, state.Heading, motion);
                if (end <= interval.End && end <= horizon)
                {
                    Push(state with { Heading = rotate.ToHeading }, label with { Time = end, Rotations = label.Rotations + 1 }, rotate, label.Time);
                }
            }

            void Push(State next, Label nextLabel, AgentAction action, long departure)
            {
                ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(best, next, out var exists);
                var order = exists ? nextLabel.CompareTo(known.Label) : -1;
                if (order > 0 || (order == 0 && (known.Action is null || state.CompareTo(known.Previous) >= 0)))
                {
                    return;
                }

                known = new Arrival(nextLabel, state, action, departure);
                if (order < 0)
                {
                    queue.Enqueue(next, new Estimate(nextLabel with { Time = nextLabel.Time + toGoal[next.Node] }, next));
                }
            }
        }
    }

    private static int IndexOf(IReadOnlyList<(long Start, long End)> intervals, long time)
    {
        for (var index = 0; index < intervals.Count; index++)
        {
            if (intervals[index].Start <= time && time < intervals[index].End)
            {
                return index;
            }
        }

        return -1;
    }

    private static TimedStep[] Reconstruct(State goal, Dictionary<State, Arrival> best)
    {
        var count = 0;
        for (var arrival = best[goal]; arrival.Action is not null; arrival = best[arrival.Previous])
        {
            count++;
        }

        var steps = new TimedStep[count];
        for (var arrival = best[goal]; arrival.Action is { } action; arrival = best[arrival.Previous])
        {
            steps[--count] = new TimedStep(action, arrival.Departure, arrival.Label.Time);
        }

        return steps;
    }

    /// <summary>
    /// 探索の作業領域（状態の覚えと、調べる順の行列）の使い回し。探索は1回の計画で何百回も呼ばれるので、そのたびに作って広げる手間を省く。
    /// 1つの探索の途中で別の探索を始めることがあるので、使っていないものを貸す。1つの計画の中だけで使う（複数のスレッドからは使わない）。
    /// </summary>
    internal sealed class ScratchPool
    {
        private readonly Stack<Scratch> _free = [];

        public Scratch Rent() => _free.TryPop(out var scratch) ? scratch : new Scratch(this);

        internal sealed class Scratch(ScratchPool pool) : IDisposable
        {
            public Dictionary<State, Arrival> Best { get; } = [];

            public PriorityQueue<State, Estimate> Queue { get; } = new();

            /// <summary>空にして返す。</summary>
            public void Dispose()
            {
                Best.Clear();
                Queue.Clear();
                pool._free.Push(this);
            }
        }
    }

    /// <summary>探索の状態（ノードの番号、向き、そのノードの何番目の空いている時間帯にいるか）。</summary>
    internal readonly record struct State(int Node, int Heading, int Interval) : IComparable<State>
    {
        /// <summary>ノードの番号（ID の順）、向き、時間帯の順。</summary>
        public int CompareTo(State other) =>
            Node != other.Node ? Node.CompareTo(other.Node)
            : Heading != other.Heading ? Heading.CompareTo(other.Heading)
            : Interval.CompareTo(other.Interval);
    }

    /// <summary>調べる順：行き先までの見込みのよい順。同じなら、ノードの ID の順（いつも同じ順に調べ、同じ経路を選ぶため）。</summary>
    internal readonly record struct Estimate(Label Label, State State) : IComparable<Estimate>
    {
        public int CompareTo(Estimate other)
        {
            var label = Label.CompareTo(other.Label);
            return label != 0 ? label : State.CompareTo(other.State);
        }
    }

    /// <summary>その状態への、今までで一番よい着き方。</summary>
    /// <param name="Action">着くまでの最後の動作。出発の状態なら null。</param>
    /// <param name="Departure">最後の動作を始めた時刻。</param>
    internal readonly record struct Arrival(Label Label, State Previous, AgentAction? Action, long Departure);

    /// <summary>着いた時刻と、それまでの回転と後退の数。早い時刻、少ない回転、少ない後退の順によい。</summary>
    internal readonly record struct Label(long Time, int Rotations, int Backwards) : IComparable<Label>
    {
        public int CompareTo(Label other) =>
            // 探索の中で何度も呼ぶので、ValueTuple の CompareTo を使わずに書く（全台の計画が1割ほど遅くなった。2026-12-22 に測った）
            Time != other.Time ? Time.CompareTo(other.Time)
            : Rotations != other.Rotations ? Rotations.CompareTo(other.Rotations)
            : Backwards.CompareTo(other.Backwards);
    }
}
