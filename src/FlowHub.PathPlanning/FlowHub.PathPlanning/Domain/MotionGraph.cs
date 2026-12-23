using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>
/// マップから作る、AGV の動き方の決まりを入れたグラフ（ルーティングと同じ決まり）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>前進は向いている方向へ、後退はその逆へ進む。動いても向きは変わらない。</item>
/// <item>後退でしか出られないノードからは前進できず、前進でしか入れないノードへは後退で入れない。</item>
/// <item>一方通行は、動く方向で決まる（後退でも逆向きには通れない）。</item>
/// <item>回転の候補は、そのノードのラインの向きと、その逆向き（と、ゴールの向き）。回転できないノードでは回転しない。</item>
/// </list>
/// </remarks>
internal sealed class MotionGraph
{
    private readonly Dictionary<string, PlanningNode> _nodes;
    private readonly Dictionary<string, List<Traversal>> _traversals;
    private readonly Dictionary<string, HashSet<int>> _headings;

    /// <summary>ノードの番号（0 から。経路の探索は、ID の文字ではなく番号で引く）。</summary>
    private readonly Dictionary<string, int> _indexes = [];
    private readonly IndexedNode[] _indexed;

    /// <summary>速さごとの、そのノードへ着ける動作（出発するノードと、かかる時間。着くノードの番号の順）。</summary>
    private readonly Dictionary<AgentMotion, (int From, long Duration)[][]> _incoming = [];

    /// <summary>行き先と速さごとの、行き先までの移動時間の下限（ノードの番号の順）。</summary>
    private readonly Dictionary<(int Goal, AgentMotion Motion), long[]> _lowerBounds = [];

    /// <summary>出発の姿勢と行き先ごとの、マップの上に経路があるか（<see cref="CanReach"/>。順番を変えて計画し直すたびに聞かれる）。</summary>
    private readonly Dictionary<(AgentPose Start, AgentGoal Goal), bool> _reachable = [];

    public MotionGraph(PlanningMap map)
    {
        _nodes = map.Nodes.ToDictionary(n => n.Id);
        _traversals = map.Nodes.ToDictionary(n => n.Id, _ => new List<Traversal>());
        _headings = map.Nodes.ToDictionary(n => n.Id, _ => new HashSet<int>());

        foreach (var edge in map.Edges)
        {
            var reverse = Reverse(edge.Heading);
            _traversals[edge.From].Add(new Traversal(edge.To, edge.Heading, edge.DistanceMm));
            if (!edge.OneWay)
            {
                _traversals[edge.To].Add(new Traversal(edge.From, reverse, edge.DistanceMm));
            }

            _headings[edge.From].UnionWith([edge.Heading, reverse]);
            _headings[edge.To].UnionWith([edge.Heading, reverse]);
        }

        foreach (var id in _nodes.Keys)
        {
            _indexes[id] = _indexes.Count;
        }

        _indexed = [.. _nodes.Keys.Select(ToIndexed)];
    }

    /// <summary>探索の作業領域（このグラフを使う計画の中で使い回す）。</summary>
    public SafeIntervalSearch.ScratchPool Scratches { get; } = new();

    /// <summary>行き先に着けないことを表す、移動時間の下限。</summary>
    public const long Unreachable = long.MaxValue;

    public int NodeCount => _indexed.Length;

    /// <summary>ノードの番号。</summary>
    public int IndexOf(string nodeId) => _indexes[nodeId];

    /// <summary>その番号のノード。</summary>
    public IndexedNode At(int index) => _indexed[index];

    /// <summary>
    /// ノードごとの、行き先までの移動時間の下限（回転、待ち、向き、ほかの AGV を考えない。着けなければ <see cref="Unreachable"/>）。
    /// 経路の探索が、行き先に近いほうから調べるために使う。同じ行き先を何度も探すので、覚えておく。
    /// </summary>
    public long[] LowerBounds(int goal, AgentMotion motion)
    {
        if (_lowerBounds.TryGetValue((goal, motion), out var known))
        {
            return known;
        }

        var incoming = Incoming(motion);
        var bounds = new long[_indexed.Length];
        Array.Fill(bounds, Unreachable);
        bounds[goal] = 0;
        var queue = new PriorityQueue<int, long>();
        queue.Enqueue(goal, 0);
        while (queue.TryDequeue(out var node, out var distance))
        {
            if (distance > bounds[node])
            {
                continue;
            }

            foreach (var (from, duration) in incoming[node])
            {
                if (distance + duration < bounds[from])
                {
                    bounds[from] = distance + duration;
                    queue.Enqueue(from, bounds[from]);
                }
            }
        }

        _lowerBounds[(goal, motion)] = bounds;
        return bounds;
    }

