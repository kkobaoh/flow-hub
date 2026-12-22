using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>
/// ノードを使う時間帯（tick。[Start, End)）。End が <see cref="long.MaxValue"/> なら、ずっと使う。
/// </summary>
/// <param name="Provisional">まだ計画していない AGV の、仮の「ずっと塞いでいる」。計画したら外す。</param>
internal sealed record Reservation(string Owner, long Start, long End, bool Provisional);

/// <summary>
/// ノードごとの、使われている時間帯。そこから、空いている時間帯を求める。
/// </summary>
internal sealed class Occupancy
{
    public const long Forever = long.MaxValue;

    /// <summary>どの AGV も使わないノードの、空いている時間帯（ずっと空いている）。</summary>
    private static readonly IReadOnlyList<(long Start, long End)> AlwaysFree = [(0, Forever)];

    private readonly Dictionary<string, List<Reservation>> _reservations = [];

    /// <summary>
    /// 求めた、空いている時間帯。経路の探索が、AGV ごとに同じノードを何度も見るので、そのノードの予約が変わるまで覚えておく
    /// （AGV が多いと、求め直しが探索の手間の多くを占める。2026-12-22 に測った）。
    /// </summary>
    private readonly Dictionary<(string Node, bool IgnoreProvisional), IReadOnlyList<(long Start, long End)>> _free = [];

    public void Reserve(string node, Reservation reservation)
    {
        if (!_reservations.TryGetValue(node, out var list))
        {
            list = [];
            _reservations[node] = list;
        }

        list.Add(reservation);
        ForgetFree(node);
    }

    /// <summary>
    /// 動作の並びが使うノードの時間帯を予約する。動いている間は、出発したノードと着くノードの両方を使う。
    /// 最後にいるノードは予約しない（止まり続けるか、仮に塞ぐかは、呼ぶ側が決める）。
    /// </summary>
    /// <param name="since">今いるノードを使い始めた時刻。</param>
    /// <returns>最後にいるノードと、そこを使い始めた時刻。</returns>
    public (string Node, long Since) ReserveTimeline(string owner, string startNode, long since, IReadOnlyList<TimedStep> steps)
    {
        var node = startNode;
        foreach (var step in steps)
        {
            if (step.Action is MoveAction move)
            {
                Reserve(node, new Reservation(owner, since, step.End, Provisional: false));
                node = move.To;
                since = step.Start;
            }
        }

        return (node, since);
    }

    /// <summary>その AGV の、仮の「ずっと塞いでいる」を外す。</summary>
    public void RemoveProvisional(string owner)
    {
        foreach (var (node, list) in _reservations)
        {
            if (list.RemoveAll(r => r.Provisional && r.Owner == owner) > 0)
            {
                ForgetFree(node);
            }
        }
    }

    private void ForgetFree(string node)
    {
        _free.Remove((node, true));
        _free.Remove((node, false));
    }

    /// <summary>
    /// ノードの空いている時間帯（開始の順）。仮の予約を無視するときは、仮の予約がないものとして求める。
    /// </summary>
    public IReadOnlyList<(long Start, long End)> FreeIntervals(string node, bool ignoreProvisional)
    {
        if (!_reservations.TryGetValue(node, out var list))
        {
            return AlwaysFree;
        }

        if (!_free.TryGetValue((node, ignoreProvisional), out var free))
        {
            free = FreeBetween(list, ignoreProvisional);
            _free[(node, ignoreProvisional)] = free;
        }

        return free;
    }

    /// <summary>使われている時間帯の間の、空いている時間帯。</summary>
    private static List<(long Start, long End)> FreeBetween(List<Reservation> reservations, bool ignoreProvisional)
    {
        // 経路の探索の中で一番多く呼ばれるので、予約そのものではなく、時刻だけを並べる
        var busy = new List<(long Start, long End)>(reservations.Count);
        foreach (var reservation in reservations)
        {
            if (!(ignoreProvisional && reservation.Provisional))
            {
                busy.Add((reservation.Start, reservation.End));
            }
        }

        busy.Sort();
        var free = new List<(long, long)>();
        var cursor = 0L;
        foreach (var (start, end) in busy)
        {
            if (start > cursor)
            {
                free.Add((cursor, start));
            }

            cursor = Math.Max(cursor, end);
            if (cursor == Forever)
            {
                return free;
            }
        }

        free.Add((cursor, Forever));
        return free;
    }

    /// <summary>そのノードを、どの AGV も（仮にも）使わないか。</summary>
    public bool IsUnused(string node) => !_reservations.TryGetValue(node, out var list) || list.Count == 0;

    /// <summary>仮の予約を持っている AGV のうち、そのノードを塞いでいるもの。</summary>
    public IEnumerable<string> ProvisionalOwnersAt(string node) =>
        _reservations.TryGetValue(node, out var list) ? list.Where(r => r.Provisional).Select(r => r.Owner) : [];

    /// <summary>そのノードに止まり続ける（ずっと使う）AGV。仮の予約は入れない。</summary>
    public IEnumerable<string> StayingOwnersAt(string node) =>
        _reservations.TryGetValue(node, out var list) ? list.Where(r => !r.Provisional && r.End == Forever).Select(r => r.Owner) : [];

    /// <summary>ノードごとの、使う AGV（使い始めの順。同じ時刻なら、予約した順）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> PassingOrder() =>
        _reservations
            .Where(pair => pair.Value.Any(r => !r.Provisional))
            .ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<string>)pair.Value
                    .Where(r => !r.Provisional)
                    .OrderBy(r => r.Start) // OrderBy は安定なので、同じ時刻なら予約した順のまま
                    .Select(r => r.Owner)
                    .ToArray());
}
