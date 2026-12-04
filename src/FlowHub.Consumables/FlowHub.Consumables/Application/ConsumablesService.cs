using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の、今の様子。
/// </summary>
/// <param name="Variety">品種。未登録の ID を仮に登録したもの（照合のエラーなど）は、わからないので null。</param>
/// <param name="Kind">消耗品の種類。ステーションで読み取った未登録の ID など、わからなければ null。</param>
/// <param name="Check">記録と現物が合わず、人の確認が要るか（要確認なら、ステーションで届ける候補にしない）と、そのわけ。</param>
public sealed record ConsumableView(
    ConsumableId Id,
    VarietyId? Variety,
    ConsumableKind? Kind,
    ConsumableCondition Condition,
    ConsumableLocation Location,
    NeedsCheckReason Check = NeedsCheckReason.NotNeeded)
{
    /// <summary>人の確認が要る。</summary>
    public bool NeedsCheck => Check != NeedsCheckReason.NotNeeded;
}

/// <summary>
/// 受け渡しの完了の通知を受けた結果。通知の ID を正として所在を更新し、食い違いを返す（ログに残し、画面で警告する）。
/// </summary>
/// <param name="Missing">頼んだのに、通知に入っていなかった消耗品。所在は変えていない。</param>
/// <param name="Unexpected">頼んでいないのに、通知に入っていた消耗品。所在は通知のとおりに更新した。</param>
/// <param name="UnknownIds">登録されていない消耗品の ID。</param>
public sealed record TransferReport(
    IReadOnlyList<ConsumableId> Missing,
    IReadOnlyList<ConsumableId> Unexpected,
    IReadOnlyList<ConsumableId> UnknownIds)
{
    public bool HasMismatch => Missing.Count > 0 || Unexpected.Count > 0 || UnknownIds.Count > 0;
}

