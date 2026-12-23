using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の搬送計画が、1回の判断に要る様子を1回で写したもの（装置ごとの受け渡し口・不足と回収・優先度、ステーション、
/// 消耗品の種類の設定と品種の種類、ステーションの外にある消耗品を出したステーション）。写したあとは変わらない（R1。もと #89）。
/// </summary>
/// <remarks>
/// ステーションの在庫と指名、プレートの様子は、判断の途中で予約を付けると変わるので、ここには入れない（その都度、聞く）。
/// </remarks>
public sealed class PlanningSnapshot
{
    private readonly Dictionary<DeviceSerialNumber, DevicePlanningView> _devices;
    private readonly Dictionary<StationSerialNumber, StationLayout> _stations;

    /// <summary>消耗品の種類ごとの、扱うステーション（ID の順。装置と品種ごとに何度も聞かれるので、初めに求めておく）。</summary>
    private readonly Dictionary<ConsumableKind, IReadOnlyList<StationSerialNumber>> _handling;
    private readonly IReadOnlyDictionary<ConsumableKind, ConsumableKindSettings> _kinds;
    private readonly IReadOnlyDictionary<VarietyId, ConsumableKind> _varietyKinds;
    private readonly IReadOnlyDictionary<ConsumableId, StationSerialNumber> _origins;

    /// <param name="devices">登録されている装置（登録した順）。</param>
    /// <param name="stations">登録されているステーション（登録した順）。</param>
    /// <param name="kinds">設定のある消耗品の種類の設定。</param>
    /// <param name="varietyKinds">品種が属する消耗品の種類。</param>
    /// <param name="origins">ステーションの外にある消耗品を出したステーション（わかるものだけ）。</param>
    public PlanningSnapshot(
        IReadOnlyList<DevicePlanningView> devices,
        IReadOnlyList<StationLayout> stations,
        IReadOnlyDictionary<ConsumableKind, ConsumableKindSettings> kinds,
        IReadOnlyDictionary<VarietyId, ConsumableKind> varietyKinds,
        IReadOnlyDictionary<ConsumableId, StationSerialNumber> origins)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(varietyKinds);
        ArgumentNullException.ThrowIfNull(origins);
        Devices = devices;
        _devices = devices.ToDictionary(d => d.Device);
        Stations = [.. stations.Select(s => s.Id)];
        _stations = stations.ToDictionary(s => s.Id);
        _handling = ConsumableKind.All.ToDictionary(
            kind => kind,
            kind => (IReadOnlyList<StationSerialNumber>)[.. stations.Where(s => s.Handles(kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal)]);
        _kinds = kinds;
        _varietyKinds = varietyKinds;
        _origins = origins;
    }

    /// <summary>登録されている装置（登録した順）。</summary>
    public IReadOnlyList<DevicePlanningView> Devices { get; }

    /// <summary>その装置の様子。</summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    public DevicePlanningView DeviceOf(DeviceSerialNumber device) =>
        _devices.TryGetValue(device, out var view) ? view : throw new InvalidOperationException($"装置 {device} は登録されていません。");

    /// <summary>登録されているステーション（登録した順）。</summary>
    public IReadOnlyList<StationSerialNumber> Stations { get; }

    /// <exception cref="InvalidOperationException">ステーションが登録されていないとき。</exception>
    public TransferEndpoint StationEndpoint(StationSerialNumber station) =>
        _stations.TryGetValue(station, out var layout)
            ? new TransferEndpoint(layout.TransferPanel, Endpoints.Station(station))
            : throw new InvalidOperationException($"ステーション {station} は登録されていません。");

    /// <summary>その消耗品の種類を扱うステーション（ID の順）。</summary>
    public IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind) => _handling[kind];

    /// <summary>品種が属する消耗品の種類。</summary>
    /// <exception cref="InvalidOperationException">品種が登録されていないとき。</exception>
    public ConsumableKind KindOf(VarietyId variety) =>
        _varietyKinds.TryGetValue(variety, out var kind) ? kind : throw new InvalidOperationException($"品種 {variety} は登録されていません。");

    /// <summary>消耗品の種類の設定。</summary>
    /// <exception cref="InvalidOperationException">消耗品の種類を決めていないとき。</exception>
    public ConsumableKindSettings SettingsOf(ConsumableKind kind) =>
        _kinds.TryGetValue(kind, out var settings) ? settings : throw new InvalidOperationException($"消耗品の種類 {kind.Name} は、まだ決めていません。");

    /// <summary>消耗品を出したステーション。わからなければ、わからない。</summary>
    public ConsumableOrigin OriginOf(ConsumableId id) =>
        _origins.TryGetValue(id, out var station) ? ConsumableOrigin.From(station) : ConsumableOrigin.Unknown;
}

/// <summary>1台の装置の、判断に要る様子。</summary>
/// <param name="Device">装置。</param>
/// <param name="Endpoint">装置の受け渡し口。</param>
/// <param name="Needs">不足と回収の判断。</param>
/// <param name="Priorities">ストッカーの設定の、品種ごとの優先度（設定していない品種は入らない）。</param>
public sealed record DevicePlanningView(DeviceSerialNumber Device, TransferEndpoint Endpoint, DeviceNeeds Needs, IReadOnlyDictionary<VarietyId, DevicePriority> Priorities)
{
    /// <summary>装置ごとの優先度（設定していないか、設定にない品種なら順位なし）。</summary>
    public DevicePriority PriorityOf(VarietyId variety) => Priorities.GetValueOrDefault(variety) ?? DevicePriority.Unranked;
}
