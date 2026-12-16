using System.Globalization;
using System.Text;
using FlowHub.HostLink.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>比べる1組：同じ現場・同じ仕事量・同じ乱数の種・同じ上位の決まりで、スタンダードとコネクテッドを流した結果。</summary>
/// <param name="Name">案の名前（シナリオ／案）。</param>
/// <param name="Host">上位の役の決まり（反応の遅れ、賢いか素朴か）。</param>
/// <param name="Outcomes">流したモードの結果（流さなかったモードは、入れない）。</param>
internal sealed record ModeCase(string Name, HostRoleSettings Host, IReadOnlyList<ModeOutcome> Outcomes)
{
    /// <summary>報告に出す、組の見出し。</summary>
    public string Title => string.Create(CultureInfo.InvariantCulture, $"{Name}、{Host.KindName}、反応の遅れ {Host.ReactionDelay.TotalSeconds:0.#}秒");

    /// <summary>そのモードを、最後まで流した結果（流していないか、失敗したなら null：表では「－」にする）。</summary>
    public ModeReport? ReportOf(HostLinkMode mode) => Outcomes.OfType<ModeSummary>().FirstOrDefault(o => o.Mode == mode)?.Report;
}

/// <summary>比べる表の1行。</summary>
/// <param name="Item">項目。</param>
/// <param name="Standard">スタンダードの値（流していなければ「－」）。</param>
/// <param name="Connected">コネクテッドの値。</param>
/// <param name="Difference">差（コネクテッドが、スタンダードに比べて何 % 増えたか。比べられなければ「－」）。</param>
internal sealed record ComparisonRow(string Item, string Standard, string Connected, string Difference);

/// <summary>
/// スタンダードとコネクテッドを比べる表（項目ごとに「スタンダード／コネクテッド／差」）。コンソールの文、Markdown、CSV にする。
/// </summary>
internal static class ModeComparison
{
    private const string None = "－";

