using Microsoft.Extensions.Logging.Abstractions;
using static FlowHub.LayoutSimulator.Tests.TwoAgvsRuns;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>ワークを入れて、早送りで流すテスト。</summary>
public sealed class SimulationWorkRunTests(TwoAgvsRuns shared)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ワークを流すと間隔ごとに入庫して指定しワークの搬送が終わる()
    {
        var without = await shared.CompletedAsync(120);
        var with = await CompletedAsync(TwoAgvs(120) with { Works = ExampleWorks() }, Token);

        Assert.Equal(0, without.WorksEntered);
        Assert.InRange(with.WorksEntered, 8, 14); // 10分 ± 2分ごと（置ける数は 2 なので、詰まれば待つ）
        Assert.True(with.Report.Delivered > without.Report.Delivered, $"終えた搬送は {without.Report.Delivered} 件 → {with.Report.Delivered} 件");
    }

    [Fact]
    public async Task ワークを流すとワークの数字を数える()
    {
        var summary = await CompletedAsync(TwoAgvs(180) with { Works = ExampleWorks() }, Token);

        var report = summary.Report;
        Assert.True(report.WorksIncluded);
        Assert.True(report.WorksShipped >= 5, $"出庫したワークは {report.WorksShipped} 個");
        // 2工程の加工（5分 ± 1分）と、3回の搬送があるので、入庫から出庫までは 10分より長い
        Assert.True(report.AverageLeadTime > TimeSpan.FromMinutes(10) && report.AverageLeadTime <= report.LongestLeadTime, $"平均 {report.AverageLeadTime}");
        Assert.True(report.Of(TransportKind.Work).Delivered >= report.WorksShipped * 3 - 3, $"ワークの搬送は {report.Of(TransportKind.Work).Delivered} 件");
        Assert.Equal(report.Delivered, report.Of(TransportKind.Work).Delivered + report.Of(TransportKind.Consumable).Delivered);
        Assert.True(report.FinishedWaits > 0 && report.AverageFinishedWait > TimeSpan.Zero);
        Assert.Equal(["AA0001", "BB0001"], report.WorkDeviceIdle.Keys.Order(StringComparer.Ordinal));
        Assert.All(report.WorkDeviceIdle.Values, idle => Assert.InRange(idle, TimeSpan.FromMinutes(1), report.Measured));
    }

    [Fact]
    public async Task ワークを流さなければワークの数字は数えない()
    {
        var report = (await shared.CompletedAsync(30)).Report;

        Assert.False(report.WorksIncluded);
        Assert.Empty(report.WorkDeviceIdle);
    }

    [Fact]
    public async Task 入庫したワークに指定できなければその案を失敗にしてわけを返す()
    {
        var scenario = TwoAgvs(60) with { Works = ExampleWorks() with { Designations = [new WorkDesignationSetting { Recipe = "NO-SUCH", Size = "12インチ" }] } };

        var failed = Assert.IsType<RunFailed>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, Token));

        Assert.Contains("NO-SUCH", failed.Reason, StringComparison.Ordinal);
        Assert.InRange(failed.Simulated, TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(12)); // 最初の入庫のところ
    }

    [Fact]
    public async Task ワークの設定のないローダーへ入庫するシナリオはその案を失敗にしてわけを返す()
    {
        var scenario = TwoAgvs(60) with { Works = ExampleWorks() with { Loaders = ["LD9999"] } };

        var failed = Assert.IsType<RunFailed>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, Token));

        Assert.Contains("LD9999", failed.Reason, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, failed.Simulated);
    }
}
