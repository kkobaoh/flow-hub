using FlowHub.Routing.Contracts;

namespace FlowHub.Routing.Tests;

/// <summary>
/// ランダムなマップの上で、経路探索の答えを、単純な総当たり（<see cref="ExhaustiveRouter"/>）と比べるテスト。
/// 失敗したら、文に出る種とマップを、<see cref="RoutePlannerTests"/> に固定のテストとして書き写す。
/// </summary>
public class RandomMapRouteTests
{
    private const int TripsPerMap = 20;

    private static readonly RoutePlanner Planner = new();

    public static TheoryData<int> Seeds() => [.. RandomMap.Seeds()];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 総当たりと同じよさの経路を決まりどおりの動作で返す(int seed)
    {
        var (map, motion, trips) = Scene(seed);
        var router = new ExhaustiveRouter(map, motion.ForwardSpeedMmPerSecond, motion.BackwardSpeedMmPerSecond, motion.RotationSpeedDegreesPerSecond);

        foreach (var trip in trips)
        {
            var result = Planner.Plan(Request(map, map.Lines, motion, trip));
            var context = $"{Environment.NewLine}{trip}{Environment.NewLine}速さ：{motion}{Environment.NewLine}{map}";

            if (router.Best(trip) is not [var best])
            {
                Assert.True(result.Failure == RouteFailure.NoRoute, $"たどり着けないはずなのに、{result.Failure} でした。{context}");
                continue;
            }

            Assert.True(result.Found, $"経路があるはずなのに、{result.Failure} でした。{context}");
            var actual = Replay(router, trip, result, context);
            Assert.True(actual == best, $"いちばんよい経路は {best} ですが、{actual} でした。{context}");
            Assert.True(result.Cost.Ticks == actual.Ticks, $"動作の所要時間の合計は {actual.Ticks} ですが、返った所要時間は {result.Cost.Ticks} でした。{context}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void つながりを渡す順を変えても同じ経路を返す(int seed)
    {
        var (map, motion, trips) = Scene(seed);
        var shuffled = map.Lines.ToArray();
        new Random(seed).Shuffle(shuffled);

        foreach (var trip in trips)
        {
            var original = Planner.Plan(Request(map, map.Lines, motion, trip));
            var reordered = Planner.Plan(Request(map, shuffled, motion, trip));

            Assert.True(
                (original.Failure, ScoreOf(original)) == (reordered.Failure, ScoreOf(reordered)) && original.Steps.SequenceEqual(reordered.Steps),
                $"{Describe(original)} が {Describe(reordered)} に変わりました。{Environment.NewLine}{trip}{Environment.NewLine}{map}");
        }
    }

    private static string Describe(RouteResult result) => $"{ScoreOf(result)}［{string.Join("、", result.Steps)}］";

    [Fact]
    public void ふだん試す頼みの中にたどり着けるものもたどり着けないものもいくつもある()
    {
        var results = Enumerable.Range(1, 60)
            .SelectMany(seed =>
            {
                var (map, motion, trips) = Scene(seed);
                return trips.Select(trip => Planner.Plan(Request(map, map.Lines, motion, trip)));
            })
            .ToArray();

        Assert.True(results.Count(r => r.Found && r.Steps.Count >= 3) >= 300);
        Assert.True(results.Count(r => r.Steps.OfType<MoveStep>().Any(m => m.Direction == MoveDirection.Backward)) >= 100);
        Assert.True(results.Count(r => r.Failure == RouteFailure.NoRoute) >= 100);
    }

    private static (RandomMap Map, MotionProfile Motion, IReadOnlyList<Trip> Trips) Scene(int seed)
    {
        var map = RandomMap.Create(seed);
        var random = new Random(seed);
        var motion = random.Next(3) switch
        {
            0 => new MotionProfile(500, 250, 90), // 割り切れて、所要時間の同じ経路ができやすい
            1 => new MotionProfile(500, 500, 90), // 前進と後退も同じ所要時間になり、後退の回数で決まる経路ができる
            _ => new MotionProfile(random.Next(100, 2000), random.Next(100, 2000), random.Next(10, 180)),
        };
        return (map, motion, [.. Enumerable.Range(0, TripsPerMap).Select(_ => ChooseTrip(map, random))]);
    }

    /// <summary>
    /// 出発とゴールとその向き、避けるパネルを選ぶ。たどり着けない頼み（行き止まりで逆を向く、避けるパネルでふさがる）も混ざる。
    /// </summary>
    private static Trip ChooseTrip(RandomMap map, Random random)
    {
        var start = Pick(map.Panels, random).Id;
        var goal = Pick(map.Panels, random).Id;
        HashSet<string> avoid = random.Next(3) == 0
            ? [.. map.Panels.Select(p => p.Id).Where(id => id != start && id != goal && random.Next(8) == 0)]
            : [];
        return new Trip(start, ChooseHeading(map, start, random), goal, random.Next(2) == 0 ? [] : [ChooseHeading(map, goal, random)], avoid);
    }

    /// <summary>たいていは、そのパネルのラインに沿った向き。ときどき、どのラインにも沿わない向き。</summary>
    private static int ChooseHeading(RandomMap map, string panel, Random random) =>
        random.Next(10) == 0
            ? random.Next(360)
            : (Pick([.. map.Lines.Where(l => l.From == panel || l.To == panel)], random).Heading + (random.Next(2) * 180)) % 360;

    private static T Pick<T>(IReadOnlyList<T> items, Random random) => items[random.Next(items.Count)];

    private static RouteRequest Request(RandomMap map, IEnumerable<RandomLine> lines, MotionProfile motion, Trip trip)
    {
        var graph = new RouteGraph(
            map.Panels.Where(p => !trip.Avoid.Contains(p.Id)).Select(p =>
            {
                var deadEnd = p.Kind == RandomPanelKind.DeadEnd;
                return new RouteNode(p.Id, CanRotate: !deadEnd, ForwardEntryOnly: deadEnd, BackwardExitOnly: deadEnd);
            }),
            lines.Where(l => !trip.Avoid.Contains(l.From) && !trip.Avoid.Contains(l.To)).Select(l => new RouteEdge(l.From, l.To, l.DistanceMm, l.Heading, l.OneWay)));
        return new RouteRequest(
            graph,
            new Pose(trip.Start, trip.StartHeading),
            trip.Goal,
            trip.GoalHeadings is [var heading] ? GoalHeading.Exactly(heading) : GoalHeading.Any,
            motion);
    }

    /// <summary>返った動作を出発から1つずつたどり、どれもできる動作で、頼んだ姿勢に着くことを確かめて、経路のよさを返す。</summary>
    private static RouteScore Replay(ExhaustiveRouter router, Trip trip, RouteResult result, string context)
    {
        var (panel, heading, score) = (trip.Start, trip.StartHeading, default(RouteScore));
        foreach (var step in result.Steps)
        {
            var after = step.After;
            var backwards = step is MoveStep { Direction: MoveDirection.Backward } ? 1 : 0;
            var moves = router.MovesFrom(panel, heading, trip)
                .Where(m => m.To == after.NodeId && m.Heading == after.Heading && m.Score.Backwards == backwards)
                .ToArray();
            Assert.True(moves.Length == 1, $"{panel}（{heading}度）から、この動作はできません：{step}{context}");
            (panel, heading, score) = (after.NodeId, after.Heading, score.Plus(moves[0].Score));
        }

        Assert.True(panel == trip.Goal && (trip.GoalHeadings.Count == 0 || trip.GoalHeadings.Contains(heading)), $"頼んだ姿勢でなく、{panel}（{heading}度）に着きました。{context}");
        return score;
    }

    private static RouteScore ScoreOf(RouteResult result) => new(
        result.Cost.Ticks,
        result.Steps.OfType<RotateStep>().Count(),
        result.Steps.OfType<MoveStep>().Count(m => m.Direction == MoveDirection.Backward));
}
