namespace FlowHub.Consumables;

/// <summary>
/// 消耗品の管理の、実行中に変わる構成のデータ（ストッカーの設定、入庫の予定、加工の種類、品種）の保存先。再起動しても残すために使う。
/// </summary>
public interface IConsumablesPersistence
{
    /// <summary>装置のストッカーの設定を保存する（前の設定と置き換える。空の設定も「設定あり」として残す）。</summary>
    void SaveStockerSetting(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts);

    /// <summary>入庫の予定（ID と品種の対応）を保存する。</summary>
    void AddExpectedArrival(ConsumableId consumable, VarietyId variety);

    /// <summary>入庫の予定を消す（入庫したとき）。</summary>
    void RemoveExpectedArrival(ConsumableId consumable);

    /// <summary>加工の種類を保存する（なければ加え、あれば置き換える）。</summary>
    void SaveProcessType(ProcessTypeSettings settings);

    /// <summary>加工の種類を消す（品種がないときだけ呼ぶ）。</summary>
    void DeleteProcessType(ProcessTypeId processType);

    /// <summary>品種を保存する（なければ加え、あれば加工の種類を置き換える）。</summary>
    void SaveVariety(VarietyId variety, ProcessTypeId processType);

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
public interface IConsumablesStore : IConsumablesPersistence
{
    /// <summary>構成のデータが、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>加工の種類を登録する。</summary>
    Task AddProcessTypeAsync(ProcessTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>品種を登録する。加工の種類は、先に登録しておく。</summary>
    /// <exception cref="InvalidOperationException">加工の種類が登録されていないとき。</exception>
    Task AddVarietyAsync(VarietyId variety, ProcessTypeId processType, CancellationToken cancellationToken);

    /// <summary>装置を登録する。</summary>
    Task AddDeviceAsync(DeviceLayout layout, CancellationToken cancellationToken);

    /// <summary>ステーションを登録する。</summary>
    Task AddStationAsync(StationLayout layout, CancellationToken cancellationToken);

    /// <summary>構成のデータを読む（起動したとき）。ID の順に並べる。</summary>
    Task<ConsumablesConfiguration> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 何も保存しない（DB を使わないとき。再起動すると消える）。
/// </summary>
public sealed class NoConsumablesPersistence : IConsumablesPersistence
{
    public static readonly NoConsumablesPersistence Instance = new();

    private NoConsumablesPersistence()
    {
    }

    public void SaveStockerSetting(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts)
    {
    }

    public void AddExpectedArrival(ConsumableId consumable, VarietyId variety)
    {
    }

    public void RemoveExpectedArrival(ConsumableId consumable)
    {
    }

    public void SaveProcessType(ProcessTypeSettings settings)
    {
    }

    public void DeleteProcessType(ProcessTypeId processType)
    {
    }

    public void SaveVariety(VarietyId variety, ProcessTypeId processType)
    {
    }

    public void DeleteVariety(VarietyId variety)
    {
    }

    public void SaveDevice(DeviceLayout layout)
    {
    }

    public void DeleteDevice(DeviceId device)
    {
    }

    public void SaveStation(StationLayout layout)
    {
    }

    public void DeleteStation(StationId station)
    {
    }
}

/// <summary>品種と、その品種が属する加工の種類。</summary>
public sealed record VarietyConfiguration(VarietyId Variety, ProcessTypeId ProcessType);

/// <summary>装置のストッカーの設定（品種ごとにストックしておく個数）。</summary>
public sealed record StockerSettingConfiguration(DeviceId Device, IReadOnlyDictionary<VarietyId, int> Counts);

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
