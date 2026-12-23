using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 消耗品の管理の構成（docs/domain/consumables.md「消耗品」「装置のストッカー」「ステーション」）。加工の種類、プレートの種類、消耗品の種類の設定、
/// 品種、装置、ステーション、装置ごとのストッカーの設定を持ち、互いの決まり（設定に使えるか、ストッカーの設定を保存できるか）を確かめる。
/// </summary>
/// <remarks>
/// 使われているか（消耗品がある、予約がある、など）は、台帳を見る呼ぶ側が確かめてから、置き換える・消すメソッドを呼ぶ。
/// </remarks>
internal sealed class ConsumablesCatalog
{
    private readonly Dictionary<DeviceSerialNumber, DeviceLayout> _devices = [];
    private readonly Dictionary<StationSerialNumber, StationLayout> _stations = [];
    private readonly HashSet<ProcessTypeId> _processTypes = [];
    private readonly Dictionary<PlateTypeId, PlateTypeSettings> _plateTypes = [];

    /// <summary>消耗品の種類の設定（決めてあるものだけ。決めていない消耗品の種類は使わない）。</summary>
    private readonly Dictionary<ConsumableKind, ConsumableKindSettings> _kinds = [];
    private readonly Dictionary<VarietyId, VarietySetting> _varieties = [];
    private readonly Dictionary<DeviceSerialNumber, DeviceStockerSetting> _settings = [];

    // ---- 読む ----

    public IReadOnlyDictionary<DeviceSerialNumber, DeviceLayout> Devices => _devices;

    public IReadOnlyDictionary<StationSerialNumber, StationLayout> Stations => _stations;

    public IReadOnlySet<ProcessTypeId> ProcessTypes => _processTypes;

    public IReadOnlyDictionary<PlateTypeId, PlateTypeSettings> PlateTypes => _plateTypes;

    public IReadOnlyDictionary<ConsumableKind, ConsumableKindSettings> Kinds => _kinds;

    public IReadOnlyDictionary<VarietyId, VarietySetting> Varieties => _varieties;

    /// <summary>装置ごとのストッカーの設定（設定した装置だけ）。</summary>
    public IReadOnlyDictionary<DeviceSerialNumber, DeviceStockerSetting> Settings => _settings;

    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    public DeviceLayout Layout(DeviceSerialNumber device) =>
        _devices.TryGetValue(device, out var layout)
            ? layout
            : throw new InvalidOperationException($"装置 {device} は登録されていません。");

    /// <exception cref="InvalidOperationException">ステーションが登録されていないとき。</exception>
    public StationLayout Station(StationSerialNumber station) =>
        _stations.TryGetValue(station, out var layout)
            ? layout
            : throw new InvalidOperationException($"ステーション {station} は登録されていません。");

    /// <exception cref="InvalidOperationException">消耗品の種類を決めていないとき。</exception>
    public ConsumableKindSettings KindSettings(ConsumableKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return _kinds.TryGetValue(kind, out var settings)
            ? settings
            : throw new InvalidOperationException($"消耗品の種類 {kind.Name} は、まだ決めていません。");
    }

    /// <summary>品種の消耗品の種類。</summary>
    /// <exception cref="InvalidOperationException">品種が登録されていないとき。</exception>
    public ConsumableKind VarietyKind(VarietyId variety) =>
        _varieties.TryGetValue(variety, out var setting)
            ? setting.Kind
            : throw new InvalidOperationException($"品種 {variety} は登録されていません。");

    /// <summary>置き場所の設定（装置の設定がないか、その置き場所を決めていなければ false）。</summary>
    public bool TryGetPlaceSetting(DeviceSerialNumber device, int place, [NotNullWhen(true)] out PlatePlaceSetting? setting)
    {
        setting = _settings.GetValueOrDefault(device)?.Places.GetValueOrDefault(place);
        return setting is not null;
    }

    /// <summary>置き場所の優先度（決めていなければ、決めていない優先度）。</summary>
    public DevicePriority PlacePriority(DeviceSerialNumber device, int place) =>
        TryGetPlaceSetting(device, place, out var setting) ? setting.Priority : DevicePriority.Unranked;

