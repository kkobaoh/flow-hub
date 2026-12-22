namespace FlowHub.Tests.Shared;

/// <summary>ランダムなマップの上で頼む経路。</summary>
/// <param name="Avoid">避けるパネル（グラフから取り除く）。</param>
/// <param name="GoalHeadings">ゴールで向いていてほしい向き。空なら、どの向きでもよい。</param>
internal sealed record Trip(string Start, int StartHeading, string Goal, IReadOnlyList<int> GoalHeadings, IReadOnlySet<string> Avoid)
{
    public override string ToString() =>
        $"{Start}（{StartHeading}度）から {Goal}（{(GoalHeadings is [var heading] ? $"{heading}度" : "どの向きでもよい")}）へ。避けるパネル：{string.Join("、", Avoid)}";
}

/// <summary>経路のよさ。所要時間（tick）、回転の回数、後退の回数の順に比べる。</summary>
internal readonly record struct RouteScore(long Ticks, int Rotations, int Backwards)
{
    public bool IsBetterThan(RouteScore other) =>
        (Ticks, Rotations, Backwards).CompareTo((other.Ticks, other.Rotations, other.Backwards)) < 0;

    public RouteScore Plus(RouteScore step) => new(Ticks + step.Ticks, Rotations + step.Rotations, Backwards + step.Backwards);
}

/// <summary>
/// 経路探索の答え合わせのための、遅いが単純な探し方。良くなった姿勢から先を、どこも良くならなくなるまで見直す
/// （優先度つきの待ち行列、途中での打ち切りなど、本物の工夫を使わない）。
/// 本物の部品（ルーティングの RouteGraph、全台の計画の MotionGraph など）も使わず、動き方の決まり（docs/domain/traffic.md）を、マップから直に当てはめる。
/// </summary>
internal sealed class ExhaustiveRouter(RandomMap map, double forward, double backward, double rotation)
{
    /// <summary>1つの動作：着いた姿勢と、その動作のぶんの経路のよさ。</summary>
    internal readonly record struct Move(string To, int Heading, RouteScore Score);

    /// <summary>いちばんよい経路のよさ。たどり着けなければ空。</summary>
    public IReadOnlyList<RouteScore> Best(Trip trip)
    {
        var best = new Dictionary<(string Panel, int Heading), RouteScore> { [(trip.Start, trip.StartHeading)] = default };
        var pending = new Queue<(string Panel, int Heading)>(best.Keys);
        while (pending.TryDequeue(out var pose))
        {
            foreach (var move in MovesFrom(pose.Panel, pose.Heading, trip))
            {
                var score = best[pose].Plus(move.Score);
                if (!best.TryGetValue((move.To, move.Heading), out var known) || score.IsBetterThan(known))
                {
                    best[(move.To, move.Heading)] = score;
                    pending.Enqueue((move.To, move.Heading));
                }
            }
        }

        return
        [
            .. best.Where(b => b.Key.Panel == trip.Goal && (trip.GoalHeadings.Count == 0 || trip.GoalHeadings.Contains(b.Key.Heading)))
                .Select(b => b.Value)
                .OrderBy(s => (s.Ticks, s.Rotations, s.Backwards))
                .Take(1),
        ];
    }

    /// <summary>この姿勢からできる、すべての動作。</summary>
    public IEnumerable<Move> MovesFrom(string panel, int heading, Trip trip)
    {
        var here = KindOf(panel);
        var lines = map.Lines.Where(l => (l.From == panel || l.To == panel) && !trip.Avoid.Contains(l.From) && !trip.Avoid.Contains(l.To)).ToArray();

        // 回転：行き止まりの中ではできない。向く先は、ラインの向きとその逆と、ゴールの向きだけ
        if (here != RandomPanelKind.DeadEnd)
        {
            var targets = lines.SelectMany(l => new[] { l.Heading, Opposite(l.Heading) }).Concat(panel == trip.Goal ? trip.GoalHeadings : []);
            foreach (var target in targets.Distinct().Where(t => t != heading))
            {
                var turn = Math.Abs(target - heading);
                yield return new Move(panel, target, new RouteScore(Ticks(Math.Min(turn, 360 - turn) / rotation), 1, 0));
            }
        }

        foreach (var line in lines.Where(l => l.From == panel || !l.OneWay))
        {
            var (to, direction) = line.From == panel ? (line.To, line.Heading) : (line.From, Opposite(line.Heading));

            // 前進：行き止まりからは、前進では出られない
            if (direction == heading && here != RandomPanelKind.DeadEnd)
            {
                yield return new Move(to, heading, new RouteScore(Ticks(line.DistanceMm / forward), 0, 0));
            }

            // 後退：行き止まりへは、後退では入れない
            if (direction == Opposite(heading) && KindOf(to) != RandomPanelKind.DeadEnd)
            {
                yield return new Move(to, heading, new RouteScore(Ticks(line.DistanceMm / backward), 0, 1));
            }
        }
    }

    private RandomPanelKind KindOf(string panel) => map.Panels.Single(p => p.Id == panel).Kind;

    private static int Opposite(int heading) => (heading + 180) % 360;

    private static long Ticks(double seconds) => (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
}
