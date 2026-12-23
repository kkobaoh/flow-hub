using FlowHub.PathPlanning.Contracts;

namespace FlowHub.PathPlanning.Domain;

/// <summary>
/// 行き先の側から時刻を逆にたどって、出発のノードから行き先へ着けるかを確かめる（向きと、回転にかかる時間は考えない）。
/// </summary>
/// <remarks>
/// 「着けない」は確か、「着けるかもしれない」は確かでない（向きを変える時間のせいで着けないことがある）。
/// 前からの探索（<see cref="SafeIntervalSearch"/>）は、行き先の周りが塞がれていると、行けるところをすべて調べ終えるまで着けないとわからない。
/// 行き先の側からたどれば、すぐに行き止まる。
/// </remarks>
internal static class LatestDepartures
{
    /// <summary>向きを考えなければ、<paramref name="startTime"/> に出発のノードにいて、行き先（そのあとずっと空いている時間帯）へ着けるか。</summary>
    /// <param name="freeAt">ノードの、空いている時間帯（開始の順）。</param>
    /// <param name="limit">これだけたどっても決まらなければ、確かめるのをやめる（着けるかもしれないとする）。</param>
    public static bool MayReach(
        MotionGraph graph,
        Func<int, IReadOnlyList<(long Start, long End)>> freeAt,
        AgentMotion motion,
        int start,
        int startInterval,
        long startTime,
        int goal,
        int limit)
    {
        // 時間帯ごとの、行き先に間に合うように、そのノードにいればよい一番遅い時刻。遅いほうから決めていく
        var latest = new Dictionary<(int Node, int Interval), long>();
        var queue = new PriorityQueue<(int Node, int Interval), long>();
        var incoming = graph.Incoming(motion);
        var followed = 0;
        Reach((goal, freeAt(goal).Count - 1), Occupancy.Forever);
        while (queue.TryDequeue(out var state, out var priority))
        {
            var deadline = latest[state];
            if (-priority < deadline)
            {
                continue; // より遅くてよい着き方で、すでに処理済み
            }

            if (state == (start, startInterval))
            {
                return deadline >= startTime;
            }

            if (++followed > limit)
            {
                return true;
            }

            var (enterFrom, _) = freeAt(state.Node)[state.Interval];
            foreach (var (from, duration) in incoming[state.Node])
            {
                var intervals = freeAt(from);
                for (var index = 0; index < intervals.Count; index++)
                {
                    // 動いているあいだは、出発するノードと着くノードの両方が空いていること
                    var (leaveFrom, leaveBy) = intervals[index];
                    var arriveBy = Math.Min(deadline, leaveBy);
                    var departBy = arriveBy == Occupancy.Forever ? Occupancy.Forever : arriveBy - duration;
                    if (departBy >= Math.Max(Math.Max(leaveFrom, enterFrom), startTime))
                    {
                        Reach((from, index), departBy);
                    }
                }
            }
        }

        return false;

        void Reach((int Node, int Interval) state, long time)
        {
            if (!latest.TryGetValue(state, out var known) || time > known)
            {
                latest[state] = time;
                queue.Enqueue(state, -time);
            }
        }
    }
}
