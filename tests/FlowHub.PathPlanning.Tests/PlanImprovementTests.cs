using FlowHub.PathPlanning.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 計画の改善（順番を入れ替えて、必要時刻に対する遅れの合計、同じなら到着時刻の合計を縮める）のテスト。
/// </summary>
/// <remarks>
/// 十字路：N2 →(180度) N →(180度) M →(180度) S と、E →(270度) M →(270度) W。
/// AG0001 は N2 から S へ（M まで2枚）、AG0002 は E から W へ（M まで1枚）。800mm 進むのに 1.6秒。
/// 決めた順番（AG0001 が先）なら、到着は AG0001 が 4.8秒、AG0002 が 8.0秒（合計 12.8秒）。
/// 入れ替える（AG0002 が先）と、AG0002 が 3.2秒、AG0001 が 6.4秒（合計 9.6秒）。
/// </remarks>
public class PlanImprovementTests
{
    private static readonly PlanningMap Crossroads = new(
        [Normal("N2"), Normal("N"), Normal("M"), Normal("S"), Normal("E"), Normal("W")],
        [Edge("N2", "N", 180), Edge("N", "M", 180), Edge("M", "S", 180), Edge("E", "M", 270), Edge("M", "W", 270)]);

    private static PlanningAgent Agent(string id, string node, int heading, string goal, double? dueSeconds) =>
        new(id, new AgentPose(node, heading), Motion, new AgentGoal(goal, ArrivalHeading.Any), Committed: [], Movable: false)
        {
            Due = dueSeconds is { } seconds ? DueTime.In(TimeSpan.FromSeconds(seconds)) : DueTime.None,
        };

    /// <summary>十字路で、改善にかける時間を決めて計画を立てる。</summary>
    private static PlanningResult Plan(TimeSpan budget, params PlanningAgent[] agents) =>
        PlanningKit.Plan(Crossroads, agents, budget: budget);

    private static readonly TimeSpan Enough = TimeSpan.FromMinutes(1);

