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
