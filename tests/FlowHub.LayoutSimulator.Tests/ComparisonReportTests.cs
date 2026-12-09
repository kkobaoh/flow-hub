using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>案を並べて比べる報告（Markdown と CSV）のテスト。</summary>
public sealed class ComparisonReportTests
{
    private static RunSummary Summary(string name, int delivered, params string[] agvs) => new(
        name,
        TimeSpan.FromMinutes(150),
        ConsumablesUsed: 40,
        new RunReport(
            Measured: TimeSpan.FromHours(2),
            Delivered: delivered,
            AverageWait: TimeSpan.FromSeconds(95),
            LongestWait: TimeSpan.FromSeconds(400),
            Canceled: 1,
            Reissued: 7,
            Interrupted: 0,
            Remaining: 3,
            DeviceStopped: new Dictionary<string, TimeSpan> { ["BB0001"] = TimeSpan.FromMinutes(6), ["AA0001"] = TimeSpan.FromMinutes(12) },
            AgvTime: agvs.ToDictionary(
                id => new AgvSerialNumber(id),
                _ => (IReadOnlyDictionary<AgvActivity, TimeSpan>)new Dictionary<AgvActivity, TimeSpan>
                {
                    [AgvActivity.Carrying] = TimeSpan.FromMinutes(60),
                    [AgvActivity.Idle] = TimeSpan.FromMinutes(30),
                    [AgvActivity.WaitingForReservation] = TimeSpan.FromMinutes(30),
                }),
            PanelWaits: new Dictionary<PanelId, PanelWait> { [new PanelId("P1")] = new(2, TimeSpan.FromSeconds(30)), [new PanelId("P2")] = new(5, TimeSpan.FromSeconds(90)) },
            BlockedWait: new PanelWait(4, TimeSpan.FromSeconds(80)),
            WaitCycles: 4,
            Escapes: 3));

