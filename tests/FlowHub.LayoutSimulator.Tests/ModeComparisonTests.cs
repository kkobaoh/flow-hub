using FlowHub.HostLink.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>スタンダードとコネクテッドを比べる表（項目ごとに「スタンダード／コネクテッド／差」）の形。</summary>
public sealed class ModeComparisonTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly HostRoleSettings Host = new(TimeSpan.FromSeconds(5), checksVacancy: true);

    private static DateTimeOffset At(double minutes) => T0 + TimeSpan.FromMinutes(minutes);

    /// <summary>1時間のうちに、装置 AA0001 で1個を加工して出庫した結果（取り待ちと、AGV の走った距離を変えられる）。</summary>
    private static ModeReport Report(double pickupWaitSeconds, long distanceMm, bool connected = false)
    {
        var metrics = new ModeMetrics(T0, T0, ["AA0001"]);
        metrics.Observe(At(0), [new AgvSample("AG0001", 0, false, AgvHold.None)]);
        metrics.Entered("W-1", At(1));
        metrics.Arrived("AA0001", "W-1", At(10));
        metrics.Finished("AA0001", "W-1", At(40));
        metrics.PickedUp("AA0001", "W-1", At(40) + TimeSpan.FromSeconds(pickupWaitSeconds));
        metrics.Shipped("W-1", At(45));
        if (connected)
        {
            metrics.Prepositioned(At(39));
            metrics.PrepositionEnded(At(40), "Served");
            metrics.HeldBack("H-1", At(2));
            metrics.Released("H-1", At(5), byLimit: false);
        }

        metrics.Observe(At(50), [new AgvSample("AG0001", distanceMm, false, AgvHold.None)]);
        return metrics.Finish(At(60));
    }

    private static ModeCase Case(params ModeOutcome[] outcomes) => new("見本／AGV 2台", Host, outcomes);

    private static ModeSummary Summary(HostLinkMode mode, ModeReport report, string refusal = "") => new("見本／AGV 2台", mode, TimeSpan.FromHours(1), 1, report, refusal);

    [Fact]
    public void 項目ごとにスタンダードとコネクテッドと差の割合を並べる()
    {
        var rows = ModeComparison.Rows(Report(60, 40_000), Report(15, 50_000, connected: true)).ToDictionary(r => r.Item);

        Assert.Equal(new ComparisonRow("取り待ち：平均（秒）", "60.0", "15.0", "-75.0%"), rows["取り待ち：平均（秒）"]);
        Assert.Equal(new ComparisonRow("取り待ち：平均（秒）AA0001", "60.0", "15.0", "-75.0%"), rows["取り待ち：平均（秒）AA0001"]);
        Assert.Equal(new ComparisonRow("出庫まで終わったワーク（個）", "1", "1", "±0%"), rows["出庫まで終わったワーク（個）"]);
        Assert.Equal(new ComparisonRow("AGV が走った距離：合計（m）", "40.0", "50.0", "+25.0%"), rows["AGV が走った距離：合計（m）"]);
        Assert.Equal(new ComparisonRow("装置の稼働率：平均（%）", "50.0", "50.0", "±0%"), rows["装置の稼働率：平均（%）"]);
        Assert.Equal("±0%", rows["AGV の予約待ち：積んだまま（分）"].Difference); // どちらも 0
    }

    [Fact]
    public void コネクテッドだけの項目はスタンダードと差を出さない()
    {
        var rows = ModeComparison.Rows(Report(60, 40_000), Report(15, 50_000, connected: true)).ToDictionary(r => r.Item);

        Assert.Equal(new ComparisonRow("先回りで寄せた（回）", "－", "1", "－"), rows["先回りで寄せた（回）"]);
        Assert.Equal(new ComparisonRow("先回り：積む頼みが来て役目を終えた（回）", "－", "1", "－"), rows["先回り：積む頼みが来て役目を終えた（回）"]);
        Assert.Equal(new ComparisonRow("積まずに待たせた頼み（件）", "－", "1", "－"), rows["積まずに待たせた頼み（件）"]);
        Assert.Equal(new ComparisonRow("積まずに待たせた時間：合計（分）", "－", "3.0", "－"), rows["積まずに待たせた時間：合計（分）"]);
    }

    [Fact]
    public void 流していないモードと0からの差は比べられないので横棒にする()
    {
        var only = ModeComparison.Rows(Report(60, 40_000), null).ToDictionary(r => r.Item);
        var fromZero = ModeComparison.Rows(Report(0, 40_000), Report(15, 40_000)).ToDictionary(r => r.Item);

        Assert.Equal(new ComparisonRow("取り待ち：平均（秒）", "60.0", "－", "－"), only["取り待ち：平均（秒）"]);
        Assert.Equal(new ComparisonRow("取り待ち：平均（秒）", "0.0", "15.0", "－"), fromZero["取り待ち：平均（秒）"]);
    }

    [Fact]
    public void コンソールの文は見出しと項目ごとの1行で失敗と断られた頼みも出す()
    {
        var compared = Case(
            Summary(HostLinkMode.Standard, Report(60, 40_000), refusal: "H-000003（W-1 を A から B へ）：DestinationCannotAccept"),
            new ModeFailed("見本／AGV 2台", HostLinkMode.Connected, TimeSpan.FromMinutes(12), "エラーのログ"));

        var lines = ModeComparison.Lines(compared);

        Assert.Equal("■ 見本／AGV 2台、賢い上位、反応の遅れ 5秒", lines[0]);
        Assert.Equal("コネクテッド：失敗しました（流し始めてから 12分のところ）。数字は出しません。わけ：エラーのログ", lines[1]);
        Assert.Equal("スタンダード：上位の役の頼みが断られました。最初の1件：H-000003（W-1 を A から B へ）：DestinationCannotAccept", lines[2]);
        Assert.Contains("  取り待ち：平均（秒）：スタンダード 60.0／コネクテッド －／差 －", lines);
    }

    [Fact]
    public void Markdownは組を1行ずつ並べた表と組ごとの細かい表を出す()
    {
        var markdown = ModeComparison.Markdown([Case(Summary(HostLinkMode.Standard, Report(60, 40_000)), Summary(HostLinkMode.Connected, Report(15, 50_000, connected: true)))]);

        Assert.Contains("| 見本／AGV 2台 | 賢い上位 | 5 | 60.0 → 15.0（-75.0%） | 1 → 1（±0%） | 50.0 → 50.0 | 40.0 → 50.0（+25.0%） | 40.0 → 50.0（+25.0%） | 0.0 → 0.0 | 1 | 1 |\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\n## 見本／AGV 2台、賢い上位、反応の遅れ 5秒\n", markdown, StringComparison.Ordinal);
        Assert.Contains("| 取り待ち：真ん中の値（秒） | 60.0 | 15.0 | -75.0% |\n", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void CSVは組と項目ごとに1行を出す()
    {
        var csv = ModeComparison.Csv([Case(Summary(HostLinkMode.Standard, Report(60, 40_000)), Summary(HostLinkMode.Connected, Report(15, 50_000, connected: true)))]);

        Assert.StartsWith("案,上位,反応の遅れ（秒）,項目,スタンダード,コネクテッド,差\n", csv, StringComparison.Ordinal);
        Assert.Contains("見本／AGV 2台,賢い上位,5,取り待ち：平均（秒）,60.0,15.0,-75.0%\n", csv, StringComparison.Ordinal);
        Assert.Contains("見本／AGV 2台,賢い上位,5,先回りで寄せた（回）,－,1,－\n", csv, StringComparison.Ordinal);
    }
}
