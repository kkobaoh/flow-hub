using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 初期データに AGV を2台置いたシナリオを流した結果。同じ長さの流しは、テストのクラスで1回だけ流して使い回す
/// （同じ結果を見るテストのため。再現性を確かめるテストは、これを使わずに自分で2回流す）。
/// </summary>
public sealed class TwoAgvsRuns
{
    private readonly Lock _lock = new();
    private readonly Dictionary<double, Task<RunSummary>> _runs = [];

    /// <summary>初期データに AGV を2台（AG0001 を SB、AG0002 を SB2）置いたシナリオ。ならしの時間はなし。</summary>
    internal static Scenario TwoAgvs(double minutes) => new()
    {
        Name = "初期データ・2台",
        InitialData = RepositoryFiles.InitialData,
        Agvs = [new AgvPlacement("AG0001", "SB", 270), new AgvPlacement("AG0002", "SB2", 90)],
        WarmUpMinutes = 0,
        MeasureMinutes = minutes,
    };

    /// <summary>シナリオを最後まで流した結果（失敗したら、テストを失敗にする）。</summary>
    internal static async Task<RunSummary> CompletedAsync(Scenario scenario, CancellationToken cancellationToken) =>
        Assert.IsType<RunSummary>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, cancellationToken));

    /// <summary><see cref="TwoAgvs"/> を、そのまま（需要もワークもなし）流した結果。同じ長さなら、はじめに流した結果を返す。</summary>
    internal Task<RunSummary> CompletedAsync(double minutes)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(minutes, out var run))
            {
                run = CompletedAsync(TwoAgvs(minutes), TestContext.Current.CancellationToken);
                _runs[minutes] = run;
            }

            return run;
        }
    }
}
