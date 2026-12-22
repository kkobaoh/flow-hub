using static FlowHub.LayoutSimulator.Tests.TwoAgvsRuns;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>装置が消耗品を使う動き（需要）を入れて、早送りで流すテスト。</summary>
public sealed class SimulationDemandRunTests(TwoAgvsRuns shared)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 装置が消耗品を使うと使い終わったものの回収と次の配達が続く()
    {
        // 需要がなければ、最初に届け終えたところで搬送は止まる。使う動きがあれば、使い終わるたびに回収と配達が起きる
        var without = await shared.CompletedAsync(120);
        var with = await CompletedAsync(
            TwoAgvs(120) with { Demand = new DemandSettings { UseMinutes = 10, SpreadMinutes = 2 }, Seed = 7 }, Token);

        Assert.Equal(0, without.ConsumablesUsed);
        Assert.True(with.ConsumablesUsed >= 10, $"使い終えた消耗品は {with.ConsumablesUsed} 個");
        Assert.True(with.Report.Delivered > without.Report.Delivered, $"終えた搬送は {without.Report.Delivered} 件 → {with.Report.Delivered} 件");
    }

    [Fact]
    public async Task 数える時間のぶんだけAGVの使われ方と搬送の待ち時間を数える()
    {
        var summary = await CompletedAsync(
            TwoAgvs(60) with { WarmUpMinutes = 30, Demand = new DemandSettings { UseMinutes = 10 } }, Token);

        var report = summary.Report;
        Assert.Equal(TimeSpan.FromMinutes(90), summary.Simulated);
        Assert.Equal(TimeSpan.FromMinutes(60), report.Measured);
        Assert.True(report.Delivered > 0, "届いた搬送がない");
        Assert.True(report.AverageWait > TimeSpan.Zero && report.AverageWait <= report.LongestWait);
        Assert.Equal(2, report.AgvTime.Count);
        Assert.All(report.AgvTime.Values, times => Assert.Equal(report.Measured, TimeSpan.FromTicks(times.Values.Sum(t => t.Ticks))));
        Assert.True(report.Escapes <= report.WaitCycles); // 待ちの輪の知らせ（イベント）が届いている。逃がすのは、立て直したあと
    }
}
