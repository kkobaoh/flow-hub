using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

public sealed class SimulationRunTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>リポジトリに入っている初期データ（AG0001、AG0002。待機パネル SB と、充電ピンのある SB2）。</summary>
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
        Agvs = [new AgvPlacement("AG0001", "SB", 270), new AgvPlacement("AG0002", "SB2", 90)],
        WarmUpMinutes = 0,
        MeasureMinutes = minutes,
    };

    private static async Task<RunSummary> CompletedAsync(Scenario scenario) =>
        Assert.IsType<RunSummary>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, Token));

    [Fact]
    public async Task 初期データの構成でAGV2台を早送りで流すと搬送が終わる()
    {
        var summary = await CompletedAsync(TwoAgvs(30));

        Assert.Equal(TimeSpan.FromMinutes(30), summary.Simulated);
        Assert.True(summary.Report.Delivered >= 3, $"終えた搬送は {summary.Report.Delivered} 件");
    }

    [Fact]
    public async Task 同じシナリオは何度流しても同じ結果になる()
    {
        var first = await CompletedAsync(TwoAgvs(20));
        var second = await CompletedAsync(TwoAgvs(20));

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task 装置が消耗品を使うと使い終わったものの回収と次の配達が続く()
    {
        // 需要がなければ、最初に届け終えたところで搬送は止まる。使う動きがあれば、使い終わるたびに回収と配達が起きる
        var without = await CompletedAsync(TwoAgvs(120));
        var with = await CompletedAsync(
            TwoAgvs(120) with { Demand = new DemandSettings { UseMinutes = 10, SpreadMinutes = 2 }, Seed = 7 });

        Assert.Equal(0, without.ConsumablesUsed);
        Assert.True(with.ConsumablesUsed >= 10, $"使い終えた消耗品は {with.ConsumablesUsed} 個");
        Assert.True(with.Report.Delivered > without.Report.Delivered, $"終えた搬送は {without.Report.Delivered} 件 → {with.Report.Delivered} 件");
    }

    [Fact]
    public async Task 使う時間にばらつきがあっても乱数の種が同じなら同じ結果になり種を変えると変わる()
    {
        var scenario = TwoAgvs(90) with { Demand = new DemandSettings { UseMinutes = 8, SpreadMinutes = 4 }, Seed = 3 };

        var first = await CompletedAsync(scenario);
        var second = await CompletedAsync(scenario);
        var other = await CompletedAsync(scenario with { Seed = 4 });

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public async Task 数える時間のぶんだけAGVの使われ方と搬送の待ち時間を数える()
    {
        var summary = await CompletedAsync(
            TwoAgvs(60) with { WarmUpMinutes = 30, Demand = new DemandSettings { UseMinutes = 10 } });

        var report = summary.Report;
        Assert.Equal(TimeSpan.FromMinutes(90), summary.Simulated);
        Assert.Equal(TimeSpan.FromMinutes(60), report.Measured);
        Assert.True(report.Delivered > 0, "届いた搬送がない");
        Assert.True(report.AverageWait > TimeSpan.Zero && report.AverageWait <= report.LongestWait);
        Assert.Equal(2, report.AgvTime.Count);
        Assert.All(report.AgvTime.Values, times => Assert.Equal(report.Measured, TimeSpan.FromTicks(times.Values.Sum(t => t.Ticks))));
        Assert.True(report.Escapes <= report.WaitCycles); // 待ちの輪の知らせ（イベント）が届いている。逃がすのは、立て直したあと
    }

    [Fact]
    public async Task 案で使わないステーションを外すとそのステーションからは届かない()
    {
        // 初期データの ST0001（ドリル）を外すと、ドリルを出すステーションがなくなり、装置へ届ける搬送ができない
        var all = await CompletedAsync(TwoAgvs(30));
        var without = await CompletedAsync(TwoAgvs(30) with { Stations = new OnlyStations(["ST0002"]) });

        Assert.True(without.Report.Delivered < all.Report.Delivered, $"届いた搬送は {all.Report.Delivered} 件 → {without.Report.Delivered} 件");
    }

    [Fact]
    public async Task システムがエラーのログを出したらその案を止めて数字を出さずわけを返す()
    {
        var watch = new ErrorWatch();
        watch.Record("FlowHub.Api.Composition.FlowHubSystem", "操作のあとの処理に失敗しました。");

        var outcome = await SimulationRun.RunAsync(TwoAgvs(30), NullLoggerFactory.Instance, watch, Token);

        var failed = Assert.IsType<RunFailed>(outcome);
        Assert.Equal("初期データ・2台", failed.Name);
        Assert.Equal(TimeSpan.Zero, failed.Simulated);
        Assert.Contains("操作のあとの処理に失敗しました。", failed.Reason, StringComparison.Ordinal);
    }

    /// <summary>初期データのワークの例（ローダー LD0001、レシピ R-STD：AA0001 → BB0001）を流す。</summary>
    private static WorkDemandSettings Works() => new()
    {
        Entry = new TimeSpread { Minutes = 10, SpreadMinutes = 2 },
        Designations = [new WorkDesignationSetting { Recipe = "R-STD", Size = "12インチ" }],
        Processing = new TimeSpread { Minutes = 5, SpreadMinutes = 1 },
        TakeOut = new TimeSpread { Minutes = 2 },
    };

    [Fact]
    public async Task ワークを流すと間隔ごとに入庫して指定しワークの搬送が終わる()
    {
        var without = await CompletedAsync(TwoAgvs(120));
        var with = await CompletedAsync(TwoAgvs(120) with { Works = Works() });

        Assert.Equal(0, without.WorksEntered);
        Assert.InRange(with.WorksEntered, 8, 14); // 10分 ± 2分ごと（置ける数は 2 なので、詰まれば待つ）
        Assert.True(with.Report.Delivered > without.Report.Delivered, $"終えた搬送は {without.Report.Delivered} 件 → {with.Report.Delivered} 件");
    }

    [Fact]
    public async Task ワークを流すとワークの数字を数える()
    {
        var summary = await CompletedAsync(TwoAgvs(180) with { Works = Works() });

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
        var report = (await CompletedAsync(TwoAgvs(30))).Report;

        Assert.False(report.WorksIncluded);
        Assert.Empty(report.WorkDeviceIdle);
    }

    [Fact]
    public async Task 入庫したワークに指定できなければその案を失敗にしてわけを返す()
    {
        var scenario = TwoAgvs(60) with { Works = Works() with { Designations = [new WorkDesignationSetting { Recipe = "NO-SUCH", Size = "12インチ" }] } };

        var failed = Assert.IsType<RunFailed>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, Token));

        Assert.Contains("NO-SUCH", failed.Reason, StringComparison.Ordinal);
        Assert.InRange(failed.Simulated, TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(12)); // 最初の入庫のところ
    }

    [Fact]
    public async Task ワークの設定のないローダーへ入庫するシナリオはその案を失敗にしてわけを返す()
    {
        var scenario = TwoAgvs(60) with { Works = Works() with { Loaders = ["LD9999"] } };

        var failed = Assert.IsType<RunFailed>(await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, Token));

        Assert.Contains("LD9999", failed.Reason, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.Zero, failed.Simulated);
    }

    [Fact]
    public async Task ワークを流しても乱数の種が同じなら同じ結果になる()
    {
        var scenario = TwoAgvs(90) with { Works = Works(), Seed = 5 };

        Assert.Equal(await CompletedAsync(scenario), await CompletedAsync(scenario));
    }

    [Fact]
    public async Task 置いたAGVがなければ搬送は終わらない()
    {
        var summary = await CompletedAsync(TwoAgvs(10) with { Agvs = [] });

        Assert.Equal(0, summary.Report.Delivered);
    }
}
