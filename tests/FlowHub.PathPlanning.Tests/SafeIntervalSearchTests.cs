using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 1台の、時刻つきの経路探索のテスト（先の AGV の使う時間帯を避け、必要ならその場で待ってから進む）。
/// </summary>
/// <remarks>
/// A →(0度) B →(0度) C の一本道。AGV は A に北（0度）向きでいて、C へ行く。800mm 進むのに 1.6秒。
/// </remarks>
public class SafeIntervalSearchTests
{
    private static readonly MotionGraph Line = new(new PlanningMap([Normal("A"), Normal("B"), Normal("C")], [Edge("A", "B", 0), Edge("B", "C", 0)]));

    private static readonly MoveAction AToB = new(AgentDirection.Forward, "A", "B", 800);

    private static readonly MoveAction BToC = new(AgentDirection.Forward, "B", "C", 800);

    private static long Ticks(double seconds) => Seconds(seconds).Ticks;

    private static IReadOnlyList<TimedStep>? Search(Occupancy occupancy, bool ignoreProvisional = false, double startSeconds = 0, double horizonSeconds = 600) =>
        SafeIntervalSearch.Search(
            Line,
            occupancy,
            ignoreProvisional,
            Motion,
            new AgentPose("A", 0),
            Ticks(startSeconds),
            new AgentGoal("C", ArrivalHeading.Any),
            Ticks(horizonSeconds));

    private static Occupancy Reserved(string node, double startSeconds, double? endSeconds, bool provisional = false)
    {
        var occupancy = new Occupancy();
        occupancy.Reserve(node, new Reservation("AG0009", Ticks(startSeconds), endSeconds is { } end ? Ticks(end) : Occupancy.Forever, provisional));
        return occupancy;
    }

    [Fact]
    public void だれも使っていなければ待たずに進む()
    {
        var steps = Search(new Occupancy());

        Assert.Equal([new TimedStep(AToB, Ticks(0), Ticks(1.6)), new TimedStep(BToC, Ticks(1.6), Ticks(3.2))], steps);
    }

    [Fact]
    public void 始める時刻から動作の時刻を数える()
    {
        var steps = Search(new Occupancy(), startSeconds: 10);

        Assert.Equal([new TimedStep(AToB, Ticks(10), Ticks(11.6)), new TimedStep(BToC, Ticks(11.6), Ticks(13.2))], steps);
    }

    [Fact]
    public void 先のノードが使われているあいだはその場で待ってから進む()
    {
        // B は 5秒まで使われている。A で 5秒まで待ってから出る（動いているあいだは、出たノードと着くノードの両方を使う）
        var steps = Search(Reserved("B", 0, 5));

        Assert.Equal([new TimedStep(AToB, Ticks(5), Ticks(6.6)), new TimedStep(BToC, Ticks(6.6), Ticks(8.2))], steps);
    }

    [Fact]
    public void 先のノードが使われる前に通り抜けられるなら待たない()
    {
        // B は 3.2秒から使われる。それまでに B を出て C に着き終える（ちょうど接するのはよい）
        var steps = Search(Reserved("B", 3.2, 10));

        Assert.Equal([new TimedStep(AToB, Ticks(0), Ticks(1.6)), new TimedStep(BToC, Ticks(1.6), Ticks(3.2))], steps);
    }

    [Fact]
    public void 先のノードが使われる前に通り抜けられないなら使い終わるまで待つ()
    {
        // B は 3秒から 10秒まで使われる。B に着いても、C へ着き終える（3.2秒）前に B を明け渡せない。A で待って、10秒に出る
        var steps = Search(Reserved("B", 3, 10));

        Assert.Equal([new TimedStep(AToB, Ticks(10), Ticks(11.6)), new TimedStep(BToC, Ticks(11.6), Ticks(13.2))], steps);
    }