    [Fact]
    public void 遅れが増えないなら到着時刻の合計が小さくなるように順番を入れ替える()
    {
        var result = Plan(Enough, Agent("AG0001", "N2", 180, "S", dueSeconds: 100), Agent("AG0002", "E", 270, "W", dueSeconds: 100));

        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 入れ替えると遅れの合計が増えるなら入れ替えない()
    {
        // AG0001 は 4.8秒までに必要。入れ替えると 6.4秒になって遅れる
        var result = Plan(Enough, Agent("AG0001", "N2", 180, "S", dueSeconds: 4.8), Agent("AG0002", "E", 270, "W", dueSeconds: 100));

        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 遅れの合計が減るなら必要時刻が早いAGVよりあとに回すこともある()
    {
        // 決めた順番では、AG0002 が 8.0秒で着き、5秒の必要時刻に 3秒遅れる。
        // 入れ替えると、AG0002 は 3.2秒で間に合い、AG0001 は 6.4秒で、6秒の必要時刻に 0.4秒遅れる。遅れの合計が減る
        var result = Plan(Enough, Agent("AG0001", "N2", 180, "S", dueSeconds: 6), Agent("AG0002", "E", 270, "W", dueSeconds: 5));

        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 必要時刻のない移動は到着時刻の合計で比べる()
    {
        var result = Plan(Enough, Agent("AG0001", "N2", 180, "S", dueSeconds: null), Agent("AG0002", "E", 270, "W", dueSeconds: null));

        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 改善にかける時間が0なら入れ替えない()
    {
        var result = Plan(TimeSpan.Zero, Agent("AG0001", "N2", 180, "S", dueSeconds: 100), Agent("AG0002", "E", 270, "W", dueSeconds: 100));

        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 順番を保つ印のあるAGVは入れ替えない()
    {
        // 入れ替えれば到着時刻の合計が縮むが、AG0001 は順番を保つ（マニュアルで行き先を指定した AGV など）
        var keep = Agent("AG0001", "N2", 180, "S", dueSeconds: 100) with { KeepOrder = true };

        var result = Plan(Enough, keep, Agent("AG0002", "E", 270, "W", dueSeconds: 100));

        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["M"]);
    }

    [Fact]
    public void 入れ替えても結果の並びは頼みの並び順のまま()
    {
        var result = Plan(Enough, Agent("AG0001", "N2", 180, "S", dueSeconds: 100), Agent("AG0002", "E", 270, "W", dueSeconds: 100));

        Assert.Equal(["AG0001", "AG0002"], result.Plans.Select(p => p.AgentId));
    }

    // ---- 時間の上限 ----

    /// <summary>経過時間を測るたびに、決まった時間だけ進む時計（改善の途中で、時間の上限が来る場面を作る）。</summary>
    private sealed class SteppingClock(TimeSpan step) : FakeTimeProvider
    {
        public override long GetTimestamp()
        {
            var timestamp = base.GetTimestamp();
            Advance(step);
            return timestamp;
        }
    }

    /// <summary>離れた十字路を2つ並べたマップ（1つめのノードは頭に a、2つめは b）。どちらの十字路でも、入れ替えると到着時刻の合計が縮む。</summary>
    private static readonly PlanningMap TwoCrossroads = new(
        [.. new[] { "a", "b" }.SelectMany(p => new[] { "N2", "N", "M", "S", "E", "W" }.Select(id => Normal(p + id)))],
        [.. new[] { "a", "b" }.SelectMany(p => new[] { Edge(p + "N2", p + "N", 180), Edge(p + "N", p + "M", 180), Edge(p + "M", p + "S", 180), Edge(p + "E", p + "M", 270), Edge(p + "M", p + "W", 270) })]);

    private static PlanningAgent[] TwoCrossroadsAgents() =>
    [
        Agent("AG0001", "aN2", 180, "aS", dueSeconds: 100),
        Agent("AG0002", "aE", 270, "aW", dueSeconds: 100),
        Agent("AG0003", "bN2", 180, "bS", dueSeconds: 100),
        Agent("AG0004", "bE", 270, "bW", dueSeconds: 100),
    ];

    [Fact]
    public void 時間の上限が来たら改善を途中で止めそれまでの最良の計画を返す()
    {
        // 経過時間を測るたびに 1秒進む。上限の 3秒は、1つめの入れ替え（1つめの十字路）を試したあと、3つめ（2つめの十字路）を試す前に来る
        var result = PlanningKit.Plan(TwoCrossroads, TwoCrossroadsAgents(), budget: TimeSpan.FromSeconds(3), clock: new SteppingClock(TimeSpan.FromSeconds(1)));

        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["aM"]); // 上限の前に入れ替えたものは、採用したまま
        Assert.Equal(["AG0003", "AG0004"], result.PassingOrder["bM"]); // 上限のあとは、試さない
        Assert.All(result.Plans, plan => Assert.Equal(PlanStatus.Planned, plan.Status));
    }

    [Fact]
    public void 時間の上限が来なければ後ろの入れ替えまで試す()
    {
        var result = PlanningKit.Plan(TwoCrossroads, TwoCrossroadsAgents(), budget: Enough, clock: new SteppingClock(TimeSpan.FromSeconds(1)));

        Assert.Equal(["AG0002", "AG0001"], result.PassingOrder["aM"]);
        Assert.Equal(["AG0004", "AG0003"], result.PassingOrder["bM"]);
    }

    [Fact]
    public void はじめから時間の上限を過ぎていれば入れ替えない()
    {
        var result = PlanningKit.Plan(TwoCrossroads, TwoCrossroadsAgents(), budget: TimeSpan.FromSeconds(1), clock: new SteppingClock(TimeSpan.FromSeconds(1)));

        Assert.Equal(["AG0001", "AG0002"], result.PassingOrder["aM"]);
        Assert.Equal(["AG0003", "AG0004"], result.PassingOrder["bM"]);
    }
}