    [Fact]
    public void Markdownは案を1行ずつ並べた表と案ごとの細かい数字を出す()
    {
        var markdown = ComparisonReport.Markdown([Summary("もと／1台", 30, "AG0001"), Summary("もと／2台", 44, "AG0001", "AG0002")]);

        Assert.Contains("| 案 | AGV | 届いた搬送（件/時） | 必要時刻から届くまで 平均（秒） | 同 最大（秒） | 装置が止まった時間（分） | 運んでいる | 空で走っている | 待機 | 予約待ち | 充電 | そのほか | 待ちの輪 | 逃がした |", markdown, StringComparison.Ordinal);
        Assert.Contains("| もと／1台 | 1 | 15.0 | 95 | 400 | 18.0 | 50.0% | 0.0% | 25.0% | 25.0% | 0.0% | 0.0% | 4 | 3 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| もと／2台 | 2 | 22.0 | 95 | 400 | 18.0 | 50.0% | 0.0% | 25.0% | 25.0% | 0.0% | 0.0% | 4 | 3 |", markdown, StringComparison.Ordinal);
        Assert.Contains("## もと／2台", markdown, StringComparison.Ordinal);
        Assert.Contains("- 装置が止まった時間：AA0001 12.0分（10.0%）、BB0001 6.0分（5.0%）", markdown, StringComparison.Ordinal);
        Assert.Contains("- AG0002：運んでいる 50.0%", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void AGVを置かなかった案の使われ方は数字を出さない()
    {
        var markdown = ComparisonReport.Markdown([Summary("もと／0台", 0)]);

        Assert.Contains("| もと／0台 | 0 | 0.0 | 95 | 400 | 18.0 | － | － | － | － | － | － | 4 | 3 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void CSVは案と項目と対象ごとに1行ずつ出す()
    {
        var csv = ComparisonReport.Csv([Summary("もと／\"1台\", A", 30, "AG0001")]);

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("案,項目,対象,値,単位", lines[0]);
        Assert.Contains("\"もと／\"\"1台\"\", A\",数えた時間,,120,分", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",届いた搬送,,30,件", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",必要時刻から届くまで（平均）,,95,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",割り当て前の出し直し,,7,回", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",装置が止まった時間,AA0001,720,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",AGV の時間（運んでいる）,AG0001,3600,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",AGV の時間（充電）,AG0001,0,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",予約待ちの回数,P2,5,回", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",予約待ちの時間,P2,90,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",塞がれて計画が立たない待ちの時間,,80,秒", lines);
        Assert.Contains("\"もと／\"\"1台\"\", A\",待ちの輪を逃がした,,3,回", lines);
    }

    private static RunSummary WithWorks(RunSummary summary) => summary with
    {
        WorksEntered = 12,
        Report = summary.Report with
        {
            WorksIncluded = true,
            ByKind = new Dictionary<TransportKind, TransportStats> { [TransportKind.Work] = new(10, TimeSpan.FromSeconds(125), TimeSpan.FromSeconds(400)) },
            WorksShipped = 4,
            AverageLeadTime = TimeSpan.FromMinutes(42.5),
            LongestLeadTime = TimeSpan.FromMinutes(61),
            FinishedWaits = 9,
            AverageFinishedWait = TimeSpan.FromSeconds(70),
            LongestFinishedWait = TimeSpan.FromSeconds(200),
            WorkDeviceIdle = new Dictionary<string, TimeSpan> { ["AA0001"] = TimeSpan.FromMinutes(12), ["BB0001"] = TimeSpan.FromMinutes(30) },
        },
    };

    [Fact]
    public void ワークを流した案があればMarkdownの表にワークの列を足しCSVにワークの行を足す()
    {
        IReadOnlyList<RunOutcome> outcomes = [WithWorks(Summary("もと／1台", 30, "AG0001")), Summary("ワークなし", 30, "AG0001"), new RunFailed("もと／2台", TimeSpan.FromMinutes(42), "失敗")];

        var markdown = ComparisonReport.Markdown(outcomes);
        var csv = ComparisonReport.Csv(outcomes).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("| 待ちの輪 | 逃がした | ワークの出庫（個/時） | 入庫から出庫まで 平均（分） | 同 最大（分） | 運び出しを待った 平均（秒） | 装置がワークを待った時間（分） |", markdown, StringComparison.Ordinal);
        Assert.Contains("| もと／1台 | 1 | 15.0 | 95 | 400 | 18.0 | 50.0% | 0.0% | 25.0% | 25.0% | 0.0% | 0.0% | 4 | 3 | 2.0 | 42.5 | 61.0 | 70 | 42.0 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| ワークなし | 1 | 15.0 | 95 | 400 | 18.0 | 50.0% | 0.0% | 25.0% | 25.0% | 0.0% | 0.0% | 4 | 3 | － | － | － | － | － |", markdown, StringComparison.Ordinal);
        Assert.Contains("| もと／2台 | 失敗（下を見てください） | | | | | | | | | | | | | | | | | |", markdown, StringComparison.Ordinal);
        Assert.Contains("使い終えた消耗品 40個、入庫したワーク 12個", markdown, StringComparison.Ordinal);
        Assert.Contains("- ワーク：出庫 4個（1時間あたり 2.0個）、入庫から出庫まで 平均 42.5分・最大 61.0分", markdown, StringComparison.Ordinal);

        Assert.Contains("もと／1台,入庫したワーク（ならしの時間を含む）,,12,個", csv);
        Assert.Contains("もと／1台,届いた搬送（ワーク）,,10,件", csv);
        Assert.Contains("もと／1台,届いた搬送（消耗品）,,0,件", csv);
        Assert.Contains("もと／1台,必要時刻から届くまで（ワーク、平均）,,125,秒", csv);
        Assert.Contains("もと／1台,出庫したワーク,,4,個", csv);
        Assert.Contains("もと／1台,入庫から出庫まで（平均）,,2550,秒", csv);
        Assert.Contains("もと／1台,入庫から出庫まで（最大）,,3660,秒", csv);
        Assert.Contains("もと／1台,加工を終えてから運び出されるまで（回数）,,9,回", csv);
        Assert.Contains("もと／1台,加工を終えてから運び出されるまで（平均）,,70,秒", csv);
        Assert.Contains("もと／1台,装置がワークを待った時間,BB0001,1800,秒", csv);
        Assert.DoesNotContain(csv, line => line.StartsWith("ワークなし,出庫したワーク", StringComparison.Ordinal));
    }

    [Fact]
    public void 失敗した案は数字を出さず失敗したこととわけを出す()
    {
        IReadOnlyList<RunOutcome> outcomes = [Summary("もと／1台", 30, "AG0001"), new RunFailed("もと／2台", TimeSpan.FromMinutes(42), "FlowHub.Api：失敗, した")];

        var markdown = ComparisonReport.Markdown(outcomes);
        var csv = ComparisonReport.Csv(outcomes).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains("| もと／1台 | 1 | 15.0 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| もと／2台 | 失敗（下を見てください） | | | | | | | | | | | | |", markdown, StringComparison.Ordinal);
        Assert.Contains("- **失敗しました**（流し始めてから 42分のところ）。数字は出しません。わけ：FlowHub.Api：失敗, した", markdown, StringComparison.Ordinal);
        Assert.Contains("もと／2台,失敗,,\"FlowHub.Api：失敗, した\",", csv);
        Assert.DoesNotContain(csv, line => line.StartsWith("もと／2台,届いた搬送", StringComparison.Ordinal));
    }
}
