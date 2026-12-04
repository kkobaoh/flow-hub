namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の管理の、実行中に変わる構成のデータ（ストッカーの設定、入庫の予定、加工の種類、品種）の保存先。再起動しても残すために使う。
/// </summary>
public interface IConsumablesPersistence
{
    /// <summary>装置のストッカーの設定を保存する（前の設定と置き換える。空の設定も「設定あり」として残す）。</summary>
    /// <param name="counts">品種ごとにストックしておく個数。</param>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ）。</param>
    void SaveStockerSetting(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts, IReadOnlyDictionary<VarietyId, DevicePriority> priorities);

    /// <summary>入庫の予定（ID と品種の対応）を保存する。</summary>
    void AddExpectedArrival(ConsumableId consumable, VarietyId variety);

    /// <summary>入庫の予定を消す（入庫したとき）。</summary>
    void RemoveExpectedArrival(ConsumableId consumable);

    /// <summary>加工の種類を保存する（なければ加え、あれば置き換える）。</summary>
    void SaveProcessType(ProcessTypeSettings settings);

    /// <summary>加工の種類を消す（品種がないときだけ呼ぶ）。</summary>
    void DeleteProcessType(ProcessTypeId processType);

    /// <summary>品種を保存する（なければ加え、あれば加工の種類と優先度を置き換える）。</summary>
    void SaveVariety(VarietyId variety, ProcessTypeId processType, VarietyPriority priority);

    /// <summary>品種を消す。その品種の入庫の予定と、ストッカーの設定の行も一緒に消す。</summary>
    void DeleteVariety(VarietyId variety);

    /// <summary>装置を保存する（なければ加え、あれば受け渡しパネルとストッカーを置き換える）。</summary>
    void SaveDevice(DeviceLayout layout);

    /// <summary>装置を消す。その装置のストッカーの設定も一緒に消す。</summary>
    void DeleteDevice(DeviceId device);

    /// <summary>ステーションを保存する（なければ加え、あれば受け渡しパネルを置き換える）。</summary>
    void SaveStation(StationLayout layout);

    /// <summary>ステーションを消す。</summary>
    void DeleteStation(StationId station);
}

/// <summary>
/// 消耗品の管理が残すものの窓口。実行中に変わる構成のデータの保存先（<see cref="IConsumablesPersistence"/>）に、
/// 起動したときに読むことと、初期データを入れることを加える。組み立てが使い、消耗品の管理の窓口（ConsumablesService）に保存先として渡す。
/// </summary>
public interface IConsumablesStore : IConsumablesPersistence, IConsumableHistoryStore
{
    /// <summary>構成のデータが、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>加工の種類を登録する。</summary>
    Task AddProcessTypeAsync(ProcessTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>品種を登録する。加工の種類は、先に登録しておく。</summary>
    /// <exception cref="InvalidOperationException">加工の種類が登録されていないとき。</exception>
    Task AddVarietyAsync(VarietyId variety, ProcessTypeId processType, VarietyPriority priority, CancellationToken cancellationToken);

    /// <summary>装置を登録する。</summary>
    Task AddDeviceAsync(DeviceLayout layout, CancellationToken cancellationToken);

    /// <summary>ステーションを登録する。</summary>
    Task AddStationAsync(StationLayout layout, CancellationToken cancellationToken);

    /// <summary>構成のデータを読む（起動したとき）。ID の順に並べる。</summary>
    Task<ConsumablesConfiguration> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>品種と、その品種が属する加工の種類と、優先度。</summary>
public sealed record VarietyConfiguration(VarietyId Variety, ProcessTypeId ProcessType)
{
    /// <summary>品種の優先度（設定していなければ <see cref="VarietyPriority.Unranked"/>）。</summary>
    public VarietyPriority Priority { get; init; } = VarietyPriority.Unranked;
}

/// <summary>装置のストッカーの設定（品種ごとにストックしておく個数と、装置ごとの優先度）。</summary>
public sealed record StockerSettingConfiguration(DeviceId Device, IReadOnlyDictionary<VarietyId, int> Counts)
{
    /// <summary>品種ごとの装置ごとの優先度（設定したものだけ。ない品種は順位なし）。</summary>
    public IReadOnlyDictionary<VarietyId, DevicePriority> Priorities { get; init; } = new Dictionary<VarietyId, DevicePriority>();
}

/// <summary>入庫の予定（前もって登録された ID と品種の対応）。</summary>
public sealed record ExpectedArrival(ConsumableId Consumable, VarietyId Variety);

/// <summary>
/// 起動するときに読み込む、消耗品の管理の構成のデータ。
/// </summary>
public sealed record ConsumablesConfiguration(
    IReadOnlyList<DeviceLayout> Devices,
    IReadOnlyList<StationLayout> Stations,
    IReadOnlyList<ProcessTypeSettings> ProcessTypes,
    IReadOnlyList<VarietyConfiguration> Varieties,
    IReadOnlyList<StockerSettingConfiguration> StockerSettings,
    IReadOnlyList<ExpectedArrival> ExpectedArrivals);
