using System.Globalization;
using System.Text;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 案を並べて比べる報告。Markdown は、案を1行ずつ並べた表と、案ごとの細かい数字。CSV は、案・項目・対象ごとに1行（表計算で並べ替えられる形）。
/// </summary>
internal static class ComparisonReport
{
    public static string Markdown(IReadOnlyList<RunOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        var text = new StringBuilder();
        text.Append("# 構成を比べるシミュレーションの結果\n\n");
        text.Append("数字は、ならしの時間を除いた、数える時間のぶんです。AGV の使われ方は、置いた AGV の平均です。\n\n");
        // ワークを流した案が1つでもあれば、ワークの列を足す（流していない案は「－」）
        var works = outcomes.OfType<RunSummary>().Any(s => s.Report.WorksIncluded);
        string[] workColumns = works ? ["ワークの出庫（個/時）", "入庫から出庫まで 平均（分）", "同 最大（分）", "運び出しを待った 平均（秒）", "装置がワークを待った時間（分）"] : [];
        text.Append("| 案 | AGV | 届いた搬送（件/時） | 必要時刻から届くまで 平均（秒） | 同 最大（秒） | 装置が止まった時間（分） | "
            + string.Join(" | ", ReportText.Activities.Select(a => a.Name)) + " | 待ちの輪 | 逃がした |" + string.Concat(workColumns.Select(c => $" {c} |")) + "\n");
        text.Append("|---|---|---|---|---|---|" + string.Concat(ReportText.Activities.Select(_ => "---|")) + "---|---|" + string.Concat(workColumns.Select(_ => "---|")) + "\n");
        foreach (var outcome in outcomes)
        {
            if (outcome is not RunSummary summary)
            {
                text.Append(CultureInfo.InvariantCulture, $"| {Cell(outcome.Name)} | 失敗（下を見てください） |{string.Concat(Enumerable.Repeat(" |", 6 + ReportText.Activities.Count + workColumns.Length))}\n");
                continue;
            }

            var report = summary.Report;
            var agvs = report.AgvTime.Count;
            var whole = report.Measured * agvs;
            var shares = ReportText.Activities.Select(a => whole > TimeSpan.Zero
                ? F1(TimeSpan.FromTicks(report.AgvTime.Values.Sum(times => times.GetValueOrDefault(a.Activity).Ticks)) / whole * 100) + "%"
                : "－");
            text.Append(CultureInfo.InvariantCulture, $"| {Cell(summary.Name)} | {agvs} | {F1(report.DeliveredPerHour)} | {F0(report.AverageWait.TotalSeconds)} | {F0(report.LongestWait.TotalSeconds)} | ");
            text.Append(CultureInfo.InvariantCulture, $"{F1(TimeSpan.FromTicks(report.DeviceStopped.Values.Sum(t => t.Ticks)).TotalMinutes)} | {string.Join(" | ", shares)} | {report.WaitCycles} | {report.Escapes} |");
            if (works)
            {
                string[] cells = report.WorksIncluded
                    ?
                    [
                        F1(report.WorksShippedPerHour),
                        F1(report.AverageLeadTime.TotalMinutes),
                        F1(report.LongestLeadTime.TotalMinutes),
                        F0(report.AverageFinishedWait.TotalSeconds),
                        F1(TimeSpan.FromTicks(report.WorkDeviceIdle.Values.Sum(t => t.Ticks)).TotalMinutes),
                    ]
                    : [.. workColumns.Select(_ => "－")];
                text.Append(string.Concat(cells.Select(c => $" {c} |")));
            }

            text.Append('\n');
        }

        foreach (var outcome in outcomes)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {outcome.Name}\n\n");
            if (outcome is RunFailed failed)
            {
                text.Append(CultureInfo.InvariantCulture, $"- **失敗しました**（流し始めてから {F0(failed.Simulated.TotalMinutes)}分のところ）。数字は出しません。わけ：{failed.Reason}\n");
                continue;
            }

            var summary = Completed(outcome);
            text.Append(CultureInfo.InvariantCulture, $"- 流した時間：{F0(summary.Simulated.TotalMinutes)}分（ならしの時間を含む）、使い終えた消耗品 {summary.ConsumablesUsed}個{(summary.Report.WorksIncluded ? $"、入庫したワーク {summary.WorksEntered}個" : "")}\n");
            foreach (var line in ReportText.Lines(summary.Report))
            {
                text.Append(CultureInfo.InvariantCulture, $"- {line}\n");
            }
        }

