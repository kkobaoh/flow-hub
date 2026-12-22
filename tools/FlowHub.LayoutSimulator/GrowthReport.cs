using System.Globalization;
using System.Text;

namespace FlowHub.LayoutSimulator;

/// <summary>長時間の負荷試験の結果を、文にする。</summary>
internal static class GrowthReport
{
    private const double Megabyte = 1024 * 1024;

    /// <summary>1回ぶんの様子（流している途中に出す）。</summary>
    public static string Line(GrowthSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return $"  {sample.Simulated.TotalMinutes,6:F0}分：かかった時間 {sample.Real.TotalSeconds,6:F1}秒、メモリー {sample.ManagedBytes / Megabyte,6:F1}MB、DB {sample.Rows.Values.Sum(),7}行";
    }

    /// <summary>報告（Markdown）。</summary>
    /// <param name="real">流すのに、実際にかかった時間。</param>
    /// <param name="escapeImpossible">「どの AGV も逃がせません」の知らせの数。</param>
    /// <param name="stall">現場が固まったかの見張り。</param>
    public static string Markdown(RunOutcome outcome, TimeSpan real, int escapeImpossible, StallWatch stall, IReadOnlyList<GrowthSample> samples, GrowthJudgement judgement)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(stall);
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(judgement);
        var text = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"# 長時間の負荷試験：{outcome.Name}").AppendLine();
        switch (outcome)
        {
            case RunFailed failed:
                text.AppendLine(CultureInfo.InvariantCulture, $"**失敗しました**（流し始めてから {failed.Simulated.TotalHours:F1}時間のところ）。わけ：{failed.Reason}");
                break;
            case RunSummary summary:
                text.AppendLine(CultureInfo.InvariantCulture, $"{summary.Simulated.TotalHours:F1}時間ぶんを、{real.TotalMinutes:F0}分で流しました。").AppendLine();
                foreach (var line in ReportText.Lines(summary.Report))
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"- {line.Trim()}");
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "知らない結果です。");
        }

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"「待ちの輪の中のどの AGV も逃がせません」の知らせ：{escapeImpossible}回").AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"動かせなくなった AGV：{(stall.StoppedAgvs.Count == 0 ? "なし" : string.Join("、", stall.StoppedAgvs))}").AppendLine();
        if (stall.LastAgvs.Count > 0)
        {
            text.AppendLine("## 固まったときの AGV").AppendLine();
            foreach (var agv in stall.LastAgvs)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {agv}");
            }

            text.AppendLine();
        }

        AppendJudgement(text, judgement);
        text.AppendLine().AppendLine("## 測ったもの").AppendLine().AppendLine("| 流した時間（分） | かかった時間（秒） | メモリー（MB） | DB（行） |").AppendLine("|---|---|---|---|");
        foreach (var sample in samples)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"| {sample.Simulated.TotalMinutes:F0} | {sample.Real.TotalSeconds:F1} | {sample.ManagedBytes / Megabyte:F1} | {sample.Rows.Values.Sum()} |");
        }

        return text.ToString();
    }

    private static void AppendJudgement(StringBuilder text, GrowthJudgement judgement)
    {
        text.AppendLine("## 増え続けているか").AppendLine();
        switch (judgement)
        {
            case GrowthNotJudged:
                text.AppendLine("流した時間が短いので、見立てられません（3日ぶん以上を流し、1日より短い間隔で測ります）。");
                break;
            case GrowthJudged judged:
                text.AppendLine(judged.Growing.Count == 0
                    ? "増え続けているものは、ありません。"
                    : $"**増え続けているものがあります**：{string.Join("、", judged.Growing.Select(trend => trend.Name))}").AppendLine();
                text.AppendLine("| もの | 前の1日の平均 | 最後の1日の平均 | 増え続けている |").AppendLine("|---|---|---|---|");
                text.AppendLine(CultureInfo.InvariantCulture, $"| {judged.Memory.Name} | {judged.Memory.Before / Megabyte:F1}MB | {judged.Memory.After / Megabyte:F1}MB | {Mark(judged.Memory)} |");
                foreach (var table in judged.Tables.Where(table => table.After > 0 || table.Before > 0))
                {
                    text.AppendLine(CultureInfo.InvariantCulture, $"| {table.Name} | {table.Before:F0}行 | {table.After:F0}行 | {Mark(table)} |");
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(judgement), judgement, "知らない見立てです。");
        }
    }

    private static string Mark(GrowthTrend trend) => trend.Growing ? "**はい**" : "";
}
