using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// ランダムなマップと、ランダムに塞がれた時間帯で、1台の時刻つきの経路探索を、時刻を細かく刻んだ総当たりと比べるテスト。
/// 比べるのは着く時刻だけ（途中で待つと、同じ時刻に着く経路の回転や後退が最少とは限らない。docs/domain/dispatching.md）。
/// </summary>
public class RandomSafeIntervalSearchTests
{
    private const int TripsPerMap = 5;

    /// <summary>刻み（0.2秒）。速さ（<see cref="PlanningKit.Motion"/>）と距離（800・1200・1600mm）と 90度ごとの回転なら、どの動作も、この倍数の時間がかかる。</summary>
    private const long Slot = TimeSpan.TicksPerSecond / 5;

    /// <summary>計画する時間の長さ（刻みの数）。</summary>
    private const int Horizon = 400;

    public static TheoryData<int> Seeds() => [.. RandomMap.Seeds()];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void 塞がれた時間帯を避けて総当たりと同じ時刻に着く(int seed)
    {
        var random = new Random(seed);
        var map = RandomMap.Create(seed, random.Next(2, 5), random.Next(2, 5));
        var graph = GraphOf(map.Panels, map.Lines);

        for (var count = 0; count < TripsPerMap; count++)
        {
            var busy = map.Panels.ToDictionary(p => p.Id, _ => ChooseBusy(random));
            var start = map.Panels[random.Next(map.Panels.Count)].Id;
            var line = map.Lines.First(l => l.From == start || l.To == start);
            var trip = new Trip(start, (line.Heading + (random.Next(2) * 180)) % 360, map.Panels[random.Next(map.Panels.Count)].Id, [], new HashSet<string>());

            var steps = Search(graph, busy, trip);

            var expected = EarliestArrival(map, busy, trip);
            var actual = steps is null ? "着けない" : steps.Count == 0 ? "0" : $"{steps[^1].End / (double)Slot}";
            Assert.True(
                expected == actual,
                $"総当たりの着く時刻は {expected}、探索は {actual} でした（0.2秒の刻み）。{Environment.NewLine}{trip}{Environment.NewLine}"
                + $"塞がれた時間帯：{string.Join("、", busy.Where(b => b.Value.Length > 0).Select(b => $"{b.Key}={string.Join("", b.Value)}"))}{Environment.NewLine}{map}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void ノードとつながりを渡す順を変えても同じ動作を返す(int seed)
    {
        var random = new Random(seed);
        var map = RandomMap.Create(seed, random.Next(2, 5), random.Next(2, 5));
        var graph = GraphOf(map.Panels, map.Lines);
        var (panels, lines) = (map.Panels.ToArray(), map.Lines.ToArray());
        random.Shuffle(panels);
        random.Shuffle(lines);
        var reordered = GraphOf(panels, lines);

        for (var count = 0; count < TripsPerMap; count++)
        {
            var busy = map.Panels.ToDictionary(p => p.Id, _ => ChooseBusy(random));
            var start = map.Panels[random.Next(map.Panels.Count)].Id;
            var line = map.Lines.First(l => l.From == start || l.To == start);
            var trip = new Trip(start, (line.Heading + (random.Next(2) * 180)) % 360, map.Panels[random.Next(map.Panels.Count)].Id, [], new HashSet<string>());

            var before = Describe(Search(graph, busy, trip));
            var after = Describe(Search(reordered, busy, trip));

            Assert.True(before == after, $"{before} が {after} に変わりました。{Environment.NewLine}{trip}{Environment.NewLine}{map}");

            // どこも塞がれていなければ、同じよさの経路ができやすい
            var free = map.Panels.ToDictionary(p => p.Id, _ => Array.Empty<(int From, int To)>());
            Assert.Equal(Describe(Search(graph, free, trip)), Describe(Search(reordered, free, trip)));
        }
    }

    private static string Describe(IReadOnlyList<TimedStep>? steps) => steps is null ? "着けない" : string.Join("、", steps);

    private static MotionGraph GraphOf(IEnumerable<RandomPanel> panels, IEnumerable<RandomLine> lines) =>
        new MotionGraph(new PlanningMap(
            panels.Select(p => p.Kind == RandomPanelKind.DeadEnd ? PlanningKit.DeadEnd(p.Id) : PlanningKit.Normal(p.Id)),
            lines.Select(RandomFleet.ToEdge)));

    private static IReadOnlyList<TimedStep>? Search(MotionGraph graph, Dictionary<string, (int From, int To)[]> busy, Trip trip)
    {
        var occupancy = new Occupancy();
        foreach (var (panel, slots) in busy)
        {
            foreach (var (from, to) in slots)
            {
                occupancy.Reserve(panel, new Reservation("AG9999", from * Slot, to == int.MaxValue ? Occupancy.Forever : to * Slot, Provisional: false));
            }
        }

        return SafeIntervalSearch.Search(
            graph, occupancy, ignoreProvisional: false, PlanningKit.Motion, new AgentPose(trip.Start, trip.StartHeading), 0, new AgentGoal(trip.Goal, ArrivalHeading.Any), Horizon * Slot);
    }

    /// <summary>塞がれた時間帯を 0〜3 個（重なってもよい）。ときどき、ずっと塞がれる。</summary>
    private static (int From, int To)[] ChooseBusy(Random random) =>
    [
        .. Enumerable.Range(0, random.Next(4)).Select(_ =>
        {
            var from = random.Next(0, 120);
            return (from, random.Next(15) == 0 ? int.MaxValue : from + random.Next(1, 40));
        }),
    ];

    /// <summary>刻みごとに、いられる姿勢をすべて広げて、行き先に着いてずっと止まっていられる、一番早い時刻を求める。</summary>
    private static string EarliestArrival(RandomMap map, Dictionary<string, (int From, int To)[]> busy, Trip trip)
    {
        // その刻みの間、パネルが空いているか
        bool IsFree(string panel, int from, int to) => !busy[panel].Any(b => b.From < to && from < b.To);

        var router = RandomFleet.RouterOf(map, PlanningKit.Motion);
        var moves = new Dictionary<(string, int), ExhaustiveRouter.Move[]>();
        var reachable = Enumerable.Range(0, Horizon + 1).Select(_ => new HashSet<(string Panel, int Heading)>()).ToArray();
        if (IsFree(trip.Start, 0, 1))
        {
            reachable[0].Add((trip.Start, trip.StartHeading));
        }

        for (var now = 0; now <= Horizon; now++)
        {
            foreach (var pose in reachable[now])
            {
                if (pose.Panel == trip.Goal && IsFree(pose.Panel, now, int.MaxValue))
                {
                    return $"{now}";
                }

                if (now < Horizon && IsFree(pose.Panel, now, now + 1))
                {
                    reachable[now + 1].Add(pose); // その場で待つ
                }

                if (!moves.TryGetValue(pose, out var next))
                {
                    next = [.. router.MovesFrom(pose.Panel, pose.Heading, trip)];
                    moves[pose] = next;
                }

                foreach (var move in next)
                {
                    // 動いている間は、出発したパネルと着くパネルの両方を使う
                    var end = now + (int)(move.Score.Ticks / Slot);
                    if (end <= Horizon && IsFree(pose.Panel, now, end) && IsFree(move.To, now, end))
                    {
                        reachable[end].Add((move.To, move.Heading));
                    }
                }
            }
        }

        return "着けない";
    }
}
