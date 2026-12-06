using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

public sealed class SimulationRunTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>リポジトリに入っている初期データ（AGV-1、AGV-2。待機パネル SB と、充電ピンのある SB2）。</summary>
    private static string BundledFile
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FlowHub.slnx")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory!.FullName, "src", "FlowHub.Api", "InitialData", "initial-data.json");
        }
    }

    private static Scenario TwoAgvs(double minutes) => new()
    {
        Name = "初期データ・2台",
        InitialData = BundledFile,
        Agvs = [new AgvPlacement("AGV-1", "SB", 270), new AgvPlacement("AGV-2", "SB2", 90)],
        WarmUpMinutes = 0,
        MeasureMinutes = minutes,
    };

    [Fact]
    public async Task 初期データの構成でAGV2台を早送りで流すと搬送が終わる()
    {
        var summary = await SimulationRun.RunAsync(TwoAgvs(30), NullLoggerFactory.Instance, Token);

        Assert.Equal(TimeSpan.FromMinutes(30), summary.Simulated);
        Assert.True(summary.FinishedTransports >= 3, $"終えた搬送は {summary.FinishedTransports} 件");
    }

    [Fact]
    public async Task 同じシナリオは何度流しても同じ結果になる()
    {
        var first = await SimulationRun.RunAsync(TwoAgvs(20), NullLoggerFactory.Instance, Token);
        var second = await SimulationRun.RunAsync(TwoAgvs(20), NullLoggerFactory.Instance, Token);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task 置いたAGVがなければ搬送は終わらない()
    {
        var summary = await SimulationRun.RunAsync(TwoAgvs(10) with { Agvs = [] }, NullLoggerFactory.Instance, Token);

        Assert.Equal(0, summary.FinishedTransports);
    }
}
