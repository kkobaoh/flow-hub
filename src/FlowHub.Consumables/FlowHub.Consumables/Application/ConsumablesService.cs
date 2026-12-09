using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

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

    internal static ConsumableView From(ConsumableItem item) => new(item.Id, item.Variety, item.Kind, item.Condition, item.Location, item.Check);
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
    ITransferDesk transfers,
    IStationGateway stations,
    IUpstreamGateway upstream,
    IEventPublisher publisher,
    TimeProvider timeProvider,
    IConsumablesPersistence? persistence = null,
    IConsumableHistoryStore? history = null,
    IDeviceRegistry? deviceRegistry = null,
    IStationRegistry? stationRegistry = null) : IConsumablesPlanning, IDisposable
{
    /// <summary>消耗品のこれまでの動きの保存先。省略したら、残さない。</summary>
    /// <summary>受け渡しの許可を断った搬送と、そのときの頼み（頼み直しに使う）と、最後に断ったわけ。許可するか取りやめたら忘れる。メモリーにだけ持つ。</summary>
    private readonly Dictionary<TransportId, (TransferPermissionRequested Requested, RefusedTransfer Refusal)> _refused = [];

    /// <summary>ストッカーが詰まっていると知らせた装置（詰まりが解けるまで、もう知らせない。メモリーにだけ持つ）。</summary>
    private readonly HashSet<DeviceSerialNumber> _jamNoticed = [];

    private readonly IConsumableHistoryStore _history = history ?? NoConsumableHistory.Instance;

    /// <summary>実行中に変わる構成のデータ（ストッカーの設定、入庫の予定）の保存先。省略したら、何も保存しない。</summary>
    private readonly IConsumablesPersistence _persistence = persistence ?? NoConsumablesPersistence.Instance;

    /// <summary>消耗品の搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = ConsumablesTransports.Requester;

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>構成（加工の種類、プレートの種類、消耗品の種類、品種、装置、ステーション、ストッカーの設定）。互いの決まりは構成が確かめる。</summary>
    private readonly ConsumablesCatalog _catalog = new();

    /// <summary>消耗品の台帳（記録、予約、指名、入庫した順）。変わり方の決まりは台帳が持ち、ここは保存、通信、イベント、これまでの動きを受け持つ。</summary>
    private readonly ConsumableLedger _ledger = new();
    private readonly Dictionary<TransportId, PendingTransfer> _pending = [];

    /// <summary>
    /// 受け渡しの完了を受けた搬送（同じ知らせが重なって届いたときに、2回目を見分けるため）。新しいほうから決まった数だけ覚える。
    /// </summary>
    private readonly CompletedTransfers _completedTransfers = new(capacity: 1000);

    /// <summary>補充の頼みと、入庫の予定の台帳。</summary>
    private readonly ReplenishmentBook _replenishment = new();

    /// <summary>ステーションの選び方。</summary>
    private StationSelectionRule _stationSelection = StationSelectionRule.Nearest;

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    private PlateCarrier _plateCarrier = PlateCarrier.NotSet;

    public void Dispose() => _gate.Dispose();

    // ---- 登録と参照 ----

    /// <summary>
    /// 保存しておいた構成のデータを読み込む（起動したとき）。もう一度は保存しない。
    /// </summary>
    /// <returns>
    /// 再起動したときに、記録で AGV の中にあったので所在不明にした消耗品（積んだ搬送が残らないので、どこにあるか決まらない。基本の原則2）。
    /// </returns>
    public IReadOnlyList<ConsumableId> LoadConfiguration(ConsumablesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Locked(() =>
        {
            foreach (var processType in configuration.ProcessTypes)
            {
                _catalog.RegisterProcessType(processType);
            }

            foreach (var plateType in configuration.PlateTypes)
            {
                _catalog.RegisterPlateType(plateType);
            }

            foreach (var kind in configuration.Kinds)
            {
                _catalog.RegisterKind(kind);
            }

            foreach (var variety in configuration.Varieties)
            {
                _catalog.RegisterVariety(variety.Variety, variety.Kind);
            }

            foreach (var device in configuration.Devices)
            {
                _catalog.RegisterDevice(device);
            }

            foreach (var station in configuration.Stations)
            {
                _catalog.RegisterStation(station);
            }

            foreach (var setting in configuration.StockerSettings)
            {
                Layout(setting.Device);
                _catalog.PutSetting(setting.Device, new DeviceStockerSetting(setting.Counts, setting.Priorities, setting.Places));
            }

            _stationSelection = configuration.StationSelection;
            _plateCarrier = configuration.PlateCarrier;
            var started = timeProvider.GetUtcNow();
            foreach (var since in configuration.PlateNeededSince)
            {
                Layout(since.Device);
                _platePlaces.NoteSettingChanged(since.Device, since.Place, since.Since);
            }

            foreach (var (device, setting) in _catalog.Settings)
            {
                foreach (var place in setting.Places.Keys.Where(p => !configuration.PlateNeededSince.Any(n => n.Device == device && n.Place == p)))
                {
                    // 残していなければ（この仕組みより前の DB）、空いた時刻はわからない。並べる順のために起動した時刻を使うが、
                    // 推測なので DB には残さない（事実として残さない。基本の原則2）
                    _platePlaces.NoteSettingChanged(device, place, started);
                }
            }

            LoadPlateRequests(configuration.PlateRequests);
            foreach (var placed in configuration.PlacedPlates)
            {
                Layout(placed.Device);
                _platePlaces.Place(placed.Device, placed.Place, placed.PlateType);
            }

            foreach (var recovery in configuration.PlateRecoveries)
            {
                _platePlaces.RestoreRecovery(recovery.Device, recovery.Place, recovery.DecidedAt, recovery.Reason);
            }

            foreach (var refused in configuration.RefusedStations)
            {
                Station(refused);
                _stationPlates.NoteRefused(refused);
            }
            foreach (var empty in configuration.EmptyPlates)
            {
                Station(empty.Station);
                _stationPlates.Restore(empty.Station, empty.PlateType, empty.Count);
            }

            foreach (var number in configuration.EmptyPlatesReportNumbers)
            {
                Station(number.Station);
                _stationPlates.RestoreReportNumber(number.Station, number.Last);
            }

            foreach (var arrival in configuration.ExpectedArrivals)
            {
                VarietyKind(arrival.Variety);
                _replenishment.Expect(arrival.Consumable, arrival.Variety);
            }

            // 消耗品と補充待ち。届ける・回収する予約は残していない（搬送が残らないので、スタートしたら判断し直す）
            foreach (var record in configuration.Consumables)
            {
                _ledger.Restore(record);
                if (record.ArrivedUnregistered)
                {
                    _replenishment.RestoreArrivedUnregistered(record.Id);
                }
            }

            foreach (var outstanding in configuration.OutstandingReplenishments)
            {
                _replenishment.RestoreOutstanding(outstanding.Variety, outstanding.Count);
            }

            // AGV の中にあったものは、積んだ搬送が残らないので、どこにあるか決まらない。所在不明にして、人の確認を待つ（DB にも残す）
            ConsumableId[] lost = [.. configuration.Consumables.Where(r => r.Location is OnAgv).Select(r => r.Id)];
            foreach (var id in lost)
            {
                MarkLost(id);
            }

            return (IReadOnlyList<ConsumableId>)lost;
        });
    }

    /// <summary>
    /// ロックを外す（ロックを取る入り口は、すべてここを通る）。外す前に、ロックの中で変わった消耗品と補充待ちを DB に残す
    /// （後始末を1か所にまとめる。AGENTS.md「副作用の分離」）。
    /// </summary>
    private void ReleaseGate()
    {
        try
        {
            foreach (var id in _ledger.TakeChanged().Concat(_replenishment.TakeChangedConsumables()).Distinct())
            {
                if (_ledger.RecordOf(id, _replenishment.IsArrivedUnregistered(id)) is { } record)
                {
                    _persistence.SaveConsumable(record);
                }
                else
                {
                    _persistence.DeleteConsumable(id);
                }
            }

            foreach (var outstanding in _replenishment.TakeChangedOutstanding())
            {
                _persistence.SaveOutstandingReplenishment(outstanding.Variety, outstanding.Count);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 品種と、その品種が属する消耗品の種類を登録する。消耗品の種類は、先に決めておく。
    /// </summary>
    public void RegisterVariety(VarietyId variety, ConsumableKind kind) => Locked(() => _catalog.RegisterVariety(variety, kind));

    /// <summary>登録されている装置（登録した順）。</summary>
    public IReadOnlyList<DeviceSerialNumber> Devices => Locked(() => _catalog.Devices.Keys.ToArray());

    /// <summary>登録されているステーション（登録した順）。</summary>
    public IReadOnlyList<StationSerialNumber> Stations => Locked(() => _catalog.Stations.Keys.ToArray());

    public TransferEndpoint DeviceEndpoint(DeviceSerialNumber device) =>
        Locked(() => new TransferEndpoint(Layout(device).TransferPanel, Endpoints.Device(device)));

    public TransferEndpoint StationEndpoint(StationSerialNumber station) =>
        Locked(() => new TransferEndpoint(
            _catalog.Stations.TryGetValue(station, out var layout) ? layout.TransferPanel : throw new InvalidOperationException($"ステーション {station} は登録されていません。"),
            Endpoints.Station(station)));

    /// <summary>専用 AGV 搬送の消耗品の種類にあるキャリアの種類と、プレートを運ぶキャリアの種類（重ねず、ID の順）。AGV に付けるキャリアの種類は、ここから選ぶ。</summary>
    public IReadOnlyList<CarrierTypeId> CarrierTypes =>
        Locked(() => _catalog.Kinds.Values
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
    public IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind) => Locked(() =>
        _catalog.Stations.Values.Where(s => s.Handles(kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray());

    /// <summary>消耗品を出したステーション（回収したものを返す先）。ステーションにあるあいだや、記録にないものは、わからない。</summary>
    public ConsumableOrigin OriginOf(ConsumableId id) => Locked(() =>
        _ledger.OriginOf(id) is { } station ? ConsumableOrigin.From(station) : ConsumableOrigin.Unknown);

    /// <summary>消耗品の種類の設定。</summary>
    /// <exception cref="InvalidOperationException">消耗品の種類を決めていないとき。</exception>
    public ConsumableKindSettings SettingsOf(ConsumableKind kind) => Locked(() => KindSettings(kind));

    public void RegisterDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Locked(() => _catalog.RegisterDevice(layout));
    }

    public void RegisterStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        Locked(() => _catalog.RegisterStation(layout));
    }

    public void RegisterProcessType(ProcessTypeId processType)
    {
        ArgumentNullException.ThrowIfNull(processType);
        Locked(() => _catalog.RegisterProcessType(processType));
    }

    public void RegisterPlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Locked(() => _catalog.RegisterPlateType(settings));
    }

    /// <summary>消耗品の種類の設定を登録する。加工の種類とプレートの種類は、先に登録しておく。</summary>
    public void RegisterKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Locked(() => _catalog.RegisterKind(settings));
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
            if (_ledger.Contains(id))
            {
                throw new InvalidOperationException($"消耗品 {id} はすでに登録されています。");
            }

            Put(new ConsumableItem(id, variety, kind, condition, location));
            NoteArrival(id, location);
        });
    }

    public ConsumableView GetConsumable(ConsumableId id) => Locked(() => ConsumableView.From(Consumable(id)));

    /// <summary>消耗品の今の様子。登録されていなければ（出庫して記録から消えたものなど）false。</summary>
    public bool TryGetConsumable(ConsumableId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConsumableView? view)
    {
        var found = Locked(() => _ledger.Find(id));
        view = found is null ? null : ConsumableView.From(found);
        return found is not null;
    }

    ConsumableLocation IConsumablesPlanning.LocationOf(ConsumableId id) => Locked(() => Consumable(id).Location);

    ConsumableVariety IConsumablesPlanning.VarietyOf(ConsumableId id) => Locked(() => VarietyOf(Consumable(id)));

    ConsumableVariety IConsumablesPlanning.VarietyOrUnknown(ConsumableId id) =>
        Locked(() => _ledger.TryFind(id, out var consumable) ? VarietyOf(consumable) : ConsumableVariety.Unknown);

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
    public Task<StockerSettingResult> SetStockerSettingAsync(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, CancellationToken cancellationToken) =>
        SetStockerSettingAsync(device, counts, new Dictionary<VarietyId, DevicePriority>(), cancellationToken);

    /// <summary>
    /// 装置のスロットのストッカーの設定（品種ごとにストックしておく個数と、装置ごとの優先度）を変える。プレートの置き場所の設定は、そのままにする。
    /// </summary>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ。設定にない品種には付けられない）。</param>
    /// <returns>保存したか。個数の合計がスロットの数を超えているなどで、保存しないこともある。</returns>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceSerialNumber device,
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
        DeviceSerialNumber device,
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
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting>? places,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);

        var result = await LockedAsync(() =>
        {
            var layout = Layout(device);
            var current = _catalog.Settings.GetValueOrDefault(device) ?? DeviceStockerSetting.Empty;
            var setting = new DeviceStockerSetting(counts, priorities, places ?? current.Places);
            if (_catalog.Refusal(layout, setting) is { } refusal)
            {
                return refusal;
            }

            ApplyPlaceSettingChanges(device, current, setting);
            _persistence.SaveStockerSetting(device, setting.Counts, setting.Priorities, setting.Places);
            _catalog.PutSetting(device, setting);
            _setupErrors.Remove(device); // 設定を変えたら、段取り替えのエラーは片付いたものとする
            return StockerSettingResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        if (result == StockerSettingResult.Saved)
        {
            await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 装置から、中古品の廃棄リクエストが来た。
    /// </summary>
    public async Task RequestDiscardAsync(DeviceSerialNumber device, ConsumableId id, CancellationToken cancellationToken)
    {
        await LockedAsync(() =>
        {
            switch (Consumable(id).Location)
            {
                case InStocker stocker when stocker.Device == device:
                    _ledger.RequestDiscard(id, device);
                    break;
                case OnPlate plate when plate.Device == device:
                    _ledger.RequestDiscard(id, device);
                    DecidePlateRecoveryIfAllDiscarded(plate);
                    break;
                default:
                    throw new InvalidOperationException($"消耗品 {id} は装置 {device} のストッカーにありません。");
            }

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
    public DeviceNeeds EvaluateDevice(DeviceSerialNumber device) => Locked(() => Evaluate(device));

    /// <summary>装置の不足と回収を判断する（ロックの中で呼ぶ）。</summary>
    private DeviceNeeds Evaluate(DeviceSerialNumber device) =>
        DeviceEvaluator.Evaluate(Layout(device), _catalog.Settings.GetValueOrDefault(device), _ledger);

    // ---- ステーションの在庫と予約 ----

    /// <summary>
    /// ステーションにある、届けられるその品種の新品（予約していないもの）。入庫した順に返す。
    /// </summary>
    /// <remarks>指名された消耗品は、指名した装置の候補（<see cref="GetDesignated"/>）なので、ここには入れない。</remarks>
    public IReadOnlyList<StationStock> GetStationStock(VarietyId variety) => Locked(() =>
    {
        ForgetInvalidDesignations();
        return _ledger.Items
            .Where(c => c.Variety == variety && _ledger.IsFreeStock(c) && !IsOnMadePlate(c.Id))
            .OrderBy(c => _ledger.ArrivalOrder(c.Id))
            .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))
            .ToArray();
    });

    /// <summary>
    /// 搬送を取りやめて、AGV が積んだまま止まっている消耗品（その搬送で積み込んだもの。ID の順）。
    /// </summary>
    public IReadOnlyList<CarriedConsumable> GetCarried(TransportId transport) => Locked(() =>
        _ledger.Carried(transport)
            .Select(c => new CarriedConsumable(
                c.Id,
                VarietyOf(c),
                Deliverable: c is { Condition: ConsumableCondition.New, NeedsCheck: false, Variety: not null },
                ReservedFor: _ledger.TryGetDeliveryTarget(c.Id, out var device) ? DeviceTarget.To(device) : DeviceTarget.None))
            .ToArray());

    /// <summary>
    /// 消耗品を、装置へ届けるものとして予約する。届ける途中の数に入り、ステーションの在庫から外れる。
    /// </summary>
    public void ReserveForDelivery(DeviceSerialNumber device, IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Locked(() =>
        {
            Layout(device);
            foreach (var id in ids)
            {
                Consumable(id);
                _ledger.ReserveForDelivery(id, device);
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
                _ledger.ReserveForRecovery(id);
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
                _ledger.ReleasePlanned(id);
            }
        });
    }

    /// <summary>
    /// 上位システムに補充を頼む。頼んでまだ入庫されていない数を引いたぶんだけ頼む（1以上のときだけ）。
    /// </summary>
    /// <param name="quantity">今足りない数。</param>
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) =>
        SendingAsync(outbox => RequestReplenishmentAsync(variety, quantity, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestReplenishmentAsync(VarietyId, int, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task RequestReplenishmentAsync(VarietyId variety, int quantity, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentNullException.ThrowIfNull(outbox);

        // 頼む数を決めて「頼んだ」と記録してから、ロックを外して頼む（通信に失敗しても、頼んだものとして扱う）
        var more = await LockedAsync(() => _replenishment.Request(variety, quantity), cancellationToken).ConfigureAwait(false);
        if (more > 0)
        {
            Defer(outbox, new OutboundCall(ExternalPartner.Upstream, ExternalCall.Replenishment, ct => upstream.RequestReplenishmentAsync(variety, more, ct)), $"replenishment:{variety}");
        }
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

        // ロックの中では、状態を進めて出す許可を決めるだけにし、通信はロックを外してから行う
        TransferPermissionRefused? refused;
        var outbox = new List<OutboundCall>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            refused = DecidePermission(requested, outbox);
        }
        finally
        {
            ReleaseGate();
        }

        await SendAsync(outbox, $"transport:{requested.Transport}", cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            await publisher.PublishAsync(refused, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 許可を断った搬送の、許可を判断し直す（画面から。ユーザーがストッカーを直したあと）。許可できれば装置へ出す。
    /// また断っても、画面の通知は重ねて出さず、結果で返す（docs/domain.md「許可を断ったあとの頼み直し」）。
    /// </summary>
    public async Task<PermissionRetryResult> RetryTransferPermissionAsync(TransportId transport, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        PermissionRetryResult result;
        var outbox = new List<OutboundCall>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 配車の状態は、ロックの中で読む（読んでから判断するまでに変わらないように。ロックの順は、消耗品の管理 → 配車）
            var readiness = _refused.ContainsKey(transport) ? dispatching.TransferReadinessOf(transport) : TransferReadiness.NotTransferring;
            switch (readiness)
            {
                case TransferReadiness.NotTransferring:
                    result = PermissionRetryResult.NotRefused;
                    break;
                case TransferReadiness.SystemStopped or TransferReadiness.Paused or TransferReadiness.Interrupted:
                    result = PermissionRetryResult.NotNow(readiness); // 停止中・一時停止・中断中は、許可を出さない
                    break;
                case TransferReadiness.Ready:
                    var again = DecidePermission(_refused[transport].Requested, outbox);
                    result = again is null ? PermissionRetryResult.Granted : PermissionRetryResult.RefusedAgain(again.Reason, again.Consumables);
                    break;
                default:
                    throw new InvalidOperationException($"知らない受け渡しの状態です：{readiness}");
            }
        }
        finally
        {
            ReleaseGate();
        }

        await SendAsync(outbox, $"transport:{transport}", cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>受け渡しの許可を断ったまま、受け渡し待ちの搬送（搬送の番号の順）。</summary>
    public IReadOnlyList<RefusedTransfer> RefusedTransfers() => Locked(() =>
        _refused.Values.Select(r => r.Refusal).OrderBy(r => r.Transport.Value).ToArray());

    /// <summary>
    /// 受け渡しの許可を決める（ロックの中で呼ぶ）。許可するなら、出す許可を <paramref name="outbox"/> にためる。
    /// 断ったら、断ったことを覚え（頼み直せるように）、断った知らせを返す。許可したら、断ったことを忘れる。
    /// </summary>
    private TransferPermissionRefused? DecidePermission(TransferPermissionRequested requested, List<OutboundCall> outbox)
    {
        TransferPermissionRefused? refused = null;
        {
            var (device, station) = Endpoints.Parse(requested.Endpoint);
            if (requested.CargoRefs is [var placedRef] && PlacedPlateCargo.TryParse(placedRef, out var plateDevice, out var platePlace))
            {
                GrantPlateRecoveryTransfer(requested, plateDevice, platePlace, outbox);
            }
            else if (requested.CargoRefs is [var only] && PlateCargo.TryParse(only, out var plate))
            {
                GrantPlateTransfer(requested, plate, outbox);
            }
            else
            {
                var cargo = requested.CargoRefs.Select(value => new ConsumableId(value)).ToArray();
                if (device is { } deviceId)
                {
                    switch (SlotPlanner.Decide(Layout(deviceId), requested.Side, cargo, _ledger.Items, _pending.Values))
                    {
                        case SlotsDecided { Slots: var slots }:
                            _pending[requested.Transport] = new PendingTransfer(new TransferEnd.Stocker(deviceId, slots.ToDictionary(s => s.Consumable, s => s.Slot)), requested.Side, cargo);
                            outbox.Add(new OutboundCall(new DevicePartner(deviceId), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Device(deviceId), requested.Transport, requested.Side, new StockerTransferContents(slots), ct)));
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
                    _pending[requested.Transport] = new PendingTransfer(new TransferEnd.Station(stationId), requested.Side, cargo);
                    outbox.Add(new OutboundCall(new StationPartner(stationId), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Station(stationId), requested.Transport, requested.Side, new StationTransferContents(cargo), ct)));
                }
            }
        }

        if (refused is null)
        {
            _refused.Remove(requested.Transport);
        }
        else
        {
            _refused[requested.Transport] = (requested, new RefusedTransfer(refused.Transport, refused.Device, refused.Reason, refused.Consumables));
        }

        return refused;
    }

    /// <summary>
    /// 配車から、割り当てたあとの搬送を取りやめたと知らされた。受け渡しの途中で中断した搬送を取りやめたなら
    /// （装置やステーションが、どこまで出し入れしたかわからない）、受け渡しの許可を打ち切り、その消耗品を所在不明にする。
    /// 消耗品の搬送でなければ扱わない。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != Requester)
        {
            return;
        }

        var abandoned = await LockedAsync(() =>
        {
            _refused.Remove(canceled.Transport); // 取りやめたので、もう頼み直せない
            if (!canceled.CargoLost || !_pending.Remove(canceled.Transport, out var pending))
            {
                return false; // 許可を出していない（断った、など）
            }

            foreach (var id in pending.Expected.Where(_ledger.Contains))
            {
                MarkLost(id);
            }

            AbandonPlateTransfer(pending);
            AbandonPlateRecoveryTransfer(pending);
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
                if (_completedTransfers.Contains(transport))
                {
                    // 同じ知らせが重なって届いた。もう所在を更新して配車にも伝えてあるので、何もしない
                    return new TransferReport([], [], []);
                }

                throw new InvalidOperationException($"搬送 {transport} には、受け渡しの許可を出していません。");
            }

            _completedTransfers.Add(transport);

            var unknown = transferred.Where(id => !_ledger.Contains(id)).ToArray();

            foreach (var id in transferred.Except(unknown))
            {
                var location = pending.LocationAfter(transport, id);
                Put(_ledger[id] with { Location = location });
                NoteArrival(id, location);
                if (pending.IsAtDevice)
                {
                    _ledger.ForgetAfterDeviceTransfer(pending.Side, id);
                }
            }

            // できる前に積んだプレートは、積んだものが中身（食い違いにはしない）
            var expected = pending.Plate is not null && pending.Side == TransferSide.Load && pending.Expected.Count == 0 ? transferred : pending.Expected;
            report = new TransferReport(
                Missing: expected.Except(transferred).ToArray(),
                Unexpected: transferred.Except(unknown).Except(expected).ToArray(),
                UnknownIds: unknown);
            CompletePlateTransfer(pending, transferred);
            CompletePlateRecoveryTransfer(pending);
        }
        finally
        {
            ReleaseGate();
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

    /// <summary>外部（装置、ステーション、上位システム）との通信を待つ時間。過ぎたら失敗として扱い、自動ではやり直さない。</summary>
    public TimeSpan ExternalCallTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>ロックの中で決めた、外部へ出す通信（ロックを外してから送る）。</summary>
    private sealed record OutboundCall(ExternalPartner Partner, ExternalCall Call, Func<CancellationToken, Task> Send);

    /// <summary>通信を、呼び出す側が送るまでためておく（時間切れと失敗の知らせは、送るときに <see cref="SendAsync"/> が受け持つ）。</summary>
    private void Defer(OutboundCalls outbox, OutboundCall call, string correlationId) =>
        outbox.Add(ct => SendAsync([call], correlationId, ct));

    /// <summary>通信をためながら処理し、終わったらすぐ送る（呼び出す側がロックを持っていないとき）。</summary>
    private static async Task<T> SendingAsync<T>(Func<OutboundCalls, Task<T>> work, CancellationToken cancellationToken)
    {
        var outbox = new OutboundCalls();
        var result = await work(outbox).ConfigureAwait(false);
        await outbox.SendAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc cref="SendingAsync{T}(Func{OutboundCalls, Task{T}}, CancellationToken)"/>
    private static async Task SendingAsync(Func<OutboundCalls, Task> work, CancellationToken cancellationToken) =>
        await SendingAsync(async outbox =>
        {
            await work(outbox).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 外部へ通信する（ロックを外してから呼ぶ）。決まった時間で切る。失敗（つながらない、時間切れ）しても、届いたかわからないので、
    /// 状態は戻さず、頼んだものとして扱う（同じ依頼は出し直さない。基本の原則3）。失敗したことは、画面で知らせる（基本の原則5）。
    /// </summary>
    private async Task SendAsync(IReadOnlyList<OutboundCall> calls, string correlationId, CancellationToken cancellationToken)
    {
        foreach (var call in calls)
        {
            var failed = false;
            using var timeout = new CancellationTokenSource(ExternalCallTimeout, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await call.Send(linked.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // 状態は進めたままにする（頼んだものとして扱う）。失敗したことは、下で知らせる
                failed = true;
            }

            if (failed)
            {
                await publisher.PublishAsync(
                    new ExternalCallFailed(EventMetadata.Start(correlationId, timeProvider), call.Partner, call.Call), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// ステーションに入ったら、入庫した順の番号と日時を付ける。
    /// </summary>
    private void NoteArrival(ConsumableId id, ConsumableLocation location) => _ledger.NoteArrival(id, location, timeProvider.GetUtcNow());

    /// <summary>装置からの通知が記録と食い違っていたら、知らせる。</summary>
    private async Task PublishMismatchAsync(DeviceSerialNumber device, DeviceReportKind kind, NotificationReport report, CancellationToken cancellationToken)
    {
        if (report.Mismatched.Count > 0)
        {
            await publisher.PublishAsync(
                new DeviceReportMismatched(EventMetadata.Start($"device:{device}", timeProvider), device, kind, report.Mismatched), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>ステーションからの知らせが記録と食い違っていたら、知らせる。</summary>
    private async Task PublishMismatchAsync(StationSerialNumber station, StationReportKind kind, NotificationReport report, CancellationToken cancellationToken)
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
    private static ConsumableKind KnownKind(ConsumableItem consumable) => consumable.KnownKind;

    private ConsumableItem Consumable(ConsumableId id) =>
        _ledger.Find(id) ?? throw new InvalidOperationException($"消耗品 {id} は登録されていません。");

    private DeviceLayout Layout(DeviceSerialNumber device) => _catalog.Layout(device);

    private ConsumableKindSettings KindSettings(ConsumableKind kind) => _catalog.KindSettings(kind);

    private ConsumableKind VarietyKind(VarietyId variety) => _catalog.VarietyKind(variety);

    /// <summary>
    /// 装置ごとの優先度（docs/domain.md「搬送の優先度」）。ストッカーの設定のその品種の優先度で、設定していないか、設定にない品種なら順位なし。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    public DevicePriority PriorityOf(DeviceSerialNumber device, VarietyId variety) => Locked(() =>
    {
        Layout(device);
        return _catalog.Settings.TryGetValue(device, out var setting) ? setting.PriorityOf(variety) : DevicePriority.Unranked;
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
            ReleaseGate();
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
            ReleaseGate();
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
            ReleaseGate();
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
    private void Put(ConsumableItem after)
    {
        var before = _ledger.Put(after);
        Record(after.Id, HistoryChanges.Between(before is null ? null : StateOf(before), StateOf(after)));
    }

    /// <summary>消耗品を記録から消し（システムの外に出た）、これまでの動きに残す。</summary>
    /// <returns>消した消耗品。記録になければ null。</returns>
    private ConsumableItem? Drop(ConsumableId id)
    {
        if (_ledger.Drop(id) is not { } removed)
        {
            return null;
        }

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

    private static ConsumableState StateOf(ConsumableItem view) => new(view.Location, view.Condition, view.Check);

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
            ReleaseGate();
        }
    }

    /// <summary>ほかのコンテキストに見せる品種（わからないこともある）。</summary>
    private static ConsumableVariety VarietyOf(ConsumableItem consumable) => consumable.VarietyOrUnknown;
}
