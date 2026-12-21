using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using FlowHub.Map.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// パネルからパネルへの、一番短い経路の距離（つながりの距離の合計）。一方通行は守る。AGV の種類や向きにはよらない。
/// ステーションの選び方（装置から近い順）の目安に使い、AGV を動かす経路には使わない。
/// </summary>
internal static class PathDistance
{
    /// <summary>
    /// マップの版ごとの、つながりの組み立て（特殊消耗品受け渡しパネルを走れるとき、走れないとき）。マップのスナップショットは変わらないので、
    /// 版ごとに1回だけ組み立てる（台数が多いと、経路を何度も調べるため）。版を使わなくなれば、組み立ても消える。
    /// </summary>
    private static readonly ConditionalWeakTable<MapSnapshot, Graphs> Built = [];

    private sealed record Graphs(PanelGraph WithSpecial, PanelGraph WithoutSpecial);

    /// <summary>
    /// 通れるパネルと、パネルごとの次に進めるパネル（一方通行は守る）。出発のパネルごとの行けるパネルも、求めたら覚えておく
    /// （運べる AGV がいるかを、搬送を頼まれるたびに AGV ごとに調べるため）。
    /// </summary>
    private sealed record PanelGraph(HashSet<PanelId> Usable, ILookup<PanelId, (PanelId From, PanelId To, int DistanceMm)> Next)
    {
        public ConcurrentDictionary<PanelId, IReadOnlySet<PanelId>> Reachable { get; } = new();
    }

    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネル（始まりと終わりも）を通らない。</param>
    /// <returns>距離（mm）。行けなければ null。</returns>
    public static int? Shortest(MapSnapshot map, PanelId from, PanelId to, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(map);
        var (usable, next) = Graph(map, canTravelSpecialTransfer);
        if (!usable.Contains(from) || !usable.Contains(to))
        {
            return null;
        }

        var distances = new Dictionary<PanelId, int> { [from] = 0 };
        var queue = new PriorityQueue<PanelId, int>();
        queue.Enqueue(from, 0);
        while (queue.TryDequeue(out var panel, out var distance))
        {
            if (panel == to)
            {
                return distance;
            }

            if (distance > distances[panel])
            {
                continue;
            }

            foreach (var (_, neighbor, length) in next[panel])
            {
                var candidate = distance + length;
                if (!distances.TryGetValue(neighbor, out var current) || candidate < current)
                {
                    distances[neighbor] = candidate;
                    queue.Enqueue(neighbor, candidate);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 1つのパネルから、いくつものパネルへの一番短い距離を、1回の探索で求める（どれも <see cref="Shortest"/> と同じ答え）。
    /// </summary>
    /// <returns>行き先ごとの距離（mm）。行けなければ null。</returns>
    public static IReadOnlyDictionary<PanelId, int?> ShortestTo(MapSnapshot map, PanelId from, IReadOnlyCollection<PanelId> targets, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(targets);
        var (usable, next) = Graph(map, canTravelSpecialTransfer);
        var result = targets.Distinct().ToDictionary(to => to, _ => (int?)null);
        var remaining = usable.Contains(from) ? result.Keys.Where(usable.Contains).ToHashSet() : [];
        if (remaining.Count == 0)
        {
            return result;
        }

        var distances = new Dictionary<PanelId, int> { [from] = 0 };
        var queue = new PriorityQueue<PanelId, int>();
        queue.Enqueue(from, 0);
        while (remaining.Count > 0 && queue.TryDequeue(out var panel, out var distance))
        {
            if (distance > distances[panel])
            {
                continue;
            }

            if (remaining.Remove(panel))
            {
                result[panel] = distance;
            }

            foreach (var (_, neighbor, length) in next[panel])
            {
                var candidate = distance + length;
                if (!distances.TryGetValue(neighbor, out var current) || candidate < current)
                {
                    distances[neighbor] = candidate;
                    queue.Enqueue(neighbor, candidate);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// そのパネルから行けるパネル（そのパネルも含む）。一方通行は守る。行けるかを、何か所もまとめて調べるときに使う（経路を1回ずつ探さないため）。
    /// </summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネル（始まりも）を通らない。</param>
    /// <returns>行けるパネル。始まりのパネルがマップにないか、通れなければ空。</returns>
    public static IReadOnlySet<PanelId> ReachableFrom(MapSnapshot map, PanelId from, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(map);
        var graph = Graph(map, canTravelSpecialTransfer);
        return graph.Reachable.GetOrAdd(from, start => Search(graph, start));
    }

    private static HashSet<PanelId> Search(PanelGraph graph, PanelId from)
    {
        var (usable, next) = graph;
        var reached = new HashSet<PanelId>();
        if (!usable.Contains(from))
        {
            return reached;
        }

        var queue = new Queue<PanelId>([from]);
        reached.Add(from);
        while (queue.TryDequeue(out var panel))
        {
            foreach (var (_, neighbor, _) in next[panel])
            {
                if (reached.Add(neighbor))
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        return reached;
    }

    private static PanelGraph Graph(MapSnapshot map, bool canTravelSpecialTransfer)
    {
        var graphs = Built.GetValue(map, m => new Graphs(Build(m, canTravelSpecialTransfer: true), Build(m, canTravelSpecialTransfer: false)));
        return canTravelSpecialTransfer ? graphs.WithSpecial : graphs.WithoutSpecial;
    }

    private static PanelGraph Build(MapSnapshot map, bool canTravelSpecialTransfer)
    {
        var usable = map.Panels
            .Where(p => canTravelSpecialTransfer || p.Type != PanelType.SpecialTransfer)
            .Select(p => p.Id)
            .ToHashSet();
        var next = map.Connections
            .Where(c => usable.Contains(c.From) && usable.Contains(c.To))
            .SelectMany(c => c.OneWay ? [(c.From, c.To, c.DistanceMm)] : new[] { (c.From, c.To, c.DistanceMm), (From: c.To, To: c.From, c.DistanceMm) })
            .ToLookup(e => e.From);
        return new PanelGraph(usable, next);
    }
}
