using Microsoft.Extensions.Logging.Abstractions;
using static FlowHub.LayoutSimulator.Tests.TwoAgvsRuns;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>初期データの構成を早送りで流すテスト（搬送が終わる、使わないステーション、失敗の扱い）。装置が使う動きは <see cref="SimulationDemandRunTests"/>、ワークは <see cref="SimulationWorkRunTests"/>、同じ結果になることは <see cref="SimulationRepeatTests"/>（時間がかかるので、並べて流せるようにクラスを分ける）。</summary>
public sealed class SimulationRunTests(TwoAgvsRuns shared)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 初期データの構成でAGV2台を早送りで流すと搬送が終わる()
    {
        var summary = await shared.CompletedAsync(30);

        Assert.Equal(TimeSpan.FromMinutes(30), summary.Simulated);
        Assert.True(summary.Report.Delivered >= 3, $"終えた搬送は {summary.Report.Delivered} 件");
    }

    [Fact]
    public async Task 案で使わないステーションを外すとそのステーションからは届かない()
    {
        // 初期データの ST0001（ドリル）を外すと、ドリルを出すステーションがなくなり、装置へ届ける搬送ができない
        var all = await shared.CompletedAsync(30);
        var without = await CompletedAsync(TwoAgvs(30) with { Stations = new OnlyStations(["ST0002"]) }, Token);

        Assert.True(without.Report.Delivered < all.Report.Delivered, $"届いた搬送は {all.Report.Delivered} 件 → {without.Report.Delivered} 件");
    }

    [Fact]
    public async Task システムがエラーのログを出したらその案を止めて数字を出さずわけを返す()
    {
        var watch = new ErrorWatch();
        watch.Record("FlowHub.Api.Composition.FlowHubSystem", "操作のあとの処理に失敗しました。");

        var outcome = await SimulationRun.RunAsync(TwoAgvs(30), NullLoggerFactory.Instance, watch, growth: null, Token);

        var failed = Assert.IsType<RunFailed>(outcome);
        Assert.Equal("初期データ・2台", failed.Name);
        Assert.Equal(TimeSpan.Zero, failed.Simulated);
        Assert.Contains("操作のあとの処理に失敗しました。", failed.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ない場所", 270)]
    [InlineData("SB2", 270)] // 行き止まりなので、入ってくる向き（90度）でなければ断る
    public async Task AGVを置けないパネルや向きならその案を失敗にしてどのAGVかを出す(string panel, int heading)
    {
        var misplaced = TwoAgvs(10) with { Agvs = [new AgvPlacement("AG0001", "SB", 270), new AgvPlacement("AG0002", panel, heading)] };

        var failed = Assert.IsType<RunFailed>(await SimulationRun.RunAsync(misplaced, NullLoggerFactory.Instance, Token));

        Assert.Equal(TimeSpan.Zero, failed.Simulated);
        Assert.Contains($"AG0002 をパネル {panel} に置けませんでした", failed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 置いたAGVがなければ搬送は終わらない()
    {
        var summary = await CompletedAsync(TwoAgvs(10) with { Agvs = [] }, Token);

        Assert.Equal(0, summary.Report.Delivered);
    }
}
