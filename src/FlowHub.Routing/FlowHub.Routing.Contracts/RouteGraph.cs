
using System.Collections.Concurrent;

namespace FlowHub.Routing.Contracts;

/// <summary>
/// 経路探索の入力にするノード（マップのパネルにあたる）。
/// </summary>
/// <param name="Id">ノードの ID。</param>
/// <param name="CanRotate">その場で回転できるか。</param>
/// <param name="ForwardEntryOnly">前進でしか入れないか。</param>
/// <param name="BackwardExitOnly">後退でしか出られないか。</param>
public sealed record RouteNode(string Id, bool CanRotate, bool ForwardEntryOnly, bool BackwardExitOnly)
{
    /// <summary>ノードの ID（空や空白だけにはできない）。</summary>
    public string Id { get; init; } = NonBlank(Id);

    private static string NonBlank(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id;
    }
}

/// <summary>
/// 経路探索の入力にする辺（隣り合うパネルのつながりにあたる）。
/// </summary>
public sealed record RouteEdge
{
    /// <param name="From">辺の一方の端のノード。</param>
    /// <param name="To">辺のもう一方の端のノード。</param>
    /// <param name="DistanceMm">距離（mm）。正の値。</param>
    /// <param name="Heading">From から To へ進むときの向き（絶対角度、0度以上360度未満）。</param>
    /// <param name="OneWay">一方通行か。true のときは From から To へだけ進める。</param>
    public RouteEdge(string From, string To, int DistanceMm, int Heading, bool OneWay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(From);
        ArgumentException.ThrowIfNullOrWhiteSpace(To);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(DistanceMm);
        Angles.ThrowIfOutOfRange(Heading);

        this.From = From;
        this.To = To;
        this.DistanceMm = DistanceMm;
        this.Heading = Heading;
        this.OneWay = OneWay;
    }

    public string From { get; }

    public string To { get; }

    public int DistanceMm { get; }

    public int Heading { get; }

    public bool OneWay { get; }
}

/// <summary>
/// 経路探索の入力にするグラフ。マップのスナップショットからこの形に変換するのは、呼び出す側の役割。
/// 避けたいノードがあるときは、呼び出す側がグラフから取り除いてから渡す。
/// </summary>
public sealed class RouteGraph
{
    private readonly Dictionary<string, RouteNode> _nodes;
    private readonly Dictionary<string, List<Traversal>> _traversals;
    private readonly Dictionary<string, HashSet<int>> _headings;

    /// <summary>行き先と速さごとの、行き先までの移動時間の下限（<see cref="LowerBoundsTo"/>）。</summary>
    private readonly ConcurrentDictionary<(string Goal, MotionProfile Motion), IReadOnlyDictionary<string, long>> _lowerBounds = new();

    public RouteGraph(IEnumerable<RouteNode> nodes, IEnumerable<RouteEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        _nodes = [];
        foreach (var node in nodes)
        {
            if (!_nodes.TryAdd(node.Id, node))
            {
                throw new ArgumentException($"ノード {node.Id} が重複しています。", nameof(nodes));
            }
        }

        _traversals = _nodes.Keys.ToDictionary(id => id, _ => new List<Traversal>());
        _headings = _nodes.Keys.ToDictionary(id => id, _ => new HashSet<int>());

        foreach (var edge in edges)
        {
            if (!_nodes.ContainsKey(edge.From) || !_nodes.ContainsKey(edge.To))
            {
                throw new ArgumentException($"辺 {edge.From}-{edge.To} が存在しないノードを指しています。", nameof(edges));
            }

            var reverse = Angles.Reverse(edge.Heading);

            _traversals[edge.From].Add(new Traversal(edge.To, edge.Heading, edge.DistanceMm));
            if (!edge.OneWay)
            {
                _traversals[edge.To].Add(new Traversal(edge.From, reverse, edge.DistanceMm));
            }

            // その場で回転するときの向きの候補：辺の向きと、その逆向き（後退で進むとき）
            _headings[edge.From].UnionWith([edge.Heading, reverse]);
            _headings[edge.To].UnionWith([edge.Heading, reverse]);
        }
    }

    internal bool Contains(string nodeId) => _nodes.ContainsKey(nodeId);

    internal RouteNode Node(string nodeId) => _nodes[nodeId];

    /// <summary>
    /// ノードから進める先。<see cref="Traversal.Heading"/> は進む方向の絶対角度。
    /// </summary>
    internal IReadOnlyList<Traversal> TraversalsFrom(string nodeId) => _traversals[nodeId];

    /// <summary>
    /// ノードで回転するときに向く候補の角度。
    /// </summary>
    internal IReadOnlyCollection<int> HeadingsAt(string nodeId) => _headings[nodeId];

    /// <summary>
    /// ノードごとの、行き先までの移動時間の下限（tick。回転と向きは考えない）。着けないノードは入れない。
    /// 経路の探索が、行き先に近いほうから調べるために使う。同じ行き先を、AGV の数だけ何度も聞かれるので、覚えておく。
    /// </summary>
    internal IReadOnlyDictionary<string, long> LowerBoundsTo(string goal, MotionProfile motion) =>
        _lowerBounds.GetOrAdd((goal, motion), key => MeasureLowerBounds(key.Goal, key.Motion));

    private Dictionary<string, long> MeasureLowerBounds(string goal, MotionProfile motion)
    {
        var fastest = Math.Max(motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond);
        var incoming = _traversals.SelectMany(pair => pair.Value.Select(t => (From: pair.Key, t.To, Ticks: MotionProfile.TicksOf(t.DistanceMm / fastest)))).ToLookup(t => t.To);
        var bounds = new Dictionary<string, long> { [goal] = 0 };
        var queue = new PriorityQueue<string, long>();
        queue.Enqueue(goal, 0);
        while (queue.TryDequeue(out var node, out var ticks))
        {
            if (ticks > bounds[node])
            {
                continue;
            }

            foreach (var (from, _, duration) in incoming[node])
            {
                if (!bounds.TryGetValue(from, out var known) || ticks + duration < known)
                {
                    bounds[from] = ticks + duration;
                    queue.Enqueue(from, ticks + duration);
                }
            }
        }

        return bounds;
    }

    internal readonly record struct Traversal(string To, int Heading, int DistanceMm);
}
