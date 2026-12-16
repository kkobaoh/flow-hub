namespace FlowHub.LayoutSimulator;

/// <summary>時間の決まり：平均（分）の前後 <see cref="SpreadMinutes"/> の幅の中で、一様に決める。</summary>
internal sealed record TimeSpread
{
    /// <summary>平均（分）。正の値。</summary>
    public double Minutes { get; init; }

    /// <summary>ばらつきの幅（分）。平均 ± この値。0 以上で、平均より小さい。</summary>
    public double SpreadMinutes { get; init; }

    /// <summary>平均が正の値で、ばらつきが 0 以上・平均より小さい値か（NaN は正しくない）。</summary>
    public bool IsValid => Minutes > 0 && SpreadMinutes >= 0 && SpreadMinutes < Minutes;

    /// <summary>平均 ± ばらつきの幅の中で、一様に決める（ばらつきがなければ、乱数を使わない）。</summary>
    public TimeSpan Sample(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var offset = SpreadMinutes > 0 ? ((random.NextDouble() * 2) - 1) * SpreadMinutes : 0;
        return TimeSpan.FromMinutes(Minutes + offset);
    }

    /// <exception cref="ArgumentException">平均が正の値でないか、ばらつきが 0 以上・平均より小さい値でないとき。</exception>
    public void Validate(string where)
    {
        if (!IsValid)
        {
            throw new ArgumentException($"{where}：時間（minutes）は正の値、ばらつき（spreadMinutes）は 0 以上で時間より小さい値にします（{Minutes}、{SpreadMinutes}）。");
        }
    }
}

/// <summary>入庫したワークに、人の代わりに指定するもの。<see cref="Weight"/> の割合で選ぶ。</summary>
internal sealed record WorkDesignationSetting
{
    public string Recipe { get; init; } = "";

    public string Size { get; init; } = "";

    /// <summary>優先度の順位（1 が一番先）。書かなければ（null）、順位なし。</summary>
    public int? Priority { get; init; }

    /// <summary>選ぶ割合の重み（正の値）。</summary>
    public double Weight { get; init; } = 1;
}

/// <summary>装置ごとの加工の時間。</summary>
internal sealed record WorkProcessingOverride
{
    public string Device { get; init; } = "";

    public double Minutes { get; init; }

    public double SpreadMinutes { get; init; }
}

/// <summary>
/// ワークの動き（tools/FlowHub.LayoutSimulator/README.md「使い方」）：ローダーへ間隔ごとに入庫し、すぐ指定する。
/// 装置の加工の時間と、出庫したワークを人が取り出すまでの時間。
/// </summary>
internal sealed record WorkDemandSettings
{
    /// <summary>入庫の間隔（ローダーごと。入庫してから、次の入庫まで）。</summary>
    public TimeSpread Entry { get; init; } = new() { Minutes = 10 };

    /// <summary>入庫するローダー。書かなければ（null）、ワークの設定のあるローダーすべて。</summary>
    public IReadOnlyList<string>? Loaders { get; init; }

    /// <summary>入庫したワークに指定するもの。1つ以上。</summary>
    public IReadOnlyList<WorkDesignationSetting> Designations { get; init; } = [];

    /// <summary>加工の時間。</summary>
    public TimeSpread Processing { get; init; } = new() { Minutes = 10 };

    /// <summary>装置ごとの加工の時間（書いた装置だけ）。</summary>
    public IReadOnlyList<WorkProcessingOverride> ProcessingOverrides { get; init; } = [];

    /// <summary>ローダーに出庫したワークを、人が取り出すまでの時間。</summary>
    public TimeSpread TakeOut { get; init; } = new() { Minutes = 1 };

    /// <summary>その装置の加工の時間を決める。</summary>
    public TimeSpan ProcessingTime(string device, Random random) =>
        ProcessingOverrides.FirstOrDefault(o => o.Device == device) is { } rule
            ? new TimeSpread { Minutes = rule.Minutes, SpreadMinutes = rule.SpreadMinutes }.Sample(random)
            : Processing.Sample(random);

    /// <summary>重みの割合で、指定するものを選ぶ。</summary>
    public WorkDesignationSetting ChooseDesignation(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var point = random.NextDouble() * Designations.Sum(d => d.Weight);
        foreach (var designation in Designations)
        {
            point -= designation.Weight;
            if (point < 0)
            {
                return designation;
            }
        }

        return Designations[^1];
    }

    /// <exception cref="ArgumentException">中身が正しくないとき。</exception>
    public void Validate()
    {
        Entry.Validate("works.entry");
        Processing.Validate("works.processing");
        TakeOut.Validate("works.takeOut");
        foreach (var rule in ProcessingOverrides)
        {
            if (string.IsNullOrWhiteSpace(rule.Device))
            {
                throw new ArgumentException("works.processingOverrides：装置（device）を入れます。");
            }

            new TimeSpread { Minutes = rule.Minutes, SpreadMinutes = rule.SpreadMinutes }.Validate($"works.processingOverrides（{rule.Device}）");
        }

        if (Designations.Count == 0)
        {
            throw new ArgumentException("works.designations：入庫したワークに指定するもの（レシピとサイズ）を1つ以上書きます。");
        }

        foreach (var designation in Designations)
        {
            if (string.IsNullOrWhiteSpace(designation.Recipe) || string.IsNullOrWhiteSpace(designation.Size) || !(designation.Weight > 0) || designation.Priority is < 1)
            {
                throw new ArgumentException($"works.designations：レシピ（recipe）とサイズ（size）を入れ、重み（weight）は正の値、優先度（priority）は 1 以上にします（{designation.Recipe}、{designation.Size}、{designation.Weight}、{designation.Priority}）。");
            }
        }

        if (Loaders is { } loaders && (loaders.Any(string.IsNullOrWhiteSpace) || loaders.Distinct(StringComparer.Ordinal).Count() != loaders.Count))
        {
            throw new ArgumentException("works.loaders：ローダーのシリアルナンバーを入れ、同じものを2回書きません。");
        }
    }
}