        return text.ToString();
    }

    public static string Csv(IReadOnlyList<RunOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        var text = new StringBuilder("案,項目,対象,値,単位\n");
        foreach (var outcome in outcomes)
        {
            void Row(string item, string target, string value, string unit) =>
                text.Append(CultureInfo.InvariantCulture, $"{Field(outcome.Name)},{Field(item)},{Field(target)},{value},{unit}\n");

            if (outcome is RunFailed failed)
            {
                Row("失敗", "", Field(failed.Reason), "");
                continue;
            }

            var summary = Completed(outcome);
            var report = summary.Report;
            Row("数えた時間", "", F0(report.Measured.TotalMinutes), "分");
            Row("使い終えた消耗品（ならしの時間を含む）", "", Count(summary.ConsumablesUsed), "個");
            Row("届いた搬送", "", Count(report.Delivered), "件");
            Row("届いた搬送（1時間あたり）", "", F1(report.DeliveredPerHour), "件/時");
            Row("必要時刻から届くまで（平均）", "", Seconds(report.AverageWait), "秒");
            Row("必要時刻から届くまで（最大）", "", Seconds(report.LongestWait), "秒");
            Row("取りやめ", "", Count(report.Canceled), "件");
            Row("中断のまま", "", Count(report.Interrupted), "件");
            Row("残った搬送", "", Count(report.Remaining), "件");
            Row("割り当て前の出し直し", "", Count(report.Reissued), "回");
            foreach (var (device, time) in report.DeviceStopped.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Row("装置が止まった時間", device, Seconds(time), "秒");
            }

            foreach (var (agv, times) in report.AgvTime.OrderBy(p => p.Key.Value, StringComparer.Ordinal))
            {
                foreach (var (activity, name) in ReportText.Activities)
                {
                    Row($"AGV の時間（{name}）", agv.Value, Seconds(times.GetValueOrDefault(activity)), "秒");
                }
            }

            foreach (var (panel, wait) in report.PanelWaits.OrderBy(p => p.Key.Value, StringComparer.Ordinal))
            {
                Row("予約待ちの回数", panel.Value, Count(wait.Count), "回");
                Row("予約待ちの時間", panel.Value, Seconds(wait.Time), "秒");
            }

            Row("塞がれて計画が立たない待ちの回数", "", Count(report.BlockedWait.Count), "回");
            Row("塞がれて計画が立たない待ちの時間", "", Seconds(report.BlockedWait.Time), "秒");
            Row("待ちの輪の立て直し", "", Count(report.WaitCycles), "回");
            Row("待ちの輪を逃がした", "", Count(report.Escapes), "回");
            if (!report.WorksIncluded)
            {
                continue;
            }

            Row("入庫したワーク（ならしの時間を含む）", "", Count(summary.WorksEntered), "個");
            foreach (var (kind, name) in new[] { (TransportKind.Consumable, "消耗品"), (TransportKind.Work, "ワーク") })
            {
                var stats = report.Of(kind);
                Row($"届いた搬送（{name}）", "", Count(stats.Delivered), "件");
                Row($"必要時刻から届くまで（{name}、平均）", "", Seconds(stats.AverageWait), "秒");
                Row($"必要時刻から届くまで（{name}、最大）", "", Seconds(stats.LongestWait), "秒");
            }

            Row("出庫したワーク", "", Count(report.WorksShipped), "個");
            Row("出庫したワーク（1時間あたり）", "", F1(report.WorksShippedPerHour), "個/時");
            Row("入庫から出庫まで（平均）", "", Seconds(report.AverageLeadTime), "秒");
            Row("入庫から出庫まで（最大）", "", Seconds(report.LongestLeadTime), "秒");
            Row("加工を終えてから運び出されるまで（回数）", "", Count(report.FinishedWaits), "回");
            Row("加工を終えてから運び出されるまで（平均）", "", Seconds(report.AverageFinishedWait), "秒");
            Row("加工を終えてから運び出されるまで（最大）", "", Seconds(report.LongestFinishedWait), "秒");
            foreach (var (device, time) in report.WorkDeviceIdle.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Row("装置がワークを待った時間", device, Seconds(time), "秒");
            }
        }

        return text.ToString();
    }

    private static RunSummary Completed(RunOutcome outcome) =>
        outcome as RunSummary ?? throw new InvalidOperationException($"想定していない結果の種類です：{outcome}");

    /// <summary>CSV の1つの値。区切りや引用符、改行があれば、引用符で包む。</summary>
    private static string Field(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;

    /// <summary>Markdown の表のセル（区切りの縦棒と改行を、表を崩さない形にする）。</summary>
    private static string Cell(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Seconds(TimeSpan value) => F0(value.TotalSeconds);

    private static string F0(double value) => value.ToString("F0", CultureInfo.InvariantCulture);

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);
}