/// <summary>
/// 消耗品の管理の窓口。消耗品の所在を持ち、装置やステーションとの受け渡しをとりもつ。
/// </summary>
/// <remarks>
/// 搬送計画のために、不足と回収の判断、ステーションの在庫、届ける・回収する予約、補充の頼みの口も持つ。
/// 判断にかかわる在庫が変わったら <see cref="StockChanged"/> で知らせる（予約は搬送計画自身が行うので知らせない）。
/// </remarks>
public sealed partial class ConsumablesService(
    IDispatchingService dispatching,
    IDeviceGateway devices,
    IStationGateway stations,
    IUpstreamGateway upstream,
    IEventPublisher publisher,
    TimeProvider timeProvider,
    IConsumablesPersistence? persistence = null,
    IConsumableHistoryStore? history = null) : IConsumablesPlanning, IDisposable
{
    /// <summary>消耗品のこれまでの動きの保存先。省略したら、残さない。</summary>
    private readonly IConsumableHistoryStore _history = history ?? NoConsumableHistory.Instance;

    /// <summary>実行中に変わる構成のデータ（ストッカーの設定、入庫の予定）の保存先。省略したら、何も保存しない。</summary>
    private readonly IConsumablesPersistence _persistence = persistence ?? NoConsumablesPersistence.Instance;

    /// <summary>消耗品の搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = ConsumablesTransports.Requester;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<DeviceId, DeviceLayout> _devices = [];
    private readonly Dictionary<StationId, StationLayout> _stations = [];
    private readonly HashSet<ProcessTypeId> _processTypes = [];
    private readonly Dictionary<PlateTypeId, PlateTypeSettings> _plateTypes = [];

    /// <summary>消耗品の種類の設定（決めてあるものだけ。決めていない消耗品の種類は使わない）。</summary>
    private readonly Dictionary<ConsumableKind, ConsumableKindSettings> _kinds = [];
    private readonly Dictionary<VarietyId, VarietySetting> _varieties = [];
    private readonly Dictionary<DeviceId, DeviceStockerSetting> _settings = [];
    private readonly Dictionary<ConsumableId, ConsumableView> _consumables = [];
    private readonly Dictionary<TransportId, PendingTransfer> _pending = [];

    /// <summary>ステーションに入庫した順の番号（先入れ先出しの基準）と日時。DB には残さない（在庫と所在と一緒に、未決事項 #9 で決める）。</summary>
    private readonly Dictionary<ConsumableId, Arrival> _arrivals = [];
    private long _nextArrival = 1;

    /// <summary>届ける予約（消耗品 → 届け先の装置）。装置で降ろしたら外す。</summary>
    private readonly Dictionary<ConsumableId, DeviceId> _deliveries = [];

    /// <summary>回収の予約。装置から積み込んだら外す。</summary>
    private readonly HashSet<ConsumableId> _recoveries = [];

    /// <summary>廃棄リクエストを受けた消耗品と装置。装置から積み込んだら外す。</summary>
    private readonly Dictionary<ConsumableId, DeviceId> _discards = [];

    /// <summary>品種ごとの、補充を頼んで、まだ入庫されていない数。</summary>
    private readonly Dictionary<VarietyId, int> _outstanding = [];

    /// <summary>前もって登録された、入庫する予定の ID と品種の対応。</summary>
    private readonly Dictionary<ConsumableId, VarietyId> _expected = [];

    /// <summary>未登録の ID として入庫した（品種の対応がなかった）消耗品。新品と直したら、補充の入庫に数える。</summary>
    private readonly HashSet<ConsumableId> _arrivedUnregistered = [];

    /// <summary>消耗品を出したステーション（回収したものを返す先）。DB には残さず、再起動したら、わからないものとする。</summary>
    private readonly Dictionary<ConsumableId, StationId> _origins = [];

    /// <summary>ステーションの選び方。</summary>
    private StationSelectionRule _stationSelection = StationSelectionRule.Nearest;

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    private PlateCarrier _plateCarrier = PlateCarrier.NotSet;

    /// <summary>ステーションごと、プレートの種類ごとの空のプレートの枚数（ステーションの知らせを正とする）。</summary>
    private readonly Dictionary<(StationId Station, PlateTypeId PlateType), int> _emptyPlates = [];

    /// <summary>出庫を頼んで、まだ出ていない消耗品（届ける候補にしない）。</summary>
    private readonly HashSet<ConsumableId> _shipping = [];

    public void Dispose() => _gate.Dispose();

    // ---- 登録と参照 ----

    /// <summary>
    /// 保存しておいた構成のデータを読み込む（起動したとき）。もう一度は保存しない。
    /// </summary>
    public void LoadConfiguration(ConsumablesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Locked(() =>
        {
            foreach (var processType in configuration.ProcessTypes)
            {
                AddProcessType(processType);
            }

            foreach (var plateType in configuration.PlateTypes)
            {
                Add(_plateTypes, plateType.Id, plateType, "プレートの種類");
            }

            foreach (var kind in configuration.Kinds)
            {
                AddKind(kind);
            }

            foreach (var variety in configuration.Varieties)
            {
                AddVariety(variety.Variety, variety.Kind);
            }

            foreach (var device in configuration.Devices)
            {
                Add(_devices, device.Id, device, "装置");
            }

            foreach (var station in configuration.Stations)
            {
                Add(_stations, station.Id, station, "ステーション");
            }

            foreach (var setting in configuration.StockerSettings)
            {
                Layout(setting.Device);
                _settings[setting.Device] = new DeviceStockerSetting(setting.Counts, setting.Priorities, setting.Places);
            }

            _stationSelection = configuration.StationSelection;
            _plateCarrier = configuration.PlateCarrier;
            var started = timeProvider.GetUtcNow();
            foreach (var (device, setting) in _settings)
            {
                foreach (var place in setting.Places.Keys)
                {
                    _placeSince[(device, place)] = started; // 空いた時刻はわからないので、起動した時刻から
                }
            }

            LoadPlateRequests(configuration.PlateRequests);
            foreach (var placed in configuration.PlacedPlates)
            {
                Layout(placed.Device);
                _placedPlates[(placed.Device, placed.Place)] = placed.PlateType;
            }
            foreach (var empty in configuration.EmptyPlates)
            {
                Station(empty.Station);
                _emptyPlates[(empty.Station, empty.PlateType)] = empty.Count;
            }

            foreach (var arrival in configuration.ExpectedArrivals)
            {
                VarietyKind(arrival.Variety);
                Add(_expected, arrival.Consumable, arrival.Variety, "入庫の予定");
            }
        });
    }

    /// <summary>
    /// 品種と、その品種が属する消耗品の種類を登録する。消耗品の種類は、先に決めておく。
    /// </summary>
    public void RegisterVariety(VarietyId variety, ConsumableKind kind) => Locked(() => AddVariety(variety, kind));

    /// <summary>登録されている装置（登録した順）。</summary>
    public IReadOnlyList<DeviceId> Devices => Locked(() => _devices.Keys.ToArray());

    /// <summary>登録されているステーション（登録した順）。</summary>
    public IReadOnlyList<StationId> Stations => Locked(() => _stations.Keys.ToArray());

    public TransferEndpoint DeviceEndpoint(DeviceId device) =>
        Locked(() => new TransferEndpoint(Layout(device).TransferPanel, Endpoints.Device(device)));

    public TransferEndpoint StationEndpoint(StationId station) =>
        Locked(() => new TransferEndpoint(
            _stations.TryGetValue(station, out var layout) ? layout.TransferPanel : throw new InvalidOperationException($"ステーション {station} は登録されていません。"),
            Endpoints.Station(station)));

    /// <summary>専用 AGV 搬送の消耗品の種類にあるキャリアの種類と、プレートを運ぶキャリアの種類（重ねず、ID の順）。AGV に付けるキャリアの種類は、ここから選ぶ。</summary>
    public IReadOnlyList<CarrierTypeId> CarrierTypes =>
        Locked(() => _kinds.Values
            .Select(k => k.Carriage)
            .OfType<CarrierCarriage>()
            .Select(c => c.Carrier)
            .Concat(_plateCarrier is PlateCarrierSet plate ? [plate.Carrier] : [])
            .Distinct()
            .OrderBy(c => c.Value, StringComparer.Ordinal)
            .ToArray());

    /// <summary>品種が属する消耗品の種類。</summary>
    /// <exception cref="InvalidOperationException">品種が登録されていないとき。</exception>
    public ConsumableKind KindOf(VarietyId variety) => Locked(() => VarietyKind(variety));

    /// <summary>ステーションの選び方。</summary>
    public StationSelectionRule StationSelection => Locked(() => _stationSelection);

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    public PlateCarrier PlateCarrier => Locked(() => _plateCarrier);

    /// <summary>その消耗品の種類を扱うステーション（ID の順）。</summary>
    public IReadOnlyList<StationId> StationsHandling(ConsumableKind kind) => Locked(() =>
        _stations.Values.Where(s => s.Handles(kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray());

    /// <summary>消耗品を出したステーション（回収したものを返す先）。ステーションにあるあいだや、記録にないものは、わからない。</summary>
    public ConsumableOrigin OriginOf(ConsumableId id) => Locked(() =>
        _consumables.TryGetValue(id, out var consumable) && consumable.Location is not AtStation && _origins.TryGetValue(id, out var station)
            ? ConsumableOrigin.From(station)
            : ConsumableOrigin.Unknown);

    /// <summary>消耗品の種類の設定。</summary>
    /// <exception cref="InvalidOperationException">消耗品の種類を決めていないとき。</exception>
    public ConsumableKindSettings SettingsOf(ConsumableKind kind) => Locked(() => KindSettings(kind));

    public void RegisterDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Locked(() => Add(_devices, layout.Id, layout, "装置"));
    }

    public void RegisterStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Locked(() => Add(_stations, layout.Id, layout, "ステーション"));
    }

    public void RegisterProcessType(ProcessTypeId processType)
    {
        ArgumentNullException.ThrowIfNull(processType);
        Locked(() => AddProcessType(processType));
    }

    public void RegisterPlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Locked(() => Add(_plateTypes, settings.Id, settings, "プレートの種類"));
    }

    /// <summary>消耗品の種類の設定を登録する。加工の種類とプレートの種類は、先に登録しておく。</summary>
    public void RegisterKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Locked(() => AddKind(settings));
    }

    /// <summary>
    /// 消耗品を登録する（ステーションへの入庫や、画面からの手入力）。
    /// </summary>
    public void RegisterConsumable(
        ConsumableId id, VarietyId variety, ConsumableKind kind, ConsumableCondition condition, ConsumableLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        Locked(() =>
        {
            if (_consumables.ContainsKey(id))
            {
                throw new InvalidOperationException($"消耗品 {id} はすでに登録されています。");
            }

            Put(new ConsumableView(id, variety, kind, condition, location));
            NoteArrival(id, location);
        });
    }

    public ConsumableView GetConsumable(ConsumableId id) => Locked(() => Consumable(id));

    /// <summary>消耗品の今の様子。登録されていなければ（出庫して記録から消えたものなど）false。</summary>
    public bool TryGetConsumable(ConsumableId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConsumableView? view)
    {
        var found = Locked(() => _consumables.GetValueOrDefault(id));
        view = found;
        return found is not null;
    }

    ConsumableLocation IConsumablesPlanning.LocationOf(ConsumableId id) => Locked(() => Consumable(id).Location);

    ConsumableVariety IConsumablesPlanning.VarietyOf(ConsumableId id) => Locked(() => VarietyOf(Consumable(id)));

    ConsumableVariety IConsumablesPlanning.VarietyOrUnknown(ConsumableId id) =>
        Locked(() => _consumables.TryGetValue(id, out var consumable) ? VarietyOf(consumable) : ConsumableVariety.Unknown);

    IReadOnlyList<ConsumableKind> IConsumablesPlanning.KindsOf(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return Locked(() => ids.Select(id => Consumable(id).Kind).OfType<ConsumableKind>().ToArray());
    }

    // ---- 不足と回収の判断 ----

    /// <summary>
    /// 装置のストッカーの設定（品種ごとにストックしておく個数）を変える。装置ごとの優先度は、どの品種にも設定しない。
    /// </summary>
    /// <returns>保存したか。個数の合計がスロットの数を超えていたら、保存しない。</returns>
    public Task<StockerSettingResult> SetStockerSettingAsync(DeviceId device, IReadOnlyDictionary<VarietyId, int> counts, CancellationToken cancellationToken) =>
        SetStockerSettingAsync(device, counts, new Dictionary<VarietyId, DevicePriority>(), cancellationToken);

    /// <summary>
    /// 装置のスロットのストッカーの設定（品種ごとにストックしておく個数と、装置ごとの優先度）を変える。プレートの置き場所の設定は、そのままにする。
    /// </summary>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ。設定にない品種には付けられない）。</param>
    /// <returns>保存したか。個数の合計がスロットの数を超えているなどで、保存しないこともある。</returns>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceId device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        CancellationToken cancellationToken) =>
        SetStockerSettingCoreAsync(device, counts, priorities, places: null, cancellationToken);

    /// <summary>
    /// 装置のストッカーの設定を、スロットの設定とプレートの置き場所ごとの設定のまとめて変える（docs/domain.md「装置のストッカー」）。
    /// </summary>
    /// <param name="places">プレートの置き場所ごとの設定（設定する置き場所だけ。ない置き場所は設定なしになる）。</param>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceId device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting> places,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(places);
        return SetStockerSettingCoreAsync(device, counts, priorities, places, cancellationToken);
    }

    /// <param name="places">置き場所ごとの設定。null なら、今の置き場所の設定のまま。</param>
    private async Task<StockerSettingResult> SetStockerSettingCoreAsync(
        DeviceId device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting>? places,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);

        var canceled = new List<PlateRequestRecord>();
        var result = await LockedAsync(() =>
        {
            var layout = Layout(device);
            var current = _settings.GetValueOrDefault(device) ?? DeviceStockerSetting.Empty;
            var setting = new DeviceStockerSetting(counts, priorities, places ?? current.Places);
            if (Refusal(layout, setting) is { } refusal)
            {
                return refusal;
            }

            canceled.AddRange(ApplyPlaceSettingChanges(device, current, setting));
            _persistence.SaveStockerSetting(device, setting.Counts, setting.Priorities, setting.Places);
            _settings[device] = setting;
            _setupErrors.Remove(device); // 設定を変えたら、段取り替えのエラーは片付いたものとする
            return StockerSettingResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        if (result == StockerSettingResult.Saved)
        {
            await CancelPlatesAsync(canceled, cancellationToken).ConfigureAwait(false);
            await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 装置から、中古品の廃棄リクエストが来た。
    /// </summary>
    public async Task RequestDiscardAsync(DeviceId device, ConsumableId id, CancellationToken cancellationToken)
    {
        await LockedAsync(() =>
        {
            if (Consumable(id).Location is not InStocker stocker || stocker.Device != device)
            {
                throw new InvalidOperationException($"消耗品 {id} は装置 {device} のストッカーにありません。");
            }

            _discards[id] = device;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 装置の設定と中身を比べ、不足と回収を判断する。設定がまだない装置は、不足も回収もないものとする（不整合の回収だけを返す）。
    /// </summary>
    /// <remarks>
    /// 取り込み中の元のスロットは、届ける数の上限では空きとして数える（足りなければ入れ先に使うため）。
    /// </remarks>
    public DeviceNeeds EvaluateDevice(DeviceId device) => Locked(() => Evaluate(device));

    /// <summary>装置の不足と回収を判断する（ロックの中で呼ぶ）。</summary>
    private DeviceNeeds Evaluate(DeviceId device)
    {
        var layout = Layout(device);
        var capacity = layout.SlotsPerStocker.Sum();
        var inStocker = _consumables.Values.Where(c => c.Location is InStocker s && s.Device == device).ToArray();
        var atTransferUnit = _consumables.Values.Where(c => c.Location is AtTransferUnit u && u.Device == device).ToArray();
        var lostAtSlot = _consumables.Values.Where(c => c.Location is LostInSlot u && u.Device == device).ToArray();
        var reserved = _deliveries.Where(pair => pair.Value == device).Select(pair => _consumables[pair.Key]).ToArray();

        var free = Math.Max(0, capacity - inStocker.Length - atTransferUnit.Length - lostAtSlot.Length - reserved.Length);
        var mismatches = lostAtSlot
            .Where(c => !_recoveries.Contains(c.Id))
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new DeviceRecovery(c.Id, VarietyOf(c), KnownKind(c), RecoveryReason.Mismatch))
            .ToArray();
        if (!_settings.TryGetValue(device, out var deviceSetting))
        {
            return new DeviceNeeds(new Dictionary<VarietyId, int>(), mismatches, free);
        }

        // 届ける途中：届ける予約をしたものと、受け渡し部にある新品
        var inbound = reserved
            .Concat(atTransferUnit.Where(c => c.Condition == ConsumableCondition.New))
            .Where(c => c.Variety is not null)
            .GroupBy(c => c.Variety!)
            .ToDictionary(g => g.Key, g => g.Count());
        var evaluation = StockerEvaluator.Evaluate(
            new StockerSetting(deviceSetting.Counts, capacity),
            new StockerContents(
                inStocker
                    .Where(c => c.Variety is not null)
                    .Select(c => new StockedItem(c.Id, c.Variety!, c.Condition))
                    .ToArray(),
                inbound,
                _recoveries));

        var discards = inStocker
            .Where(c => _discards.ContainsKey(c.Id) && !_recoveries.Contains(c.Id))
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new DeviceRecovery(c.Id, VarietyOf(c), KnownKind(c), RecoveryReason.Discard));
        var recoveries = mismatches
            .Concat(evaluation.Recoveries.Select(r =>
            {
                var c = _consumables[r.Id];
                return new DeviceRecovery(c.Id, VarietyOf(c), KnownKind(c), r.Reason);
            }))
            .Concat(discards)
            .ToArray();

        return new DeviceNeeds(evaluation.Shortages, recoveries, free);
    }

    // ---- ステーションの在庫と予約 ----

    /// <summary>
    /// ステーションにある、届けられるその品種の新品（予約していないもの）。入庫した順に返す。
    /// </summary>
    /// <remarks>指名された消耗品は、指名した装置の候補（<see cref="GetDesignated"/>）なので、ここには入れない。</remarks>
    public IReadOnlyList<StationStock> GetStationStock(VarietyId variety) => Locked(() =>
    {
        ForgetInvalidDesignations();
        return _consumables.Values
            .Where(c => c.Variety == variety && IsDeliverable(c) && !_deliveries.ContainsKey(c.Id) && !_designations.ContainsKey(c.Id) && !IsOnMadePlate(c.Id))
            .OrderBy(c => ArrivalOrder(c.Id))
            .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))
            .ToArray();
    });

    /// <summary>
    /// 搬送を取りやめて、AGV が積んだまま止まっている消耗品（その搬送で積み込んだもの。ID の順）。
    /// </summary>
    public IReadOnlyList<CarriedConsumable> GetCarried(TransportId transport) => Locked(() =>
        _consumables.Values
            .Where(c => c.Location is OnAgv onAgv && onAgv.Transport == transport)
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new CarriedConsumable(
                c.Id,
                VarietyOf(c),
                Deliverable: c is { Condition: ConsumableCondition.New, NeedsCheck: false, Variety: not null },
                ReservedFor: _deliveries.TryGetValue(c.Id, out var device) ? DeviceTarget.To(device) : DeviceTarget.None))
            .ToArray());

    /// <summary>
    /// 消耗品を、装置へ届けるものとして予約する。届ける途中の数に入り、ステーションの在庫から外れる。
    /// </summary>
    public void ReserveForDelivery(DeviceId device, IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Locked(() =>
        {
            Layout(device);
            foreach (var id in ids)
            {
                Consumable(id);
                _deliveries[id] = device;
            }
        });
    }

    /// <summary>
    /// 消耗品を、回収するものとして予約する。もう一度は回収を頼まず、不足の数にも空きの数にも入れない。
    /// </summary>
    public void ReserveForRecovery(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Locked(() =>
        {
            foreach (var id in ids)
            {
                Consumable(id);
                _recoveries.Add(id);
            }
        });
    }

    /// <summary>
    /// 届ける・回収する予約を解く（搬送の要求を取りやめたとき）。
    /// </summary>
    public void ReleaseReservations(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Locked(() =>
        {
            foreach (var id in ids)
            {
                _deliveries.Remove(id);
                _recoveries.Remove(id);
            }
        });
    }

    /// <summary>
    /// 上位システムに補充を頼む。頼んでまだ入庫されていない数を引いたぶんだけ頼む（1以上のときだけ）。
    /// </summary>
    /// <param name="quantity">今足りない数。</param>
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        return LockedAsync(
            () =>
            {
                var more = quantity - _outstanding.GetValueOrDefault(variety);
                if (more <= 0)
                {
                    return Task.CompletedTask;
                }

                _outstanding[variety] = quantity;
                return upstream.RequestReplenishmentAsync(variety, more, cancellationToken);
            },
            cancellationToken);
    }

    // ---- 受け渡し ----

    /// <summary>
    /// 配車から、搬送の許可を出してほしいと頼まれた。消耗品の搬送なら、装置やステーションに許可を出す。
    /// 装置で降ろすときは、空いているうち番号が一番小さいスロットを入れ先に決めて渡す。
    /// </summary>
    internal async Task OnTransferPermissionRequestedAsync(TransferPermissionRequested requested, CancellationToken cancellationToken)
    {
        if (requested.Requester != Requester)
        {
            return; // ほかのコンテキストが頼んだ搬送
        }

        TransferPermissionRefused? refused = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (device, station) = Endpoints.Parse(requested.Endpoint);
            if (requested.CargoRefs is [var only] && PlateCargo.TryParse(only, out var plate))
            {
                await GrantPlateTransferAsync(requested, plate, cancellationToken).ConfigureAwait(false);
                return;
            }

            var cargo = requested.CargoRefs.Select(value => new ConsumableId(value)).ToArray();
            if (device is { } deviceId)
            {
                switch (DecideSlots(deviceId, requested.Side, cargo))
                {
                    case SlotsDecided { Slots: var slots }:
                        _pending[requested.Transport] = new PendingTransfer(deviceId, null, requested.Side, cargo, slots.ToDictionary(s => s.Consumable, s => s.Slot));
                        await devices.GrantTransferAsync(deviceId, requested.Transport, requested.Side, slots, cancellationToken).ConfigureAwait(false);
                        break;
                    case SlotsRefused refusal:
                        // 許可を出さない（搬送は受け渡し待ちのまま止まる）
                        refused = new TransferPermissionRefused(
                            EventMetadata.Start($"transport:{requested.Transport}", timeProvider), requested.Transport, deviceId, refusal.Reason, refusal.Consumables);
                        break;
                    default:
                        throw new InvalidOperationException("想定していないスロットの決め方の結果です。");
                }
            }
            else
            {
                var stationId = station!;
                _pending[requested.Transport] = new PendingTransfer(null, stationId, requested.Side, cargo, []);
                await stations.GrantTransferAsync(stationId, requested.Transport, requested.Side, cargo, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (refused is not null)
        {
            await publisher.PublishAsync(refused, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 配車から、割り当てたあとの搬送を取りやめたと知らされた。受け渡しの途中で中断した搬送を取りやめたなら
    /// （装置やステーションが、どこまで出し入れしたかわからない）、受け渡しの許可を打ち切り、その消耗品を所在不明にする。
    /// 消耗品の搬送でなければ扱わない。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != Requester || !canceled.CargoLost)
        {
            return;
        }

        var abandoned = await LockedAsync(() =>
        {
            if (!_pending.Remove(canceled.Transport, out var pending))
            {
                return false; // 許可を出していない（断った、など）
            }

            foreach (var id in pending.Expected.Where(_consumables.ContainsKey))
            {
                MarkLost(id);
            }

            AbandonPlateTransfer(pending);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        if (abandoned)
        {
            await PublishStockChangedAsync($"transport:{canceled.Transport}", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 装置やステーションから、受け渡しの完了の通知が来た。通知の ID を正として所在を更新し、配車に伝える。
    /// </summary>
    /// <param name="transferred">出し入れした消耗品の ID。</param>
    public async Task<TransferReport> ReportTransferCompletedAsync(
        TransportId transport, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transferred);

        TransferReport report;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_pending.Remove(transport, out var pending))
            {
                throw new InvalidOperationException($"搬送 {transport} には、受け渡しの許可を出していません。");
            }

            var unknown = transferred.Where(id => !_consumables.ContainsKey(id)).ToArray();
            foreach (var id in transferred.Except(unknown))
            {
                var location = LocationAfter(pending, transport, id);
                Put(_consumables[id] with { Location = location });
                NoteArrival(id, location);
                ForgetReservations(pending, id);
            }

            // できる前に積んだプレートは、積んだものが中身（食い違いにはしない）
            var expected = pending.Plate is not null && pending.Side == TransferSide.Load && pending.Expected.Count == 0 ? transferred : pending.Expected;
            report = new TransferReport(
                Missing: expected.Except(transferred).ToArray(),
                Unexpected: transferred.Except(unknown).Except(expected).ToArray(),
                UnknownIds: unknown);
            CompletePlateTransfer(pending, transferred);
        }
        finally
        {
            _gate.Release();
        }

        await dispatching.ReportTransferCompletedAsync(transport, cancellationToken).ConfigureAwait(false);
        await PublishStockChangedAsync($"transport:{transport}", cancellationToken).ConfigureAwait(false);
        if (report.HasMismatch)
        {
            await publisher.PublishAsync(
                new TransferMismatched(EventMetadata.Start($"transport:{transport}", timeProvider), transport, report.Missing, report.Unexpected, report.UnknownIds),
                cancellationToken).ConfigureAwait(false);
        }

        return report;
    }

    // ---- 内部 ----

    /// <summary>
    /// 装置で降ろしたら届ける予約を、装置から積み込んだら回収の予約と廃棄リクエストを外す（もう所在で数えられるため）。
    /// </summary>
    private void ForgetReservations(PendingTransfer pending, ConsumableId id)
    {
        if (pending.Device is null)
        {
            return;
        }

        if (pending.Side == TransferSide.Unload)
        {
            _deliveries.Remove(id);
        }
        else
        {
            _recoveries.Remove(id);
            _discards.Remove(id);
        }
    }

    /// <summary>
    /// ステーションに入ったら、入庫した順の番号と日時を付ける。
    /// </summary>
    private void NoteArrival(ConsumableId id, ConsumableLocation location)
    {
        if (location is AtStation)
        {
            _arrivals[id] = new Arrival(_nextArrival++, timeProvider.GetUtcNow());
        }
    }

    /// <summary>入庫した順の番号（ステーションに入っていなければ 0）。</summary>
    private long ArrivalOrder(ConsumableId id) => _arrivals.TryGetValue(id, out var arrival) ? arrival.Order : 0;

    /// <summary>装置からの通知が記録と食い違っていたら、知らせる。</summary>
    private async Task PublishMismatchAsync(DeviceId device, DeviceReportKind kind, NotificationReport report, CancellationToken cancellationToken)
    {
        if (report.Mismatched.Count > 0)
        {
            await publisher.PublishAsync(
                new DeviceReportMismatched(EventMetadata.Start($"device:{device}", timeProvider), device, kind, report.Mismatched), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>ステーションからの知らせが記録と食い違っていたら、知らせる。</summary>
    private async Task PublishMismatchAsync(StationId station, StationReportKind kind, NotificationReport report, CancellationToken cancellationToken)
    {
        if (report.Mismatched.Count > 0)
        {
            await publisher.PublishAsync(
                new StationReportMismatched(EventMetadata.Start($"station:{station}", timeProvider), station, kind, report.Mismatched), cancellationToken).ConfigureAwait(false);
        }
    }

    private Task PublishStockChangedAsync(string correlationId, CancellationToken cancellationToken) =>
        publisher.PublishAsync(new StockChanged(EventMetadata.Start($"stock:{correlationId}", timeProvider)), cancellationToken);

    /// <summary>装置にある消耗品の消耗品の種類（装置にあるものは、必ずわかっている）。</summary>
    private static ConsumableKind KnownKind(ConsumableView consumable) =>
        consumable.Kind ?? throw new InvalidOperationException($"消耗品 {consumable.Id} の消耗品の種類がわかりません。");

    private ConsumableView Consumable(ConsumableId id) =>
        _consumables.TryGetValue(id, out var consumable)
            ? consumable
            : throw new InvalidOperationException($"消耗品 {id} は登録されていません。");

    private DeviceLayout Layout(DeviceId device) =>
        _devices.TryGetValue(device, out var layout)
            ? layout
            : throw new InvalidOperationException($"装置 {device} は登録されていません。");

    private ConsumableKindSettings KindSettings(ConsumableKind kind) =>
        _kinds.TryGetValue(kind, out var settings)
            ? settings
            : throw new InvalidOperationException($"消耗品の種類 {kind.Name} は、まだ決めていません。");

    private ConsumableKind VarietyKind(VarietyId variety) =>
        _varieties.TryGetValue(variety, out var setting)
            ? setting.Kind
            : throw new InvalidOperationException($"品種 {variety} は登録されていません。");

    private void AddProcessType(ProcessTypeId processType)
    {
        if (!_processTypes.Add(processType))
        {
            throw new InvalidOperationException($"加工の種類 {processType} はすでに登録されています。");
        }
    }

    /// <summary>消耗品の種類の設定を加える。加工の種類と、プレート搬送ならプレートの種類が、登録されていること。</summary>
    private void AddKind(ConsumableKindSettings settings)
    {
        if (CannotUse(settings) is { } reason)
        {
            throw new InvalidOperationException($"消耗品の種類 {settings.Kind.Name} の設定に使えません（{reason}）。");
        }

        Add(_kinds, settings.Kind, settings, "消耗品の種類");
    }

    /// <summary>設定に使う加工の種類かプレートの種類が登録されていなければ、そのわけ。使えれば null。</summary>
    private string? CannotUse(ConsumableKindSettings settings)
    {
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
    private StockerSettingResult? Refusal(DeviceLayout layout, DeviceStockerSetting setting)
    {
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

        return setting.Places.Values.Any(place => place.Total > PlaceCapacity(place, kind => KindSettings(kind), plate => _plateTypes[plate].Capacity))
            ? StockerSettingResult.ExceedsPlateCapacity
            : null;
    }

    /// <summary>
    /// 置き場所の設定の品種の消耗品の種類のプレート1枚に載る個数。設定が空なら、上限なし。
    /// 消耗品の種類とプレートの種類の設定は、引数で受け取る（設定を変える前に、変えたあとで確かめるため）。
    /// </summary>
    private int PlaceCapacity(PlatePlaceSetting place, Func<ConsumableKind, ConsumableKindSettings> kindSettings, Func<PlateTypeId, int> plateCapacity) =>
        place.Counts.Keys.Select(VarietyKind).FirstOrDefault() is { } kind
            ? kindSettings(kind).Carriage switch
            {
                PlateCarriage plate => plateCapacity(plate.Plate),
                var other => throw new InvalidOperationException($"置き場所に、プレート搬送でない消耗品の種類 {kind.Name} があります（{other}）。"),
            }
            : int.MaxValue;

    /// <summary>
    /// 消耗品の種類かプレートの種類の設定を変えたら、どれかの置き場所の設定の合計が1枚に載る個数を超えるか。
    /// </summary>
    private bool PlacesWouldExceed(Func<ConsumableKind, ConsumableKindSettings> kindSettings, Func<PlateTypeId, int> plateCapacity) =>
        _settings.Values
            .SelectMany(setting => setting.Places.Values)
            .Any(place => place.Total > PlaceCapacity(place, kindSettings, plateCapacity));

    private void AddVariety(VarietyId variety, ConsumableKind kind)
    {
        KindSettings(kind);
        Add(_varieties, variety, new VarietySetting(kind), "品種");
    }

    /// <summary>
    /// 装置ごとの優先度（docs/domain.md「搬送の優先度」）。ストッカーの設定のその品種の優先度で、設定していないか、設定にない品種なら順位なし。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    public DevicePriority PriorityOf(DeviceId device, VarietyId variety) => Locked(() =>
    {
        Layout(device);
        return _settings.TryGetValue(device, out var setting) ? setting.PriorityOf(variety) : DevicePriority.Unranked;
    });

    private async Task LockedAsync(Action action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            action();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> LockedAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return action();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LockedAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ConsumableLocation LocationAfter(PendingTransfer pending, TransportId transport, ConsumableId id) =>
        pending.Side == TransferSide.Load
            ? new OnAgv(transport)
            : pending is { Device: { } plateDevice, Place: { } place }
                ? new OnPlate(plateDevice, place)
            : pending.Device is { } device
                ? new AtTransferUnit(device, pending.Slots.TryGetValue(id, out var slot) ? SlotHint.At(slot) : SlotHint.None)
                : new AtStation(pending.Station!);

    /// <summary>
    /// 入れ先のスロットを、空いているうち番号が一番小さいものから決める。消耗品があるスロットと、入れ先に決めたスロットは使わない。
    /// 空いているスロットが足りなければ、取り込み中の元のスロットも番号の順に使う。
    /// </summary>
    private SlotDecision AllocateSlots(DeviceId device, ConsumableId[] cargo)
    {
        var layout = Layout(device);

        var taken = _consumables.Values
            .Select(c => c.Location switch
            {
                InStocker stocker when stocker.Device == device => stocker.Slot,
                AtTransferUnit unit when unit.Device == device => SlotOf(unit.PlannedSlot),
                LostInSlot lost when lost.Device == device => lost.Slot,
                _ => null,
            })
            .OfType<SlotRef>()
            .Concat(_pending.Values.Where(p => p.Device == device && p.Side == TransferSide.Unload).SelectMany(p => p.Slots.Values))
            .ToHashSet();
        var homes = _consumables.Values
            .Select(c => c.Location is InProcessing processing && processing.Device == device ? SlotOf(processing.HomeSlot) : null)
            .OfType<SlotRef>()
            .ToHashSet();

        var available = layout.AllSlots
            .Where(slot => !taken.Contains(slot))
            .OrderBy(slot => homes.Contains(slot))
            .ThenBy(layout.SlotRankKey)
            .ThenBy(slot => slot)
            .ToArray();
        return available.Length < cargo.Length
            ? new SlotsRefused(TransferRefusalReason.NotEnoughFreeSlots, cargo)
            : new SlotsDecided([.. cargo.Select((id, index) => new CargoSlot(id, available[index]))]);
    }

    /// <summary>
    /// 装置での受け渡しのスロットを決める。降ろすときは入れ先、回収するときは取り出すスロット。決められなければ断る。
    /// </summary>
    private SlotDecision DecideSlots(DeviceId device, TransferSide side, ConsumableId[] cargo)
    {
        switch (side)
        {
            case TransferSide.Unload:
                return AllocateSlots(device, cargo);
            case TransferSide.Load:
                var missing = cargo.Where(id => !TryGetStockerSlot(device, id, out _)).ToArray();
                if (missing.Length > 0)
                {
                    return new SlotsRefused(TransferRefusalReason.NotInStocker, missing);
                }

                return new SlotsDecided([.. cargo.Select(id => TryGetStockerSlot(device, id, out var slot) ? new CargoSlot(id, slot) : throw new InvalidOperationException($"消耗品 {id} はストッカーにありません。"))]);
            default:
                throw new ArgumentOutOfRangeException(nameof(side), side, "想定していない受け渡しの向きです。");
        }
    }

    /// <summary>
    /// 回収で取り出すスロット。その装置のストッカーにあるものと、照合のエラーなどで現物がスロットにあるとわかっている所在不明のもの。
    /// </summary>
    private bool TryGetStockerSlot(DeviceId device, ConsumableId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SlotRef? slot)
    {
        switch (_consumables.TryGetValue(id, out var consumable) ? consumable.Location : null)
        {
            case InStocker stocker when stocker.Device == device:
                slot = stocker.Slot;
                return true;
            case LostInSlot lost when lost.Device == device:
                slot = lost.Slot;
                return true;
            default:
                slot = null;
                return false;
        }
    }

    /// <summary>装置での受け渡しのスロットを決めた結果。</summary>
    private abstract record SlotDecision;

    /// <summary>スロットを決めた。</summary>
    private sealed record SlotsDecided(CargoSlot[] Slots) : SlotDecision;

    /// <summary>決められないので、許可を断る。</summary>
    private sealed record SlotsRefused(TransferRefusalReason Reason, ConsumableId[] Consumables) : SlotDecision;

    private static void Add<TKey, TValue>(Dictionary<TKey, TValue> items, TKey key, TValue value, string kind)
        where TKey : notnull
    {
        if (!items.TryAdd(key, value))
        {
            throw new InvalidOperationException($"{kind} {key} はすでに登録されています。");
        }
    }

    // ---- これまでの動き ----

    /// <summary>
    /// 消耗品のこれまでの動きを、新しい順に読む（docs/domain.md「消耗品のこれまでの動き」）。削除した消耗品の記録も、同じ ID で読める。
    /// </summary>
    /// <param name="skip">新しいほうから読み飛ばす件数（0以上）。</param>
    /// <param name="take">読む件数（1以上）。</param>
    public ConsumableHistoryPage ReadHistory(ConsumableId id, int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        return _history.Read(id, skip, take);
    }

    /// <summary>残す期間より古い記録を消す。</summary>
    /// <param name="retention">残す期間（0より長い）。</param>
    public void PurgeHistory(TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        _history.DeleteOlderThan(timeProvider.GetUtcNow() - retention);
    }

    /// <summary>
    /// 消耗品の様子を置き換え（なければ加え）、変わり方（所在、新品・中古品、入れ先のスロット、要確認）を、これまでの動きに残す。
    /// 手入力のように、何をしたかを別に残すときは使わない。
    /// </summary>
    private void Put(ConsumableView after)
    {
        var before = _consumables.GetValueOrDefault(after.Id);
        NoteDeparture(after.Id, before?.Location, after.Location);
        _consumables[after.Id] = after;
        Record(after.Id, HistoryChanges.Between(before is null ? null : StateOf(before), StateOf(after)));
    }

    /// <summary>ステーションを出たら、出したステーションを覚える（回収したものを返す先）。</summary>
    private void NoteDeparture(ConsumableId id, ConsumableLocation? before, ConsumableLocation after)
    {
        if (before is AtStation from && after is not AtStation)
        {
            _origins[id] = from.Station;
        }
    }

    /// <summary>消耗品を記録から消し（システムの外に出た）、これまでの動きに残す。</summary>
    /// <returns>消した消耗品。記録になければ null。</returns>
    private ConsumableView? Drop(ConsumableId id)
    {
        if (!_consumables.Remove(id, out var removed))
        {
            return null;
        }

        _origins.Remove(id);

        Record(id, HistoryChanges.Between(StateOf(removed), null));
        return removed;
    }

    /// <summary>これまでの動きに、今の日時で残す。</summary>
    private void Record(ConsumableId id, IEnumerable<HistoryChange> changes)
    {
        var at = timeProvider.GetUtcNow();
        var entries = changes.Select(change => new ConsumableHistoryEntry(id, at, change)).ToArray();
        if (entries.Length > 0)
        {
            _history.Append(entries);
        }
    }

    private static ConsumableState StateOf(ConsumableView view) => new(view.Location, view.Condition, view.Check);

    private void Locked(Action action) => Locked(() =>
    {
        action();
        return true;
    });

    private T Locked<T>(Func<T> action)
    {
        _gate.Wait();
        try
        {
            return action();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>ステーションに入った順の番号と日時。</summary>
    private sealed record Arrival(long Order, DateTimeOffset At);

    /// <summary>
    /// 許可を出して、完了の通知を待っている受け渡し。
    /// </summary>
    private sealed record PendingTransfer(
        DeviceId? Device,
        StationId? Station,
        TransferSide Side,
        IReadOnlyList<ConsumableId> Expected,
        Dictionary<ConsumableId, SlotRef> Slots)
    {
        /// <summary>プレートの搬送なら、頼んだプレート。</summary>
        public PlateRequestId? Plate { get; init; }

        /// <summary>装置でプレートを降ろすなら、置き場所の番号。</summary>
        public int? Place { get; init; }
    }

    /// <summary>ほかのコンテキストに見せる品種（わからないこともある）。</summary>
    private static ConsumableVariety VarietyOf(ConsumableView consumable) =>
        consumable.Variety is { } variety ? ConsumableVariety.Of(variety) : ConsumableVariety.Unknown;

    /// <summary>決まっていればそのスロット。</summary>
    private static SlotRef? SlotOf(SlotHint hint) => hint switch
    {
        KnownSlot known => known.Slot,
        NoSlot => null,
        _ => throw new ArgumentOutOfRangeException(nameof(hint), hint, "知らないスロットの決まり方です。"),
    };
}
