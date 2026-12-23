using System.Globalization;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// 待ちのグラフ（どの AGV がどの AGV を待っているか）から、待ちの輪を見つける。
/// </summary>
internal static class WaitCycles
{
    /// <summary>
    /// 待ちの輪を1つ見つけ、輪の AGV を ID の順に返す。輪がなければ空。
    /// 輪がいくつかあるときは、ID の順に辿って最初に見つけた輪にする（同じグラフなら、いつも同じ輪）。
    /// </summary>
    /// <param name="waitsFor">AGV ごとの、待っている相手。</param>
    public static IReadOnlyList<AgvSerialNumber> Find(IReadOnlyDictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> waitsFor)
    {
        ArgumentNullException.ThrowIfNull(waitsFor);
        var done = new HashSet<AgvSerialNumber>();
        foreach (var start in waitsFor.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            var path = new List<AgvSerialNumber>();
            if (Visit(start, waitsFor, done, path) is { Count: > 0 } cycle)
            {
                return [.. cycle.OrderBy(id => id.Value, StringComparer.Ordinal)];
            }
        }

        return [];
    }

    /// <summary>深さ優先で辿り、今辿っている道に戻ってきたら、その輪を返す。</summary>
    private static List<AgvSerialNumber> Visit(AgvSerialNumber agv, IReadOnlyDictionary<AgvSerialNumber, IReadOnlyCollection<AgvSerialNumber>> waitsFor, HashSet<AgvSerialNumber> done, List<AgvSerialNumber> path)
    {
        var index = path.IndexOf(agv);
        if (index >= 0)
        {
            return path[index..];
        }

        if (done.Contains(agv))
        {
            return [];
        }

        path.Add(agv);
        foreach (var next in (waitsFor.TryGetValue(agv, out var blockers) ? blockers : []).OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (Visit(next, waitsFor, done, path) is { Count: > 0 } cycle)
            {
                return cycle;
            }
        }

        path.RemoveAt(path.Count - 1);
        done.Add(agv);
        return [];
    }
}
