using System.Globalization;

namespace FlowHub.LayoutSimulator;

/// <summary>数えた結果（<see cref="RunReport"/>）を、コンソールに出す文にする。</summary>
internal static class ReportText
{
    /// <summary>AGV の使われ方の、出す順と名前。</summary>
    public static IReadOnlyList<(AgvActivity Activity, string Name)> Activities { get; } =
    [
        (AgvActivity.Carrying, "運んでいる"),
        (AgvActivity.TravelingEmpty, "空で走っている"),
        (AgvActivity.Idle, "待機"),
        (AgvActivity.WaitingForReservation, "予約待ち"),
        (AgvActivity.Charging, "充電"),
        (AgvActivity.Other, "そのほか"),
    ];

    public static IReadOnlyList<string> Lines(RunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var lines = new List<string>
        {
            $"数えた時間：{F0(report.Measured.TotalMinutes)}分",
            $"搬送：届いた {report.Delivered}件（1時間あたり {F1(report.DeliveredPerHour)}件）、必要時刻から届くまで 平均 {F0(report.AverageWait.TotalSeconds)}秒・最大 {F0(report.LongestWait.TotalSeconds)}秒",
            $"届かなかった搬送：取りやめ {report.Canceled}件、中断のまま {report.Interrupted}件、残った {report.Remaining}件（割り当て前の出し直し {report.Reissued}回）",
            "装置が止まった時間：" + JoinOrNone(report.DeviceStopped
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => $"{p.Key} {F1(p.Value.TotalMinutes)}分（{Percent(p.Value, report.Measured)}）")),
        };
        lines.AddRange(report.AgvTime
            .OrderBy(p => p.Key.Value, StringComparer.Ordinal)
            .Select(p => $"{p.Key}：" + string.Join("、", Activities.Select(a => $"{a.Name} {Percent(p.Value.GetValueOrDefault(a.Activity), report.Measured)}"))));
        lines.Add("予約待ち（時間の長い順）：" + JoinOrNone(report.PanelWaits
            .OrderByDescending(p => p.Value.Time)
            .ThenBy(p => p.Key.Value, StringComparer.Ordinal)
            .Select(p => $"{p.Key} {p.Value.Count}回 {F0(p.Value.Time.TotalSeconds)}秒")));
        lines.Add($"塞がれて計画が立たない待ち：{report.BlockedWait.Count}回 {F0(report.BlockedWait.Time.TotalSeconds)}秒");
        lines.Add($"待ちの輪：立て直し {report.WaitCycles}回、逃がした {report.Escapes}回");
        return lines;
    }

    private static string JoinOrNone(IEnumerable<string> items) => string.Join("、", items) is { Length: > 0 } joined ? joined : "なし";

    private static string Percent(TimeSpan part, TimeSpan whole) => whole > TimeSpan.Zero ? $"{F1(part / whole * 100)}%" : "－";

    private static string F0(double value) => value.ToString("F0", CultureInfo.InvariantCulture);

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);
}