    /// <summary>その消耗品の種類を扱うステーション（ID の順）。</summary>
    public StationSerialNumber[] StationsHandling(ConsumableKind kind) =>
        [.. _stations.Values.Where(s => s.Handles(kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal)];

    // ---- 登録する（もうあれば例外） ----

    public void RegisterDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Add(_devices, layout.Id, layout, "装置");
    }

    public void RegisterStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Add(_stations, layout.Id, layout, "ステーション");
    }

    public void RegisterProcessType(ProcessTypeId processType)
    {
        if (!_processTypes.Add(processType))
        {
            throw new InvalidOperationException($"加工の種類 {processType} はすでに登録されています。");
        }
    }

    public void RegisterPlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Add(_plateTypes, settings.Id, settings, "プレートの種類");
    }

    /// <summary>消耗品の種類の設定を加える。加工の種類と、プレート搬送ならプレートの種類が、登録されていること。</summary>
    public void RegisterKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (CannotUse(settings) is { } reason)
        {
            throw new InvalidOperationException($"消耗品の種類 {settings.Kind.Name} の設定に使えません（{reason}）。");
        }

        Add(_kinds, settings.Kind, settings, "消耗品の種類");
    }

    /// <summary>品種を加える。消耗品の種類は、先に決めておく。</summary>
    public void RegisterVariety(VarietyId variety, ConsumableKind kind)
    {
        KindSettings(kind);
        Add(_varieties, variety, new VarietySetting(kind), "品種");
    }

    // ---- 置き換える・消す（決まりは、呼ぶ側が先に確かめる） ----

    public void PutDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _devices[layout.Id] = layout;
    }

    public void RemoveDevice(DeviceSerialNumber device) => _devices.Remove(device);

    public void PutStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _stations[layout.Id] = layout;
    }

    public void RemoveStation(StationSerialNumber station) => _stations.Remove(station);

    public void PutProcessType(ProcessTypeId processType) => _processTypes.Add(processType);

    public void RemoveProcessType(ProcessTypeId processType) => _processTypes.Remove(processType);

    public void PutPlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _plateTypes[settings.Id] = settings;
    }

    public void RemovePlateType(PlateTypeId plateType) => _plateTypes.Remove(plateType);

    public void PutKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _kinds[settings.Kind] = settings;
    }

    public void PutVariety(VarietyId variety, ConsumableKind kind) => _varieties[variety] = new VarietySetting(kind);

    public void RemoveVariety(VarietyId variety) => _varieties.Remove(variety);

    public void PutSetting(DeviceSerialNumber device, DeviceStockerSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        _settings[device] = setting;
    }

    public void RemoveSetting(DeviceSerialNumber device) => _settings.Remove(device);

    // ---- 決まり ----

    /// <summary>設定に使う加工の種類かプレートの種類が登録されていなければ、そのわけ。使えれば null。</summary>
    public string? CannotUse(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!_processTypes.Contains(settings.ProcessType))
        {
            return $"加工の種類 {settings.ProcessType} は登録されていません";
        }

        return settings.Carriage switch
        {
            PlateCarriage plate when !_plateTypes.ContainsKey(plate.Plate) => $"プレートの種類 {plate.Plate} は登録されていません",
            PlateCarriage or CarrierCarriage => null,
            _ => throw new InvalidOperationException($"知らない運ぶものの設定です（{settings.Carriage}）。"),
        };
    }

    /// <summary>
    /// ストッカーの設定を保存できないわけ（保存できるなら null）。スロットには専用 AGV 搬送の品種だけで、合計はスロットの数まで。
    /// 置き場所は装置にある番号だけで、1つの置き場所にはプレート搬送の同じ消耗品の種類の品種だけを、1枚に載る個数まで。
    /// </summary>
    /// <exception cref="InvalidOperationException">登録されていない品種があるとき。</exception>
    public StockerSettingResult? Refusal(DeviceLayout layout, DeviceStockerSetting setting)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Counts.Keys.Any(variety => VarietyKind(variety) is not AgvCarriedKind)
            || setting.Places.Values.SelectMany(place => place.Counts.Keys).Any(variety => VarietyKind(variety) is not PlateCarriedKind))
        {
            return StockerSettingResult.WrongCarriage;
        }

        if (setting.Counts.Values.Sum() > layout.SlotsPerStocker.Sum())
        {
            return StockerSettingResult.ExceedsSlots;
        }

        if (setting.Places.Keys.Any(place => !layout.HasPlace(place)))
        {
            return StockerSettingResult.NoSuchPlace;
        }

        if (setting.Places.Values.Any(place => place.Counts.Keys.Select(VarietyKind).Distinct().Count() > 1))
        {
            return StockerSettingResult.MixedKinds;
        }

        return setting.Places.Values.Any(place => place.Total > PlaceCapacity(place, KindSettings, plate => _plateTypes[plate].Capacity))
            ? StockerSettingResult.ExceedsPlateCapacity
            : null;
    }

    /// <summary>
    /// 置き場所の設定の品種の消耗品の種類のプレート1枚に載る個数。設定が空なら、上限なし。
    /// 消耗品の種類とプレートの種類の設定は、引数で受け取る（設定を変える前に、変えたあとで確かめるため）。
    /// </summary>
    public int PlaceCapacity(PlatePlaceSetting place, Func<ConsumableKind, ConsumableKindSettings> kindSettings, Func<PlateTypeId, int> plateCapacity)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(kindSettings);
        ArgumentNullException.ThrowIfNull(plateCapacity);
        return place.Counts.Keys.Select(VarietyKind).FirstOrDefault() is { } kind
            ? kindSettings(kind).Carriage switch
            {
                PlateCarriage plate => plateCapacity(plate.Plate),
                var other => throw new InvalidOperationException($"置き場所に、プレート搬送でない消耗品の種類 {kind.Name} があります（{other}）。"),
            }
            : int.MaxValue;
    }

    /// <summary>
    /// 消耗品の種類かプレートの種類の設定を変えたら、どれかの置き場所の設定の合計が1枚に載る個数を超えるか。
    /// </summary>
    public bool PlacesWouldExceed(Func<ConsumableKind, ConsumableKindSettings> kindSettings, Func<PlateTypeId, int> plateCapacity) =>
        _settings.Values
            .SelectMany(setting => setting.Places.Values)
            .Any(place => place.Total > PlaceCapacity(place, kindSettings, plateCapacity));

    private static void Add<TKey, TValue>(Dictionary<TKey, TValue> items, TKey key, TValue value, string kind)
        where TKey : notnull
    {
        if (!items.TryAdd(key, value))
        {
            throw new InvalidOperationException($"{kind} {key} はすでに登録されています。");
        }
    }

    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var devices = new Dictionary<DeviceSerialNumber, DeviceLayout>(_devices, _devices.Comparer);
        var stations = new Dictionary<StationSerialNumber, StationLayout>(_stations, _stations.Comparer);
        var processTypes = new HashSet<ProcessTypeId>(_processTypes, _processTypes.Comparer);
        var plateTypes = new Dictionary<PlateTypeId, PlateTypeSettings>(_plateTypes, _plateTypes.Comparer);
        var kinds = new Dictionary<ConsumableKind, ConsumableKindSettings>(_kinds, _kinds.Comparer);
        var varieties = new Dictionary<VarietyId, VarietySetting>(_varieties, _varieties.Comparer);
        var settings = new Dictionary<DeviceSerialNumber, DeviceStockerSetting>(_settings, _settings.Comparer);
        return () =>
        {
            StateCopies.Refill(_devices, devices);
            StateCopies.Refill(_stations, stations);
            StateCopies.Refill(_processTypes, processTypes);
            StateCopies.Refill(_plateTypes, plateTypes);
            StateCopies.Refill(_kinds, kinds);
            StateCopies.Refill(_varieties, varieties);
            StateCopies.Refill(_settings, settings);
        };
    }
}
