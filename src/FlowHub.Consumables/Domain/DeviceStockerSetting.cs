using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 装置のストッカーの設定（カンバンの枚数）。品種ごとの個数と、装置ごとの優先度（設定したものだけ）。
/// </summary>
internal sealed record DeviceStockerSetting
{
    /// <param name="counts">品種ごとにストックしておく個数（0 以上）。</param>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ）。設定にない品種には付けられない。</param>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public DeviceStockerSetting(IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);
        foreach (var count in counts.Values)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(counts));
        }

        if (priorities.Keys.FirstOrDefault(variety => !counts.ContainsKey(variety)) is { } stray)
        {
            throw new ArgumentException($"品種 {stray} は設定にないので、優先度を付けられません。", nameof(priorities));
        }

        Counts = new Dictionary<VarietyId, int>(counts);
        Priorities = priorities
            .Where(pair => pair.Value is RankedDevicePriority)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>まだ何もない設定（空の設定も「設定あり」）。</summary>
    public static DeviceStockerSetting Empty { get; } = new(new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>());

    /// <summary>品種ごとにストックしておく個数。</summary>
    public IReadOnlyDictionary<VarietyId, int> Counts { get; }

    /// <summary>順位を設定した品種の、装置ごとの優先度。</summary>
    public IReadOnlyDictionary<VarietyId, DevicePriority> Priorities { get; }

    /// <summary>品種の装置ごとの優先度。設定していないか、設定にない品種なら順位なし。</summary>
    public DevicePriority PriorityOf(VarietyId variety) => Priorities.GetValueOrDefault(variety) ?? DevicePriority.Unranked;

    /// <summary>品種の行を除いた設定（品種を消したとき）。</summary>
    public DeviceStockerSetting Without(VarietyId variety) =>
        new(
            Counts.Where(c => c.Key != variety).ToDictionary(c => c.Key, c => c.Value),
            Priorities.Where(p => p.Key != variety).ToDictionary(p => p.Key, p => p.Value));
}