    /// <summary>ノードごとの、そこへ着ける動作（出発するノードと、かかる時間。向きは考えない）。</summary>
    public (int From, long Duration)[][] Incoming(AgentMotion motion)
    {
        if (_incoming.TryGetValue(motion, out var known))
        {
            return known;
        }

        var arrivals = new List<(int From, long Duration)>[_indexed.Length];
        for (var from = 0; from < _indexed.Length; from++)
        {
            foreach (var (heading, to, move) in _indexed[from].Moves)
            {
                (arrivals[to] ??= []).Add((from, DurationTicks(move, heading, motion)));
            }
        }

        (int From, long Duration)[][] incoming = [.. arrivals.Select(list => list?.ToArray() ?? [])];
        _incoming[motion] = incoming;
        return incoming;
    }

    private IndexedNode ToIndexed(string id)
    {
        var node = _nodes[id];
        var moves = new List<IndexedMove>();
        foreach (var traversal in _traversals[id])
        {
            if (!node.BackwardExitOnly)
            {
                moves.Add(new IndexedMove(traversal.Heading, _indexes[traversal.To], new MoveAction(AgentDirection.Forward, id, traversal.To, traversal.DistanceMm)));
            }

            if (!_nodes[traversal.To].ForwardEntryOnly)
            {
                moves.Add(new IndexedMove(Reverse(traversal.Heading), _indexes[traversal.To], new MoveAction(AgentDirection.Backward, id, traversal.To, traversal.DistanceMm)));
            }
        }

        return new IndexedNode(id, node.CanRotate, node.CanRotate ? [.. _headings[id].Select(heading => new RotateAction(id, heading))] : [], [.. moves]);
    }

    public PlanningNode Node(string id) => _nodes[id];

    /// <summary>グラフにそのノードがあるか。</summary>
    public bool Contains(string nodeId) => _nodes.ContainsKey(nodeId);

    /// <summary>
    /// ほかの AGV を気にしなければ、今の姿勢からゴールに着けるか（マップの上に経路があるか）。
    /// </summary>
    public bool CanReach(AgentPose start, AgentGoal goal)
    {
        if (!_reachable.TryGetValue((start, goal), out var known))
        {
            known = Explore(start, goal);
            _reachable[(start, goal)] = known;
        }

        return known;
    }

    private bool Explore(AgentPose start, AgentGoal goal)
    {
        var (goalNode, first) = (_indexes[goal.NodeId], (Node: _indexes[start.NodeId], start.Heading));
        var visited = new HashSet<(int, int)> { first };
        var queue = new Queue<(int Node, int Heading)>([first]);
        while (queue.TryDequeue(out var current))
        {
            var atGoal = current.Node == goalNode;
            if (atGoal && goal.Heading.Accepts(current.Heading))
            {
                return true;
            }

            var node = _indexed[current.Node];
            if (atGoal && node.CanRotate)
            {
                return true; // 着いた場所で、ゴールの向きへ回れる
            }

            foreach (var rotate in node.Rotations)
            {
                Visit((current.Node, rotate.ToHeading));
            }

            foreach (var move in node.Moves)
            {
                if (move.Heading == current.Heading)
                {
                    Visit((move.To, current.Heading));
                }
            }
        }

        void Visit((int Node, int Heading) state)
        {
            if (visited.Add(state))
            {
                queue.Enqueue(state);
            }
        }

        return false;
    }

    /// <summary>動作にかかる時間（tick）。回転は近い回りで回る。</summary>
    public static long DurationTicks(AgentAction action, int headingBefore, AgentMotion motion) => action switch
    {
        MoveAction { Direction: AgentDirection.Forward } move => Ticks(move.DistanceMm / motion.ForwardSpeedMmPerSecond),
        MoveAction move => Ticks(move.DistanceMm / motion.BackwardSpeedMmPerSecond),
        RotateAction rotate => Ticks(AngleBetween(headingBefore, rotate.ToHeading) / motion.RotationSpeedDegreesPerSecond),
        _ => throw new ArgumentException($"未知の動作です：{action.GetType().Name}", nameof(action)),
    };

    public static int Reverse(int heading) => (heading + (Degrees.FullCircle / 2)) % Degrees.FullCircle;

    private static int AngleBetween(int from, int to)
    {
        var difference = Math.Abs(from - to) % Degrees.FullCircle;
        return Math.Min(difference, Degrees.FullCircle - difference);
    }

    private static long Ticks(double seconds) => (long)Math.Round(seconds * TimeSpan.TicksPerSecond);

    /// <summary>番号で引くノード。</summary>
    /// <param name="Rotations">その場で回転するときに向く候補（ゴールの向きは入れない）。回転できないノードなら空。</param>
    /// <param name="Moves">隣のノードへ進める動作（どの向きのときに進めるかつき）。</param>
    internal sealed record IndexedNode(string Id, bool CanRotate, RotateAction[] Rotations, IndexedMove[] Moves);

    /// <summary>隣のノードへ進める動作。</summary>
    /// <param name="Heading">この向きのときに進める。</param>
    /// <param name="To">着くノードの番号。</param>
    internal readonly record struct IndexedMove(int Heading, int To, MoveAction Action);

    private readonly record struct Traversal(string To, int Heading, int DistanceMm);
}
