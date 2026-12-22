using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 区間の番号（動作コマンドの番号）は、直近の決めた数（1000 個）だけ覚えることのテスト（docs/domain/traffic.md「動作コマンドの受信の確認」。2026-12-11 に決定）。
/// それより古い番号の完了の通知は「古い通知」として捨てる（ログだけ）。覚えている範囲の中では、動作コマンドの番号かで分ける扱いを変えない。
/// </summary>
public class MotionNumberMemoryTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");

    /// <summary>A で向きを変えるだけの区間を、走らせて終えるまでを繰り返す（位置リセットは番号 1、区間は 2 から順に）。</summary>
    private static AgvTravel TurnedTimes(int times, int kept)
    {
        var travel = new AgvTravel(Agv1, new PanelReservations(), motionNumbersKept: kept);
        travel.ResetPosition(new Pose("A", 0));
        travel.OnCommandRequest(-1);
        travel.OnPositionResetCompleted(1);
        for (var i = 0; i < times; i++)
        {
            var from = travel.Position!.Heading;
            var to = (from + 90) % 360;
            travel.SetRouteAndDispatch(TravelSectionBuilder.Build(travel.Position, [new RotateStep("A", to, new Pose("A", to))]));
            var motion = travel.OnCommandRequest(i + 1).OfType<MotionCommand>().Single();
            Assert.Equal(NotificationOutcome.Accepted, travel.OnRotationCompleted(motion.Number, to));
        }

        return travel;
    }

    [Fact]
    public void 既定では区間の番号を1000個覚える()
    {
        Assert.Equal(1000, new AgvTravel(Agv1, new PanelReservations()).MotionNumbersKept);
    }

    [Fact]
    public void 覚えている数より古い区間の番号の完了は古い通知として捨てる()
    {
        var travel = TurnedTimes(3, kept: 2); // 区間 2、3、4。2 は忘れた

        Assert.Equal(NotificationOutcome.IgnoredStale, travel.OnRotationCompleted(2, 90));
        Assert.Equal(NotificationOutcome.IgnoredStale, travel.OnRotationCompleted(1, 90)); // 忘れた番号より前の番号も古い
    }

    [Fact]
    public void 覚えている区間の番号の終えた完了はこれまでどおり重なりとして捨てる()
    {
        var travel = TurnedTimes(3, kept: 2);

        Assert.Equal(NotificationOutcome.IgnoredDuplicate, travel.OnRotationCompleted(3, 180));
    }

    [Fact]
    public void 覚えている範囲の中の区間でない番号はこれまでどおり受け付けない()
    {
        var travel = TurnedTimes(3, kept: 2);
        travel.EmergencyStop(); // 番号 5（動作コマンドではない）

        Assert.Equal(NotificationOutcome.Rejected, travel.OnRotationCompleted(5, 0));
    }

    [Fact]
    public void 忘れていなければ区間でない古い番号はこれまでどおり受け付けない()
    {
        var travel = TurnedTimes(3, kept: 1000);

        Assert.Equal(NotificationOutcome.Rejected, travel.OnRotationCompleted(1, 0)); // 位置リセットの番号
    }
}
