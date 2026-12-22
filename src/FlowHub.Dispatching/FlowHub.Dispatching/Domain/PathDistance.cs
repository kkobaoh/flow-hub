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

        /// <summary>通れるパネルの番号（<see cref="Distances"/> の並び）。</summary>
        public Dictionary<PanelId, int> Indexes { get; } = Usable.Index().ToDictionary(x => x.Item, x => x.Index);

        /// <summary>
        /// 求めた、出発のパネルごとの、すべてのパネルへの一番短い距離（パネルの番号の順。行けなければ <see cref="Unreachable"/>）。
        /// 装置とステーションのパネルから、搬送計画のたびに同じ距離を聞かれるので、覚えておく（数だけを持つので、大きなマップでも小さい）。
        /// </summary>
        public ConcurrentDictionary<PanelId, int[]> Distances { get; } = new();
    }

    private const int Unreachable = int.MaxValue;

    /// <summary>
    /// 1つのパネルから、いくつものパネルへの一番短い距離を求める（出発のパネルごとに、すべてのパネルへの距離を1回だけ探索する）。
    /// </summary>
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネル（始まりと終わりも）を通らない。</param>
    /// <returns>行き先ごとの距離（mm）。行けなければ null。</returns>
    public static IReadOnlyDictionary<PanelId, int?> ShortestTo(MapSnapshot map, PanelId from, IReadOnlyCollection<PanelId> targets, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(targets);
        var graph = Graph(map, canTravelSpecialTransfer);
        var distances = graph.Usable.Contains(from) ? graph.Distances.GetOrAdd(from, start => Measure(graph, start)) : null;
        return targets.Distinct().ToDictionary(
            to => to,
            to => distances is not null && graph.Indexes.TryGetValue(to, out var index) && distances[index] is not Unreachable and var distance ? distance : (int?)null);
    }

    /// <summary>通れるパネルから、すべてのパネルへの一番短い距離を求める。</summary>
    private static int[] Measure(PanelGraph graph, PanelId from)
    {
        var distances = new int[graph.Indexes.Count];
        Array.Fill(distances, Unreachable);
        distances[graph.Indexes[from]] = 0;
        var queue = new PriorityQueue<PanelId, int>();
        queue.Enqueue(from, 0);
        while (queue.TryDequeue(out var panel, out var distance))
        {
            if (distance > distances[graph.Indexes[panel]])
            {
                continue;
            }

            foreach (var (_, neighbor, length) in graph.Next[panel])
            {
                var candidate = distance + length;
                var index = graph.Indexes[neighbor];
                if (candidate < distances[index])
                {
                    distances[index] = candidate;
                    queue.Enqueue(neighbor, candidate);
                }
            }
        }

        return distances;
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
