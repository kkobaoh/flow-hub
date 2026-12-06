namespace FlowHub.LayoutSimulator;

/// <summary>装置と品種ごとの、使う時間の決まり。装置か品種を書かなければ、どれにでも当てはまる。</summary>
internal sealed record DemandOverride
{
    public string? Device { get; init; }

    public string? Variety { get; init; }

    public double UseMinutes { get; init; }

    public double SpreadMinutes { get; init; }
}

/// <summary>
/// 需要：スロットのある装置が、消耗品1個を使い終わるまでの時間（分）。平均の前後 <see cref="SpreadMinutes"/> の幅の中で、一様に決める。
/// </summary>
internal sealed record DemandSettings
{
    /// <summary>1個を使い終わるまでの時間の平均（分）。</summary>
    public double UseMinutes { get; init; } = 30;

    /// <summary>ばらつきの幅（分）。平均 ± この値。</summary>
    public double SpreadMinutes { get; init; }

    /// <summary>装置と品種ごとの決まり。上から順に見て、最初に当てはまったものを使う。</summary>
    public IReadOnlyList<DemandOverride> Overrides { get; init; } = [];

    /// <exception cref="ArgumentException">使う時間が正の値でないか、ばらつきが 0 以上・平均より小さい値でないとき。</exception>
    public void Validate()
    {
        Check(UseMinutes, SpreadMinutes, "demand");
        foreach (var rule in Overrides)
        {
            Check(rule.UseMinutes, rule.SpreadMinutes, $"demand.overrides（{rule.Device ?? "＊"}、{rule.Variety ?? "＊"}）");
        }
    }

    /// <summary>その装置のその品種を、1個使い終わるまでの時間を決める。</summary>
    public TimeSpan Sample(string device, string variety, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var rule = Overrides.FirstOrDefault(o => (o.Device is null || o.Device == device) && (o.Variety is null || o.Variety == variety));
        var (use, spread) = rule is null ? (UseMinutes, SpreadMinutes) : (rule.UseMinutes, rule.SpreadMinutes);
        var offset = spread > 0 ? ((random.NextDouble() * 2) - 1) * spread : 0;
        return TimeSpan.FromMinutes(use + offset);
    }

    private static void Check(double use, double spread, string where)
    {
        if (!(use > 0) || !(spread >= 0) || !(spread < use))
        {
            throw new ArgumentException($"{where}：使う時間（useMinutes）は正の値、ばらつき（spreadMinutes）は 0 以上で使う時間より小さい値にします（{use}、{spread}）。");
        }
    }
}
