using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// コネクテッドの先回りの判断の表（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）：寄せ始める時刻、寄せるか寄せないか、やめるか。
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
        bool running = true,
        int? nextCheckSecondsBeforeExpected = null,
        HostPrepositionBasis? basis = null) =>
        new(
            Expected.AddSeconds(-secondsBeforeExpected),
            basis ?? HostPrepositionBasis.Forecast(Expected),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromSeconds(10),
            approaching,
            Expected.AddSeconds(-(nextCheckSecondsBeforeExpected ?? 100_000)),
            pickupRequested,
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
    public void もう寄せる先にいるAGVは動く時間を待たずに寄せ終えた先回りとして覚える()
    {
        // 動く時間が 0：AGV が、もう装置の受け渡しパネル（か、その手前のパネル）にいる。動かさないので、早すぎることがない（2026-12-15 に決定）
        var approach = Assert.IsType<HostPrepositionDecision.Approach>(HostPrepositionRules.Decide(Facts(3600, HostApproachTravel.Takes(TimeSpan.Zero))));

        Assert.Contains("動かさず", approach.Why, StringComparison.Ordinal);
        Assert.Equal(HostPrepositionEndReason.ExpectedTimePassed, EndOf(Facts(0, HostApproachTravel.Takes(TimeSpan.Zero)))); // 見込みの時刻からは、今までどおり寄せない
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
        Assert.Equal(Expected.AddMinutes(5), HoldOf(Facts(-299, approaching: true))); // 加工が終わっても、頼みが来るまで待つ（見込みの時刻から数える）
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(Facts(-300, approaching: true))); // ちょうど 5 分で、やめる
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(Facts(-301, approaching: true)));
    }

    // ---- 「加工が終わった」の知らせで寄せる（見込みより早く終わって、まだ寄せていなかった。見積もれない装置）。加工が終わったのは 9:50 ----

    private static readonly HostPrepositionBasis FinishedAt950 = HostPrepositionBasis.Finished(Expected.AddMinutes(-10));

    /// <summary>加工が終わってから <paramref name="secondsAfterFinished"/> 秒たったときの様子（もとは、加工が終わった知らせ）。</summary>
    private static HostPrepositionFacts AfterFinished(
        int secondsAfterFinished, HostApproachTravel? travel = null, bool approaching = false, bool pickupRequested = false, bool running = true) =>
        Facts(600 - secondsAfterFinished, travel, approaching, pickupRequested, running, basis: FinishedAt950);

    [Fact]
    public void 加工が終わった知らせで寄せるときは動く時間を待たずにすぐ寄せる()
    {
        Assert.IsType<HostPrepositionDecision.AskTravel>(HostPrepositionRules.Decide(AfterFinished(0)));
        var approach = Assert.IsType<HostPrepositionDecision.Approach>(HostPrepositionRules.Decide(AfterFinished(0, HostApproachTravel.Takes(TimeSpan.FromSeconds(60)))));
        Assert.Contains("加工が終わった", approach.Why, StringComparison.Ordinal);
        Assert.Equal(HostPrepositionEndReason.NoSpot, EndOf(AfterFinished(0, HostApproachTravel.NoSpot)));
    }

    [Fact]
    public void 加工が終わった知らせで寄せるときに寄せられるAGVがいなければやめる時刻までは見直す()
    {
        Assert.Equal(Expected.AddMinutes(-10).AddSeconds(10), HoldOf(AfterFinished(0, HostApproachTravel.NoAgv)));
        Assert.Equal(Expected.AddMinutes(-5), HoldOf(AfterFinished(295, HostApproachTravel.NoAgv))); // やめる時刻（終わった時刻 ＋ 5 分）より先へは延ばさない
        Assert.IsType<HostPrepositionDecision.Approach>(HostPrepositionRules.Decide(AfterFinished(299, HostApproachTravel.Takes(TimeSpan.FromSeconds(60)))));
        Assert.Equal(HostPrepositionEndReason.GiveUpTimePassed, EndOf(AfterFinished(300, HostApproachTravel.Takes(TimeSpan.FromSeconds(60))))); // ちょうどやめる時刻からは、寄せない
        Assert.Equal(HostPrepositionEndReason.GiveUpTimePassed, EndOf(AfterFinished(301)));
    }

    [Fact]
    public void 加工が終わった知らせで寄せたあとは終わった時刻から決まった時間過ぎたらやめる()
    {
        Assert.Equal(Expected.AddMinutes(-5), HoldOf(AfterFinished(30, approaching: true)));
        Assert.Equal(Expected.AddMinutes(-5), HoldOf(AfterFinished(299, approaching: true)));
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(AfterFinished(300, approaching: true))); // ちょうど 5 分で、やめる
        Assert.Equal(HostPrepositionEndReason.Served, EndOf(AfterFinished(30, approaching: true, pickupRequested: true)));
        Assert.Equal(HostPrepositionEndReason.OperationStopped, EndOf(AfterFinished(30, approaching: true, running: false)));
    }

    [Fact]
    public void やめる時刻は見積もりで寄せたら見込みの時刻から加工が終わった知らせで寄せたら終わった時刻から数える()
    {
        Assert.Equal(Expected.AddMinutes(5), HostPrepositionRules.GiveUpAt(HostPrepositionBasis.Forecast(Expected), TimeSpan.FromMinutes(5)));
        Assert.Equal(Expected.AddMinutes(-5), HostPrepositionRules.GiveUpAt(FinishedAt950, TimeSpan.FromMinutes(5)));
    }

    /// <summary>「加工が終わった」の知らせが来たときに、寄せるか（表）。</summary>
    [Theory]
    [InlineData(false, true, "None", false, "Approach")] // 積む頼みがなく、先回りの AGV もいない：寄せる
    [InlineData(true, true, "None", false, "Leave")] // その装置から積む頼みが、もうある
    [InlineData(false, true, "ForOtherWork", false, "Leave")] // ほかのワークのための先回りの AGV がいる（そのまま待つ）
    [InlineData(false, true, "ForThisWork", false, "Recount")] // そのワークのために、もう寄せている：やめる時刻を、終わった時刻から数え直す
    [InlineData(false, true, "ForThisWork", true, "Recount")]
    [InlineData(true, true, "ForThisWork", false, "Leave")] // 積む頼みがもうあれば、先回りは役目を終える（数え直さない）
    [InlineData(false, false, "None", false, "Leave")] // 運転が停止
    [InlineData(false, true, "None", true, "Leave")] // その加工の先回りを、やり直さないわけでやめていた
    [InlineData(true, false, "ForOtherWork", true, "Leave")]
    public void 加工が終わった知らせが来たとき積む頼みも先回りのAGVもなければ寄せそのワークのために寄せていれば数え直す(
        bool pickupRequested, bool running, string approaching, bool barred, string expected)
    {
        var decision = HostPrepositionRules.DecideOnFinished(new HostFinishedFacts(pickupRequested, running, Enum.Parse<HostFinishedApproach>(approaching), barred));

        Assert.Equal(expected, decision.GetType().Name);
        Assert.False(string.IsNullOrWhiteSpace(decision.Why));
    }

    [Fact]
    public void 見積もりで寄せたあとに加工が終わったら先回りのもとを替えて終わった時刻から決まった時間でやめる()
    {
        // 見込みは 10:00、決まった時間は 5 分。寄せたあと、9:50 に「加工が終わった」が来た：もとを替えると、やめるのは 9:55（見込みからなら 10:05）
        Assert.Equal(Expected.AddMinutes(5), HoldOf(Facts(600, approaching: true)));
        Assert.Equal(Expected.AddMinutes(-5), HoldOf(AfterFinished(0, approaching: true)));
        Assert.Equal(HostPrepositionEndReason.GaveUp, EndOf(AfterFinished(300, approaching: true)));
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
