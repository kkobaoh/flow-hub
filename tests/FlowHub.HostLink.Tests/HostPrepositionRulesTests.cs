using FlowHub.HostLink.Domain;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// コネクテッドの先回りの判断の表（docs/domain.md「コネクテッドの中身」の「先回り」）：寄せ始める時刻、寄せるか寄せないか、やめるか。
/// 加工が終わる見込みは 10:00、やめるまでは 5 分、見直す間隔は 10 秒。
/// </summary>
public sealed class HostPrepositionRulesTests
{
    private static readonly DateTimeOffset Expected = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static HostPrepositionFacts Facts(
        int secondsBeforeExpected,
        HostApproachTravel? travel = null,
        bool approaching = false,
        bool pickupRequested = false,
        bool finished = false,
        bool running = true,
        int? nextCheckSecondsBeforeExpected = null) =>
        new(
            Expected.AddSeconds(-secondsBeforeExpected),
            Expected,
            TimeSpan.FromMinutes(5),
            TimeSpan.FromSeconds(10),
            approaching,
            Expected.AddSeconds(-(nextCheckSecondsBeforeExpected ?? 100_000)),
            pickupRequested,
            finished,
            running,
            travel ?? HostApproachTravel.NotAsked);

    private static HostPrepositionEndReason EndOf(HostPrepositionFacts facts) => Assert.IsType<HostPrepositionDecision.End>(HostPrepositionRules.Decide(facts)).Reason;

    private static DateTimeOffset HoldOf(HostPrepositionFacts facts) => Assert.IsType<HostPrepositionDecision.Hold>(HostPrepositionRules.Decide(facts)).Until;

    [Fact]
    public void 寄せ始めるのは見込みの時刻からAGVが動く時間ぶん前()
    {
        var travel = HostApproachTravel.Takes(TimeSpan.FromSeconds(60));

        Assert.Equal(Expected.AddSeconds(-110), HoldOf(Facts(120, travel))); // まだ早い：10 秒後に、もう一度見積もる
        Assert.Equal(Expected.AddSeconds(-60), HoldOf(Facts(65, travel))); // 寄せ始める時刻まで待つ
        var approach = Assert.IsType<HostPrepositionDecision.Approach>(HostPrepositionRules.Decide(Facts(60, travel))); // ちょうどその時刻なら、寄せる
        Assert.Contains("60", approach.Why, StringComparison.Ordinal);
        Assert.IsType<HostPrepositionDecision.Approach>(HostPrepositionRules.Decide(Facts(30, travel))); // 動く時間が足りなくても、見込みの時刻までは寄せる
    }

    [Fact]
    public void まだ見積もっていなければ配車に動く時間を聞く()
    {
        Assert.IsType<HostPrepositionDecision.AskTravel>(HostPrepositionRules.Decide(Facts(120)));
        Assert.Equal(Expected.AddSeconds(-100), HoldOf(Facts(120, nextCheckSecondsBeforeExpected: 100))); // 次に見直す時刻までは、聞かない
    }

    [Fact]
    public void 寄せられるAGVがいなければ見込みの時刻までは見直す()
    {
        Assert.Equal(Expected.AddSeconds(-50), HoldOf(Facts(60, HostApproachTravel.NoAgv)));
        Assert.Equal(Expected, HoldOf(Facts(5, HostApproachTravel.NoAgv))); // 見込みの時刻より先へは延ばさない
        Assert.Equal(HostPrepositionEndReason.ExpectedTimePassed, EndOf(Facts(0, HostApproachTravel.NoAgv))); // ちょうど見込みの時刻で、あきらめる
        Assert.Equal(HostPrepositionEndReason.ExpectedTimePassed, EndOf(Facts(-1)));
    }

    [Fact]
    public void 寄せる先を選べなければ先回りしない()
    {
        Assert.Equal(HostPrepositionEndReason.NoSpot, EndOf(Facts(60, HostApproachTravel.NoSpot)));
    }

    [Fact]
    public void その装置から積む頼みがあれば寄せる前でも寄せたあとでも役目を終える()
    {
        Assert.Equal(HostPrepositionEndReason.Served, EndOf(Facts(60, HostApproachTravel.Takes(TimeSpan.FromSeconds(60)), pickupRequested: true)));
        Assert.Equal(HostPrepositionEndReason.Served, EndOf(Facts(-30, approaching: true, pickupRequested: true)));
        Assert.Equal(HostPrepositionEndReason.Served, EndOf(Facts(-30, approaching: true, pickupRequested: true, running: false))); // 頼みが先
    }

    [Fact]
    public void 運転が停止なら寄せる前でも寄せたあとでもやめる()
    {
        Assert.Equal(HostPrepositionEndReason.OperationStopped, EndOf(Facts(60, running: false)));
        Assert.Equal(HostPrepositionEndReason.OperationStopped, EndOf(Facts(60, approaching: true, running: false)));
    }

    [Fact]
    public void 寄せたあとは見込みの時刻を決まった時間過ぎるまで待ち過ぎたらやめる()
    {
        Assert.Equal(Expected.AddMinutes(5), HoldOf(Facts(30, approaching: true)));
        Assert.Equal(Expected.AddMinutes(5), HoldOf(Facts(-299, approaching: true, finished: true))); // 加工が終わっても、頼みが来るまで待つ
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(Facts(-300, approaching: true))); // ちょうど 5 分で、やめる
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(Facts(-301, approaching: true, finished: true)));
    }

    [Fact]
    public void 寄せる前に加工が終わったら寄せない()
    {
        Assert.Equal(HostPrepositionEndReason.FinishedBeforeApproach, EndOf(Facts(120, HostApproachTravel.Takes(TimeSpan.FromSeconds(200)), finished: true)));
    }

    [Fact]
    public void 判断にはわけを添える()
    {
        Assert.All(
            new[]
            {
                HostPrepositionRules.Decide(Facts(60, HostApproachTravel.NoAgv)),
                HostPrepositionRules.Decide(Facts(60, HostApproachTravel.NoSpot)),
                HostPrepositionRules.Decide(Facts(60, HostApproachTravel.Takes(TimeSpan.FromSeconds(60)))),
                HostPrepositionRules.Decide(Facts(-300, approaching: true)),
                HostPrepositionRules.Decide(Facts(60, pickupRequested: true)),
            },
            decision => Assert.False(string.IsNullOrWhiteSpace(decision.Why)));
    }
}