    [Fact]
    public void 行き先があとで使われるならそのあとずっと止まっていられる時刻に着く()
    {
        // C は 20秒から 30秒まで使われる。その前に着くと止まり続けられないので、手前の B で待って、30秒に出る
        var steps = Search(Reserved("C", 20, 30));

        Assert.Equal([new TimedStep(AToB, Ticks(0), Ticks(1.6)), new TimedStep(BToC, Ticks(30), Ticks(31.6))], steps);
    }

    [Fact]
    public void 今いるノードを明け渡す時刻までに先が空かなければ経路なし()
    {
        // A は 3秒から別の AGV が使う。B が空くのは 5秒なので、待っていられない
        var occupancy = Reserved("B", 0, 5);
        occupancy.Reserve("A", new Reservation("AG0008", Ticks(3), Occupancy.Forever, Provisional: false));

        Assert.Null(Search(occupancy));
    }

    [Fact]
    public void 先のノードがずっと使われていれば経路なし()
    {
        Assert.Null(Search(Reserved("B", 0, null)));
    }

    [Fact]
    public void 計画する時間の長さを越える待ちはしない()
    {
        // B が空くのは 5秒。C に着くのは 8.2秒で、8秒の長さを越える
        Assert.Null(Search(Reserved("B", 0, 5), horizonSeconds: 8));
        Assert.NotNull(Search(Reserved("B", 0, 5), horizonSeconds: 8.2));
    }

    [Fact]
    public void 始める時刻に今いるノードが使われていれば経路なし()
    {
        Assert.Null(Search(Reserved("A", 0, 5)));
    }

    [Fact]
    public void 仮の予約は無視するときだけないものとして進む()
    {
        var occupancy = Reserved("B", 0, null, provisional: true);

        Assert.Null(Search(occupancy, ignoreProvisional: false));
        Assert.Equal([new TimedStep(AToB, Ticks(0), Ticks(1.6)), new TimedStep(BToC, Ticks(1.6), Ticks(3.2))], Search(occupancy, ignoreProvisional: true));
    }

    [Fact]
    public void 行き先をほかのAGVがずっと使うなら途中が空いていても行けない() => Assert.Null(Search(Reserved("C", 100, endSeconds: null)));

    [Fact]
    public void いくつもの行き先は近い順に見つかり止まり続けられないものと着けないものは入らない()
    {
        var near = SafeIntervalSearch.Nearest(Line, new Occupancy(), Motion, new AgentPose("A", 0), 0, new HashSet<string> { "C", "B", "マップにない" }, Ticks(600));
        Assert.Equal([("B", Ticks(1.6)), ("C", Ticks(3.2))], near.Select(found => (found.Node, found.Arrival)));

        var reserved = SafeIntervalSearch.Nearest(Line, Reserved("B", 100, endSeconds: null), Motion, new AgentPose("A", 0), 0, new HashSet<string> { "C", "B" }, Ticks(600));
        Assert.Equal(["C"], reserved.Select(found => found.Node));
    }

    [Theory]
    [InlineData("B", "C")]
    [InlineData("C", "B")]
    public void 時間も回転も後退も同じ経路がいくつかあればノードのIDの早いほうを通る(string first, string second)
    {
        // A から D へ、B を通っても C を通っても同じ（どちらも同じ向きに2回進む）
        var graph = new MotionGraph(new PlanningMap(
            [PlanningKit.Normal("A"), PlanningKit.Normal(first), PlanningKit.Normal(second), PlanningKit.Normal("D")],
            [PlanningKit.Edge("A", first, 0), PlanningKit.Edge(first, "D", 0), PlanningKit.Edge("A", second, 0), PlanningKit.Edge(second, "D", 0)]));

        var steps = SafeIntervalSearch.Search(
            graph, new Occupancy(), ignoreProvisional: false, PlanningKit.Motion, new AgentPose("A", 0), 0, new AgentGoal("D", ArrivalHeading.Any), TimeSpan.FromMinutes(10).Ticks);

        Assert.Equal(["B", "D"], steps!.Select(step => step.Action).OfType<MoveAction>().Select(move => move.To));
    }
}
