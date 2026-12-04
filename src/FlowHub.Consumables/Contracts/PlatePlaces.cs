namespace FlowHub.Consumables.Contracts;

/// <summary>
/// プレートの置き場所1つの、ストッカーの設定（載せる品種と個数、装置ごとの優先度）。
/// 置き場所は消耗品の種類を持たず、設定した品種から決まる（docs/domain.md「装置のストッカー」）。
/// </summary>
public sealed record PlatePlaceSetting
{
    /// <param name="Counts">品種ごとに載せる個数（0 以上）。</param>
    public PlatePlaceSetting(IReadOnlyDictionary<VarietyId, int> Counts)
    {
        ArgumentNullException.ThrowIfNull(Counts);
        foreach (var count in Counts.Values)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(Counts));
        }

        this.Counts = new Dictionary<VarietyId, int>(Counts);
    }

    /// <summary>品種ごとに載せる個数。</summary>
    public IReadOnlyDictionary<VarietyId, int> Counts { get; }

    /// <summary>その置き場所の装置ごとの優先度（空なら順位なし）。</summary>
    public DevicePriority Priority { get; init; } = DevicePriority.Unranked;

    /// <summary>載せる個数の合計。</summary>
    public int Total => Counts.Values.Sum();

    /// <summary>品種の行を除いた設定。</summary>
    public PlatePlaceSetting Without(VarietyId variety) =>
        new(Counts.Where(c => c.Key != variety).ToDictionary(c => c.Key, c => c.Value)) { Priority = Priority };

    public bool Equals(PlatePlaceSetting? other) =>
        other is not null
        && Priority == other.Priority
        && Counts.Count == other.Counts.Count
        && Counts.All(pair => other.Counts.TryGetValue(pair.Key, out var count) && count == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Priority, Counts.Count);
}

/// <summary>置き場所の設定の1行（品種と個数）。</summary>
public sealed record PlaceCount(VarietyId Variety, int Count);

/// <summary>画面に出す、プレートの置き場所1つの設定。</summary>
/// <param name="Place">置き場所の番号（1 から）。</param>
/// <param name="Counts">載せる品種と個数（品種の ID の順。設定していなければ空）。</param>
public sealed record PlatePlaceLine(int Place, IReadOnlyList<PlaceCount> Counts)
{
    /// <summary>装置ごとの優先度（空なら順位なし）。</summary>
    public DevicePriority Priority { get; init; } = DevicePriority.Unranked;

    public bool Equals(PlatePlaceLine? other) =>
        other is not null && Place == other.Place && Priority == other.Priority && Counts.SequenceEqual(other.Counts);

    public override int GetHashCode() => HashCode.Combine(Place, Priority, Counts.Count);
}
