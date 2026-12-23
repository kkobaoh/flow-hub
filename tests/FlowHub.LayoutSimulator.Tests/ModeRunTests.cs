using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// ワークの搬送のモード（スタンダードとコネクテッド）で、見本の現場を、短い時間ぶん早送りで流す通し。本物と同じシステムと仮の上位を、上位の役の決まりで動かす。
/// ほかのテストより時間がかかるので、流す回数を少なくしている（8時間ぶんの比べは、テストではなく道具として流す）。
/// </summary>
public sealed class ModeRunTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>見本の現場（工程1の装置 2台、工程2の装置 2台、ローダー 1台）で、AGV 2台。加工を短くして、短い時間でも最後まで流れるようにする。</summary>
    private static Scenario Short(double minutes) => new()
    {
        Name = "見本",
        InitialData = Path.Combine(RepositoryFiles.Root, "tools", "FlowHub.LayoutSimulator", "Scenarios", "work-modes-site.json"),
        Agvs = [new AgvPlacement("AG0001", "S1", 180), new AgvPlacement("AG0002", "S3", 180)],
        WarmUpMinutes = 5,
        MeasureMinutes = minutes,
        Works = new WorkDemandSettings
        {
            Entry = new TimeSpread { Minutes = 3, SpreadMinutes = 1 },
            Designations = [new WorkDesignationSetting { Recipe = "R-2", Size = "12インチ" }],
            Processing = new TimeSpread { Minutes = 2, SpreadMinutes = 0.5 },
            TakeOut = new TimeSpread { Minutes = 1 },
        },
        Seed = 3,
    };

    private static async Task<ModeSummary> CompletedAsync(Scenario scenario, HostLinkMode mode, HostRoleSettings host)
    {
        var outcome = await ModeRun.RunAsync(scenario, mode, host, NullLoggerFactory.Instance, Token);
        return outcome as ModeSummary ?? throw new Xunit.Sdk.XunitException($"流せませんでした：{((ModeFailed)outcome).Reason}");
    }

    [Fact]
    public async Task AGVを置けないパネルならその回を失敗にしてどのAGVかを出す()
    {
        var misplaced = Short(1) with { Agvs = [new AgvPlacement("AG0001", "ない場所", 180)] };

        var failed = Assert.IsType<ModeFailed>(await ModeRun.RunAsync(misplaced, HostLinkMode.Standard, new HostRoleSettings(TimeSpan.FromSeconds(5), checksVacancy: true), NullLoggerFactory.Instance, Token));

        Assert.Contains("AG0001 をパネル ない場所 に置けませんでした", failed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task スタンダードとコネクテッドの両方でワークが最後まで流れ比べる表が出る()
    {
        var host = new HostRoleSettings(TimeSpan.FromSeconds(5), checksVacancy: true);

        var standard = await CompletedAsync(Short(25), HostLinkMode.Standard, host);
        var connected = await CompletedAsync(Short(25), HostLinkMode.Connected, host);

        foreach (var summary in new[] { standard, connected })
        {
            var report = summary.Report;
            Assert.Equal(TimeSpan.FromMinutes(30), summary.Simulated);
            Assert.Equal("", summary.FirstRefusal);
            Assert.True(report.Shipped >= 3, $"{summary.Mode}：出庫まで終わったワークは {report.Shipped} 個");
            Assert.True(report.PickupWait.Count >= 2 * report.Shipped, $"{summary.Mode}：取り待ちは {report.PickupWait.Count} 回"); // 2つの工程で、1回ずつ
            Assert.Equal(["AA0001", "AA0002", "BB0001", "BB0002"], report.Devices.Keys.Order(StringComparer.Ordinal));
            Assert.True(report.DistanceMm > report.EmptyDistanceMm && report.EmptyDistanceMm > 0, $"{summary.Mode}：走った距離 {report.DistanceMm}、空で {report.EmptyDistanceMm}");
            Assert.True(report.TransferWaitAtSource > TimeSpan.Zero && report.TransferWaitAtDestination > TimeSpan.Zero);
        }

        // スタンダードでは、コネクテッドだけの数字は 0。コネクテッドでは、加工が終わった知らせで、AGV を寄せる
        Assert.Equal(new ConnectedExtras(0, 0, 0, 0, 0, TimeSpan.Zero, 0, 0), standard.Report.Connected);
        Assert.True(connected.Report.Connected.Prepositioned > 0, "コネクテッドで、先回りが1回もありません。");

        var compared = new ModeCase("見本", host, [standard, connected]);
        var rows = ModeComparison.Rows(compared.ReportOf(HostLinkMode.Standard), compared.ReportOf(HostLinkMode.Connected));
        Assert.All(rows.Where(r => !r.Item.StartsWith("先回り", StringComparison.Ordinal) && !r.Item.Contains("待たせ", StringComparison.Ordinal)), row => Assert.NotEqual("－", row.Standard));
        Assert.All(rows, row => Assert.NotEqual("－", row.Connected));
        Assert.Contains("| 見本 | 賢い上位 | 5 |", ModeComparison.Markdown([compared]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 素朴な上位のコネクテッドは装置が受け入れできると知らせるまで積まずに待たせ同じ種なら同じ結果になる()
    {
        var host = new HostRoleSettings(TimeSpan.Zero, checksVacancy: false);

        var first = await CompletedAsync(Short(15), HostLinkMode.Connected, host);
        var second = await CompletedAsync(Short(15), HostLinkMode.Connected, host);

        Assert.True(first.Report.Connected.HeldBack > 0, "待たせた頼みが、1件もありません。");
        Assert.True(first.Report.Shipped >= 1, $"出庫まで終わったワークは {first.Report.Shipped} 個");
        Assert.Equal(first.Report.Describe(), second.Report.Describe());
    }

    [Fact]
    public async Task インテグレーテッドと消耗品の需要のあるシナリオは流さない()
    {
        var host = new HostRoleSettings(TimeSpan.Zero, checksVacancy: true);

        await Assert.ThrowsAsync<ArgumentException>(() => ModeRun.RunAsync(Short(10), HostLinkMode.Integrated, host, NullLoggerFactory.Instance, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => ModeRun.RunAsync(Short(10) with { Demand = new DemandSettings { UseMinutes = 10 } }, HostLinkMode.Standard, host, NullLoggerFactory.Instance, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => ModeRun.RunAsync(Short(10) with { Works = null }, HostLinkMode.Standard, host, NullLoggerFactory.Instance, Token));
    }
}
