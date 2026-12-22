using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>長時間の負荷試験（--load）：測る、増え続けているかを見立てる、報告する、のテスト。</summary>
public sealed class GrowthTests : IDisposable
{
    private const long Megabyte = 1024 * 1024;

    private readonly string _directory = Directory.CreateTempSubdirectory("flowhub-growth-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void 決めた間隔が来るたびに測りDBの表ごとの行を数える()
    {
        CreateDatabase("traffic", "agvs", rows: 2);
        CreateDatabase("works", "works", rows: 3);
        var reported = new List<GrowthSample>();
        var watch = new GrowthWatch(TimeSpan.FromMinutes(10), reported.Add);

        foreach (var minutes in new[] { 0, 9, 10, 11, 35, 39, 40 })
        {
            watch.Observe(TimeSpan.FromMinutes(minutes), _directory);
        }

        Assert.Equal([10, 35, 40], watch.Samples.Select(sample => sample.Simulated.TotalMinutes)); // 飛び越えたぶんは、まとめて1回
        Assert.Equal(watch.Samples, reported);
        Assert.Equal(2, watch.Samples[0].Rows["traffic.agvs"]);
        Assert.Equal(3, watch.Samples[0].Rows["works.works"]);
        Assert.True(watch.Samples[0].ManagedBytes > 0);
    }

    [Fact]
    public void 三日より短ければ見立てない()
    {
        Assert.IsType<GrowthNotJudged>(GrowthJudgement.Of([]));
        Assert.IsType<GrowthNotJudged>(GrowthJudgement.Of(Hourly(71, _ => 100, _ => 10 * Megabyte)));
        Assert.IsType<GrowthJudged>(GrowthJudgement.Of(Hourly(72, _ => 100, _ => 10 * Megabyte)));
    }

    [Fact]
    public void 一日の中で増えて減るだけなら増え続けていない()
    {
        // 1日ぶんを残し、1日に1回消す：1日目はたまるだけ。2日目からは、1日ぶんと2日ぶんのあいだを行き来する
        var judged = Assert.IsType<GrowthJudged>(GrowthJudgement.Of(Hourly(96, hour => hour < 24 ? hour * 100 : 2400 + (hour % 24 * 100), _ => 10 * Megabyte)));

        Assert.Empty(judged.Growing);
    }

    [Fact]
    public void 日をまたいで増えていれば増え続けているとみなす()
    {
        var judged = Assert.IsType<GrowthJudged>(GrowthJudgement.Of(Hourly(72, hour => hour * 10, hour => (10 * Megabyte) + (hour * Megabyte / 10))));

        Assert.Equal(["メモリー", "works.works"], judged.Growing.Select(trend => trend.Name));
    }

    [Fact]
    public void 少しの増えはばらつきとみなす()
    {
        // 行は 24行、メモリーは 0.5MB だけ増える（割合では5%を超えるが、小さい）
        var judged = Assert.IsType<GrowthJudged>(GrowthJudgement.Of(Hourly(72, hour => hour, hour => (2 * Megabyte) + (hour * Megabyte / 48))));

        Assert.Empty(judged.Growing);
    }

    [Fact]
    public void 報告に見立てと測ったものを書く()
    {
        var samples = Hourly(72, hour => hour * 10, _ => 10 * Megabyte);

        var text = GrowthReport.Markdown(new RunFailed("現場", TimeSpan.FromHours(72), "壊れた"), TimeSpan.FromMinutes(5), 2, new StallWatch(), samples, GrowthJudgement.Of(samples));

        Assert.Contains("**失敗しました**（流し始めてから 72.0時間のところ）。わけ：壊れた", text, StringComparison.Ordinal);
        Assert.Contains("知らせ：2回", text, StringComparison.Ordinal);
        Assert.Contains("**増え続けているものがあります**：works.works", text, StringComparison.Ordinal);
        Assert.Contains("| 4320 | 1.0 | 10.0 | 720 |", text, StringComparison.Ordinal);
    }

    [Fact]
    public void 流し続けてよい知らせは数だけ数えほかのエラーは失敗にする()
    {
        var watch = new ErrorWatch("FlowHub.Alert");
        using var loggers = new WatchingLoggerFactory(NullLoggerFactory.Instance, watch);

        loggers.CreateLogger("FlowHub.Alert").Log(LogLevel.Error, default, "見てください", null, (state, _) => state);
        Assert.IsType<NoFailure>(watch.First);
        Assert.Equal(1, watch.AlertCount);

        loggers.CreateLogger("FlowHub.Other").Log(LogLevel.Error, default, "失敗", null, (state, _) => state);
        Assert.IsType<LoggedFailure>(watch.First);
        Assert.Equal(1, watch.AlertCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task 作った大きな現場を流すと搬送が終わり測ったものが残る(int size)
    {
        var scenario = LargeSite.Create(size, _directory) with { MeasureMinutes = 120 };
        var growth = new GrowthWatch(TimeSpan.FromMinutes(60), _ => { });

        var outcome = await SimulationRun.RunAsync(scenario, NullLoggerFactory.Instance, new ErrorWatch(), growth, TestContext.Current.CancellationToken);

        Assert.True(outcome is RunSummary, (outcome as RunFailed)?.Reason);
        var summary = (RunSummary)outcome;
        Assert.True(summary.Report.Delivered > 0, "終えた搬送がない");
        Assert.True(summary.WorksEntered > 0, "入庫したワークがない");
        Assert.Equal([60, 120], growth.Samples.Select(sample => Math.Floor(sample.Simulated.TotalMinutes)));
        Assert.True(growth.Samples[^1].Rows["consumables.consumable_history"] > 0);
    }

    [Fact]
    public void 将来の最大の台数でも現場を作れて置く場所が重ならない()
    {
        var scenario = LargeSite.Create(100, _directory);

        scenario.Validate();
        Assert.Equal(100, scenario.Agvs.Count);
        Assert.Equal(100, BaseConfiguration.StationSerialNumbers(scenario.InitialData).Count);
        Assert.Equal(100, BaseConfiguration.ChargePanels(scenario.InitialData).Length);
    }

    private static List<GrowthSample> Hourly(int hours, Func<int, long> rows, Func<int, long> bytes) =>
        [.. Enumerable.Range(1, hours).Select(hour => new GrowthSample(
            TimeSpan.FromHours(hour), TimeSpan.FromSeconds(1), bytes(hour), new Dictionary<string, long> { ["works.works"] = rows(hour) }))];

    private void CreateDatabase(string schema, string table, int rows)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_directory, $"{schema}.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"CREATE TABLE {table} (id INTEGER); INSERT INTO {table} VALUES {string.Join(",", Enumerable.Range(1, rows).Select(id => $"({id})"))};";
        command.ExecuteNonQuery();
    }
}