    /// <summary>項目ごとの行。どちらのモードも、同じ項目を、同じ順に出す。</summary>
    public static IReadOnlyList<ComparisonRow> Rows(ModeReport? standard, ModeReport? connected)
    {
        var devices = (standard?.Devices.Keys ?? []).Union(connected?.Devices.Keys ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var rows = new List<ComparisonRow>
        {
            Row("取り待ち：回数", r => r.PickupWait.Count, "0"),
            Row("取り待ち：平均（秒）", r => r.PickupWait.Average.TotalSeconds, "0.0"),
            Row("取り待ち：真ん中の値（秒）", r => r.PickupWait.Median.TotalSeconds, "0.0"),
            Row("取り待ち：最大（秒）", r => r.PickupWait.Longest.TotalSeconds, "0.0"),
        };
        rows.AddRange(devices.Select(device => Row($"取り待ち：平均（秒）{device}", r => UseOf(r, device).PickupWait.Average.TotalSeconds, "0.0")));
        rows.Add(Row("装置が空いていた時間：合計（分）", r => r.DeviceEmpty.TotalMinutes, "0.0"));
        rows.AddRange(devices.Select(device => Row($"装置が空いていた時間（分）{device}", r => UseOf(r, device).Empty.TotalMinutes, "0.0")));
        rows.Add(Row("装置の稼働率：平均（%）", r => r.AverageUtilization * 100, "0.0"));
        rows.AddRange(devices.Select(device => Row($"装置の稼働率（%）{device}", r => UseOf(r, device).Utilization(r.Measured) * 100, "0.0")));
        rows.AddRange(
        [
            Row("入庫したワーク（個）", r => r.Entered, "0"),
            Row("出庫まで終わったワーク（個）", r => r.Shipped, "0"),
            Row("出庫まで終わったワーク（個/時）", r => r.ShippedPerHour, "0.00"),
            Row("入庫から出庫まで：平均（分）", r => r.AverageLeadTime.TotalMinutes, "0.0"),
            Row("流し終わりに残っていたワーク（個）", r => r.InSystemAtEnd, "0"),
            Row("最後に出庫した時刻（流し始めから、分）", r => r.LastShippedAfter.TotalMinutes, "0.0"),
            Row("AGV が走った距離：合計（m）", r => r.DistanceMm / 1000.0, "0.0"),
            Row("AGV が走った距離：空で（m）", r => r.EmptyDistanceMm / 1000.0, "0.0"),
            Row("AGV の予約待ち：空で（分）", r => r.ReservationWaitEmpty.TotalMinutes, "0.0"),
            Row("AGV の予約待ち：積んだまま（分）", r => r.ReservationWaitLoaded.TotalMinutes, "0.0"),
            Row("受け渡しパネルで待った：搬送元で積むまで（分）", r => r.TransferWaitAtSource.TotalMinutes, "0.0"),
            Row("受け渡しパネルで待った：搬送先で積んだまま（分）", r => r.TransferWaitAtDestination.TotalMinutes, "0.0"),
            Row("上位の役の頼みが断られた（件）", r => r.Refused, "0"),
            Row("先回りで寄せた（回）", r => r.Connected.Prepositioned, "0", connectedOnly: true),
            Row("先回り：積む頼みが来て役目を終えた（回）", r => r.Connected.PrepositionServed, "0", connectedOnly: true),
            Row("先回り：頼みが来ずにやめた（回）", r => r.Connected.PrepositionGaveUp, "0", connectedOnly: true),
            Row("先回り：そのほかのわけで終えた（回）", r => r.Connected.PrepositionOtherEnds, "0", connectedOnly: true),
            Row("積まずに待たせた頼み（件）", r => r.Connected.HeldBack, "0", connectedOnly: true),
            Row("積まずに待たせた時間：合計（分）", r => r.Connected.HeldTime.TotalMinutes, "0.0", connectedOnly: true),
            Row("待たせる期限で運んだ（回）", r => r.Connected.ReleasedByLimit, "0", connectedOnly: true),
            Row("流し終わりに待たせていた頼み（件）", r => r.Connected.StillHeld, "0", connectedOnly: true),
        ]);
        return rows;

        ComparisonRow Row(string item, Func<ModeReport, double> value, string format, bool connectedOnly = false)
        {
            var (s, c) = (standard is null || connectedOnly ? (double?)null : value(standard), connected is null ? (double?)null : value(connected));
            return new ComparisonRow(item, Text(s, format), Text(c, format), Difference(s, c));
        }
    }

    /// <summary>コンソールに出す文（見出しと、項目ごとの1行）。</summary>
    public static IReadOnlyList<string> Lines(ModeCase compared)
    {
        ArgumentNullException.ThrowIfNull(compared);
        var lines = new List<string> { $"■ {compared.Title}" };
        lines.AddRange(compared.Outcomes.OfType<ModeFailed>().Select(Failure));
        lines.AddRange(Refusals(compared));
        lines.AddRange(Rows(compared.ReportOf(HostLinkMode.Standard), compared.ReportOf(HostLinkMode.Connected))
            .Select(row => $"  {row.Item}：スタンダード {row.Standard}／コネクテッド {row.Connected}／差 {row.Difference}"));
        return lines;
    }

    /// <summary>報告（Markdown）：組を1行ずつ並べた、主な数字の表と、組ごとの細かい表。</summary>
    public static string Markdown(IReadOnlyList<ModeCase> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var text = new StringBuilder();
        text.Append("# ワークの搬送のモードを比べた結果（スタンダードとコネクテッド）\n\n");
        text.Append("数字は、ならしの時間を除いた、数える時間のぶんです。同じ行は、同じ現場・同じ仕事量・同じ乱数の種・同じ上位の決まりで流しています。差は、コネクテッドが、スタンダードに比べて何 % 増えたかです（「S → C」は、スタンダード → コネクテッド）。\n\n");
        text.Append("| 案 | 上位 | 反応の遅れ（秒） | 取り待ち 平均（秒）S → C（差） | 出庫まで終わったワーク（個）S → C（差） | 装置の稼働率 平均（%）S → C | AGV が走った距離（m）S → C（差） | 空で走った距離（m）S → C（差） | 搬送先で積んだまま待った（分）S → C | 積まずに待たせた（件） | 先回りで寄せた（回） |\n");
        text.Append("|---|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var compared in cases)
        {
            var rows = Rows(compared.ReportOf(HostLinkMode.Standard), compared.ReportOf(HostLinkMode.Connected)).ToDictionary(r => r.Item, StringComparer.Ordinal);
            text.Append(CultureInfo.InvariantCulture, $"| {Cell(compared.Name)} | {compared.Host.KindName} | {compared.Host.ReactionDelay.TotalSeconds:0.#} | ");
            text.Append(CultureInfo.InvariantCulture, $"{Pair(rows["取り待ち：平均（秒）"], true)} | {Pair(rows["出庫まで終わったワーク（個）"], true)} | {Pair(rows["装置の稼働率：平均（%）"], false)} | ");
            text.Append(CultureInfo.InvariantCulture, $"{Pair(rows["AGV が走った距離：合計（m）"], true)} | {Pair(rows["AGV が走った距離：空で（m）"], true)} | {Pair(rows["受け渡しパネルで待った：搬送先で積んだまま（分）"], false)} | ");
            text.Append(CultureInfo.InvariantCulture, $"{rows["積まずに待たせた頼み（件）"].Connected} | {rows["先回りで寄せた（回）"].Connected} |\n");
        }

        foreach (var compared in cases)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {compared.Title}\n\n");
            foreach (var note in compared.Outcomes.OfType<ModeFailed>().Select(Failure).Concat(Refusals(compared)))
            {
                text.Append(CultureInfo.InvariantCulture, $"- {note}\n");
            }

            text.Append("\n| 項目 | スタンダード | コネクテッド | 差 |\n|---|---|---|---|\n");
            foreach (var row in Rows(compared.ReportOf(HostLinkMode.Standard), compared.ReportOf(HostLinkMode.Connected)))
            {
                text.Append(CultureInfo.InvariantCulture, $"| {Cell(row.Item)} | {row.Standard} | {row.Connected} | {row.Difference} |\n");
            }
        }

        return text.ToString();
    }

    /// <summary>報告（CSV）：組・項目ごとに1行。</summary>
    public static string Csv(IReadOnlyList<ModeCase> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var text = new StringBuilder("案,上位,反応の遅れ（秒）,項目,スタンダード,コネクテッド,差\n");
        foreach (var compared in cases)
        {
            foreach (var row in Rows(compared.ReportOf(HostLinkMode.Standard), compared.ReportOf(HostLinkMode.Connected)))
            {
                text.Append(CultureInfo.InvariantCulture, $"{Quote(compared.Name)},{compared.Host.KindName},{compared.Host.ReactionDelay.TotalSeconds:0.#},{Quote(row.Item)},{row.Standard},{row.Connected},{row.Difference}\n");
            }
        }

        return text.ToString();
    }

    private static string Failure(ModeFailed failed) =>
        string.Create(CultureInfo.InvariantCulture, $"{ModeName(failed.Mode)}：失敗しました（流し始めてから {failed.Simulated.TotalMinutes:F0}分のところ）。数字は出しません。わけ：{failed.Reason}");

    private static IEnumerable<string> Refusals(ModeCase compared) =>
        compared.Outcomes.OfType<ModeSummary>().Where(s => s.FirstRefusal.Length > 0).Select(s => $"{ModeName(s.Mode)}：上位の役の頼みが断られました。最初の1件：{s.FirstRefusal}");

    /// <summary>モードの、画面の言葉。</summary>
    public static string ModeName(HostLinkMode mode) => mode switch
    {
        HostLinkMode.Standard => "スタンダード",
        HostLinkMode.Connected => "コネクテッド",
        HostLinkMode.Integrated => "インテグレーテッド",
        _ => throw new InvalidOperationException($"決めていない値のモードです（{mode}）。"),
    };

    private static DeviceUse UseOf(ModeReport report, string device) =>
        report.Devices.GetValueOrDefault(device) ?? new DeviceUse(WaitStats.Of([]), TimeSpan.Zero, TimeSpan.Zero);

    private static string Text(double? value, string format) => value is { } number ? number.ToString(format, CultureInfo.InvariantCulture) : None;

    /// <summary>差：コネクテッドが、スタンダードに比べて何 % 増えたか。どちらかがないか、スタンダードが 0 なら、比べられない（どちらも 0 なら、±0%）。</summary>
    private static string Difference(double? standard, double? connected)
    {
        if (standard is not { } s || connected is not { } c)
        {
            return None;
        }

        if (s == 0)
        {
            return c == 0 ? "±0%" : None;
        }

        var percent = (c - s) / s * 100;
        return Math.Abs(percent) < 0.05 ? "±0%" : percent.ToString("+0.0;-0.0", CultureInfo.InvariantCulture) + "%";
    }

    private static string Pair(ComparisonRow row, bool withDifference) =>
        withDifference ? $"{row.Standard} → {row.Connected}（{row.Difference}）" : $"{row.Standard} → {row.Connected}";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static string Quote(string text) => text.Contains(',', StringComparison.Ordinal) || text.Contains('"', StringComparison.Ordinal) ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
}
