using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 装置のストッカーの設定（カンバンの枚数）。スロットの品種ごとの個数と装置ごとの優先度（設定したものだけ）、
/// プレートの置き場所ごとの設定（設定した置き場所だけ）。
/// </summary>
internal sealed record DeviceStockerSetting
{
    /// <param name="counts">スロットに品種ごとにストックしておく個数（0 以上）。</param>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ）。設定にない品種には付けられない。</param>
    /// <param name="places">プレートの置き場所ごとの設定（設定した置き場所だけ。省いたら、ない）。</param>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public DeviceStockerSetting(
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting>? places = null)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);
        Places = new Dictionary<int, PlatePlaceSetting>(places ?? new Dictionary<int, PlatePlaceSetting>());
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

    /// <summary>プレートの置き場所ごとの設定（設定した置き場所だけ）。</summary>
    public IReadOnlyDictionary<int, PlatePlaceSetting> Places { get; }

    /// <summary>その品種を1個以上にしているか（スロットか、どれかの置き場所で）。段取り替えで「含まれている」の判断に使う。</summary>
    public bool Includes(VarietyId variety) =>
        Counts.GetValueOrDefault(variety) >= 1 || Places.Values.Any(place => place.Counts.GetValueOrDefault(variety) >= 1);

    /// <summary>その品種の行があるか（0 個の行も含む）。</summary>
    public bool Mentions(VarietyId variety) => Counts.ContainsKey(variety) || Places.Values.Any(place => place.Counts.ContainsKey(variety));

    /// <summary>置き場所の枚数を減らしたとき、なくなった置き場所の設定を除いた設定。</summary>
    public DeviceStockerSetting WithPlacesUpTo(int platePlaces) =>
        new(Counts, Priorities, Places.Where(p => p.Key <= platePlaces).ToDictionary(p => p.Key, p => p.Value));

    /// <summary>品種の装置ごとの優先度。設定していないか、設定にない品種なら順位なし。</summary>
    public DevicePriority PriorityOf(VarietyId variety) => Priorities.GetValueOrDefault(variety) ?? DevicePriority.Unranked;

    /// <summary>品種の行を除いた設定（品種を消したとき）。</summary>
    public DeviceStockerSetting Without(VarietyId variety) =>
        new(
            Counts.Where(c => c.Key != variety).ToDictionary(c => c.Key, c => c.Value),
            Priorities.Where(p => p.Key != variety).ToDictionary(p => p.Key, p => p.Value),
            Places.ToDictionary(p => p.Key, p => p.Value.Without(variety)));
}
