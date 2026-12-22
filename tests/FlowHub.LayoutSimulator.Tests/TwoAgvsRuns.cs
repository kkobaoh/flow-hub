using Microsoft.Extensions.Logging.Abstractions;

[assembly: AssemblyFixture(typeof(FlowHub.LayoutSimulator.Tests.TwoAgvsRuns))]

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 初期データに AGV を2台置いたシナリオを流した結果。同じ長さの流しは、どのテストのクラスからでも1回だけ流して使い回す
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

    /// <summary>初期データのワークの例（ローダー LD0001、レシピ R-STD：AA0001 → BB0001）を流す。</summary>
    internal static WorkDemandSettings ExampleWorks() => new()
    {
        Entry = new TimeSpread { Minutes = 10, SpreadMinutes = 2 },
        Designations = [new WorkDesignationSetting { Recipe = "R-STD", Size = "12インチ" }],
        Processing = new TimeSpread { Minutes = 5, SpreadMinutes = 1 },
        TakeOut = new TimeSpread { Minutes = 2 },
    };

    /// <summary>シナリオを最後まで流した結果（失敗したら、テストを失敗にする）。</summary>
    internal static async Task<RunSummary> CompletedAsync(Scenario scenario, CancellationToken cancellationToken) =>
        Assert.IsType<RunSummary>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, cancellationToken));

    /// <summary>独立したシナリオを同時に流した結果（渡した順）。</summary>
    internal static Task<RunSummary[]> TogetherAsync(IEnumerable<Scenario> scenarios, CancellationToken cancellationToken) =>
        Task.WhenAll(scenarios.Select(scenario => Task.Run(() => CompletedAsync(scenario, cancellationToken), cancellationToken)));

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
