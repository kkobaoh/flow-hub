namespace FlowHub.LayoutSimulator;

/// <summary>1日ごとの平均を比べたもの。</summary>
/// <param name="Name">メモリーか、DB の表（「スキーマ.表」）。</param>
/// <param name="Before">最後の1日の、前の1日の平均。</param>
/// <param name="After">最後の1日の平均。</param>
/// <param name="Growing">増え続けているか。</param>
internal sealed record GrowthTrend(string Name, double Before, double After, bool Growing);

/// <summary>メモリーと DB の行が増え続けているかの、見立て。</summary>
internal abstract record GrowthJudgement
{
    /// <summary>1日ごとに比べる（古い記録は、1日に1回消すので、1日の中では増えて減る）。</summary>
    private static readonly TimeSpan Window = TimeSpan.FromDays(1);

    /// <summary>増えたとみなす割合。これより小さい増えは、ばらつきとみなす。</summary>
    private const double Tolerance = 0.05;

    /// <summary>メモリーの、ばらつきとみなす増え（バイト）。</summary>
    private const double MemorySlack = 1024 * 1024;

    /// <summary>行の数の、ばらつきとみなす増え。</summary>
    private const double RowSlack = 50;

    /// <summary>
    /// 測ったものから見立てる。はじめの1日はならし（記録がたまる途中）として除き、最後の1日の平均を、その前の1日の平均と比べる。
    /// </summary>
    /// <param name="samples">測ったもの（時刻の順）。</param>
    public static GrowthJudgement Of(IReadOnlyList<GrowthSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0 || samples[^1].Simulated < Window * 3)
        {
            return new GrowthNotJudged();
        }

        var end = samples[^1].Simulated;
        var after = samples.Where(s => s.Simulated > end - Window).ToArray();
        var before = samples.Where(s => s.Simulated > end - (Window * 2) && s.Simulated <= end - Window).ToArray();
        if (before.Length == 0)
        {
            return new GrowthNotJudged(); // 測る間隔が1日より長い
        }

        var tables = samples[^1].Rows.Keys.Select(table => Compare(table, before, after, sample => sample.Rows.GetValueOrDefault(table), RowSlack));
        return new GrowthJudged(Compare("メモリー", before, after, sample => sample.ManagedBytes, MemorySlack), [.. tables]);
    }

    private static GrowthTrend Compare(string name, GrowthSample[] before, GrowthSample[] after, Func<GrowthSample, long> read, double slack)
    {
        var (from, to) = (before.Average(read), after.Average(read));
        return new GrowthTrend(name, from, to, Growing: to - from > Math.Max(slack, from * Tolerance));
    }
}

/// <summary>流した時間が短い（3日より短い）ので、見立てられない。</summary>
internal sealed record GrowthNotJudged : GrowthJudgement;

/// <summary>見立てた結果。</summary>
internal sealed record GrowthJudged(GrowthTrend Memory, IReadOnlyList<GrowthTrend> Tables) : GrowthJudgement
{
    /// <summary>増え続けているもの。</summary>
    public IReadOnlyList<GrowthTrend> Growing => [.. Tables.Prepend(Memory).Where(trend => trend.Growing)];
}
