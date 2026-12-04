using FlowHub.Map.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// パネルからパネルへの、一番短い経路の距離（つながりの距離の合計）。一方通行は守る。AGV の種類や向きにはよらない。
/// ステーションの選び方（装置から近い順）の目安に使い、AGV を動かす経路には使わない。
/// </summary>
internal static class PathDistance
{
    /// <param name="canTravelSpecialTransfer">特殊消耗品受け渡しパネルを走れるか。走れなければ、そのパネル（始まりと終わりも）を通らない。</param>
    /// <returns>距離（mm）。行けなければ null。</returns>
    public static int? Shortest(MapSnapshot map, PanelId from, PanelId to, bool canTravelSpecialTransfer)
    {
        ArgumentNullException.ThrowIfNull(map);
        var removed = canTravelSpecialTransfer
            ? []
            : map.Panels.Where(p => p.Type == PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
        var known = map.Panels.Select(p => p.Id).ToHashSet();
        if (!known.Contains(from) || !known.Contains(to) || removed.Contains(from) || removed.Contains(to))
        {
            return null;
        }

        var next = map.Connections
            .Where(c => !removed.Contains(c.From) && !removed.Contains(c.To))
            .SelectMany(c => c.OneWay ? [(c.From, c.To, c.DistanceMm)] : new[] { (c.From, c.To, c.DistanceMm), (From: c.To, To: c.From, c.DistanceMm) })
            .ToLookup(e => e.From);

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
}
