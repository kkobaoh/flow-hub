using FlowHub.PathPlanning.Contracts;
using FlowHub.PathPlanning.Domain;
using static FlowHub.PathPlanning.Tests.PlanningKit;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// 動作の並びの時刻と、動作のあとの姿勢と、動作の並びが使うノードの時間帯の予約のテスト。
/// </summary>
public class TimelineTests
{
    private static readonly MoveAction AToB = new(AgentDirection.Forward, "A", "B", 800);
    private static readonly MoveAction BToC = new(AgentDirection.Backward, "B", "C", 800);

    [Fact]
    public void すでに渡した動作はすぐに続けて行うものとして時刻を付ける()
    {
        var steps = Timeline.Schedule(new AgentPose("A", 0), 10, [AToB, new RotateAction("B", 90), BToC], Motion);

        var forward = Seconds(1.6).Ticks;
        var rotate = Seconds(1).Ticks;
        var backward = Seconds(3.2).Ticks;
        Assert.Equal(
            [
                new TimedStep(AToB, 10, 10 + forward),
                new TimedStep(new RotateAction("B", 90), 10 + forward, 10 + forward + rotate),
                new TimedStep(BToC, 10 + forward + rotate, 10 + forward + rotate + backward),
            ],
            steps);
    }

    [Fact]
    public void 動作がなければ時刻を付ける動作もない()
    {
        Assert.Empty(Timeline.Schedule(new AgentPose("A", 0), 0, [], Motion));
    }

    [Fact]
    public void AGVの位置からつながっていない動作は契約違反()
    {
        Assert.Throws<ArgumentException>(() => Timeline.Schedule(new AgentPose("A", 0), 0, [BToC], Motion));
        Assert.Throws<ArgumentException>(() => Timeline.Schedule(new AgentPose("A", 0), 0, [new RotateAction("B", 90)], Motion));
    }

    [Fact]
    public void 知らない動作のあとの姿勢は黙って通さず例外にする()
    {
        Assert.Throws<InvalidOperationException>(() => Timeline.After(new AgentPose("A", 0), new TimedStep(new UnknownAction(), 0, 1)));
    }

    /// <summary>計画が知らない動作（足し忘れを見つけるため）。</summary>
    private sealed record UnknownAction : AgentAction;

    [Fact]
    public void 移動のあとは行き先のノードで向きはそのまま回転のあとは回転した向き()
    {
        Assert.Equal(new AgentPose("B", 0), Timeline.After(new AgentPose("A", 0), new TimedStep(AToB, 0, 1)));
        Assert.Equal(new AgentPose("B", 90), Timeline.After(new AgentPose("B", 0), new TimedStep(new RotateAction("B", 90), 0, 1)));
    }

    [Fact]
    public void 動作の並びが使う時間帯は出発したノードを動き終わるまでと着いたノードを動き始めてから()
    {
        var occupancy = new Occupancy();

        var (node, since) = occupancy.ReserveTimeline("AG0001", "A", 5, [new TimedStep(AToB, 10, 20), new TimedStep(new RotateAction("B", 90), 20, 25), new TimedStep(BToC, 25, 40)]);

        Assert.Equal(("C", 25L), (node, since));
        Assert.Equal([(0L, 5L), (20L, Occupancy.Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
        Assert.Equal([(0L, 10L), (40L, Occupancy.Forever)], occupancy.FreeIntervals("B", ignoreProvisional: false));
        Assert.True(occupancy.IsUnused("C")); // 最後にいるノードは、呼ぶ側が予約する
    }

    [Fact]
    public void 動かない動作の並びでは何も予約せず今いるノードと時刻を返す()
    {
        var occupancy = new Occupancy();

        var (node, since) = occupancy.ReserveTimeline("AG0001", "A", 5, [new TimedStep(new RotateAction("A", 90), 10, 20)]);

        Assert.Equal(("A", 5L), (node, since));
        Assert.True(occupancy.IsUnused("A"));
    }
}
