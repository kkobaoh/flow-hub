using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の管理の状態と、そのロック。役割ごとのクラス（<see cref="StationDesk"/>、<see cref="PlateLogistics"/> など）は、
/// どれもこの1つの状態を、この1つのロックの下で読み書きする。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>ロックを取る入り口は、すべて <see cref="Locked{T}(Func{T})"/>・<see cref="LockedAsync{T}(Func{T}, CancellationToken)"/> などを通り、
/// ロックを外す前に、変わった消耗品と補充待ちを1か所でまとめて残す（後始末。AGENTS.md「副作用の分離」）。</item>
/// <item>状態の読み方（使われているか、届けられるか、など）と、これまでの動きに残す変え方（<see cref="Put"/>・<see cref="Drop"/>・<see cref="MarkLost"/>）も、ここに置く。
/// どれもロックの中で呼ぶ。</item>
/// </list>
/// </remarks>
internal sealed class ConsumablesState(TimeProvider time, IConsumablesPersistence? persistence, IConsumableHistoryStore history, IDiscardedConsumableStore discarded, ConsumablesOutbound outbound) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ReplenishmentWatch? _replenishmentWatch;
    private ShipmentWatch? _shipmentWatch;

    /// <summary>補充の待ちの見張り（まだ入庫されていない数が変わったら、ロックを外す前の後始末で知らせる）。</summary>
    public ReplenishmentWatch ReplenishmentWatch => _replenishmentWatch ??= new ReplenishmentWatch(this, outbound);

    /// <summary>出庫の待ちの見張り。</summary>
    public ShipmentWatch ShipmentWatch => _shipmentWatch ??= new ShipmentWatch(this, outbound);

    private PickRetry? _pickRetry;

    /// <summary>ステーションが出す ID を返さなかった品種の、判断し直し。</summary>
    public PickRetry PickRetry => _pickRetry ??= new PickRetry(this, outbound);

    /// <summary>ロックの中でためた、これまでの動き（ロックの中で変えたものと同じ束で残す。残せなければ捨てる）。</summary>
    private readonly List<ConsumableHistoryEntry> _pendingHistory = [];

    /// <summary>ロックの中でためた書き込み。</summary>
    private readonly PendingWrites _batch = new(persistence);

    /// <summary>最後に DB に残せたときの状態へ戻す処理（ロックに入ったときと、束を残せたときに取り直す）。</summary>
    private Action? _restoreSaved;

    /// <summary>今の時刻のもと。</summary>
    public TimeProvider Time { get; } = time;

    /// <summary>
    /// 実行中に変わる構成のデータと消耗品の記録を書く（ロックの中で呼ぶ）。すぐには書かず、ためておき、ロックを外すとき（か <see cref="SaveNow"/>）に1つの束で残す
    /// （変わったものの束を1回で渡す。R13。2026-12-21）。
    /// </summary>
    public void Save(Action<IConsumablesPersistence> write) => _batch.Add(write);

    /// <summary>消耗品のこれまでの動きの保存先。</summary>
    public IConsumableHistoryStore History { get; } = history;

    /// <summary>「廃棄した」記録の保存先。たまり続けるので、メモリーには持たない。</summary>
    public IDiscardedConsumableStore Discarded { get; } = discarded;

    /// <summary>タイマー（プレートの応答待ち、補充の待ち、出す ID の判断し直し）の、時間が過ぎたときの処理を走らせる包み。</summary>
    public ConsumablesTimers Timers { get; } = new(time);

    /// <summary>構成（加工の種類、プレートの種類、消耗品の種類、品種、装置、ステーション、ストッカーの設定）。互いの決まりは構成が確かめる。</summary>
    public ConsumablesCatalog Catalog { get; } = new();

    /// <summary>消耗品の台帳（記録、予約、指名、入庫した順）。変わり方の決まりは台帳が持つ。</summary>
    public ConsumableLedger Ledger { get; } = new();

    /// <summary>受け渡しの許可を出して、完了を待っている受け渡し（搬送ごと）。メモリーにだけ持つ。</summary>
    public Dictionary<TransportId, PendingTransfer> Pending { get; } = [];

    /// <summary>
    /// 受け渡しの完了を受けた搬送（同じ知らせが重なって届いたときに、2回目を見分けるため）。新しいほうから決まった数だけ覚える。
    /// </summary>
    public CompletedTransfers CompletedTransfers { get; } = new(capacity: 1000);

    /// <summary>
    /// 受け渡しの完了を記録に残したが、配車へまだ伝えられていない搬送（受け渡しの窓口が同じ完了を届け直したら、伝え直す。メモリーにだけ持つ。2026-12-21）。
    /// </summary>
    public HashSet<TransportId> UnrelayedTransfers { get; } = [];

    /// <summary>
    /// 受け渡しの許可の頼みを受けた、搬送と積むか降ろすかの組（同じ頼みが重なって届いたときに、2回目を見分けるため）。
    /// 新しいほうから決まった数だけ覚える。メモリーにだけ持つ。
    /// </summary>
    public HandledPermissionRequests HandledPermissionRequests { get; } = new(capacity: 1000);

    /// <summary>補充の頼みと、入庫の予定の台帳。</summary>
    public ReplenishmentBook Replenishment { get; } = new();

    /// <summary>ステーションに頼んだプレートの台帳。</summary>
    public PlateRequestBook PlateRequests { get; } = new();

    /// <summary>装置のプレートの置き場所の様子（置いてあるプレート、要るようになった時刻、作れないと知らせた置き場所）。</summary>
    public PlatePlaceBook PlatePlaces { get; } = new();

    /// <summary>ステーションの、プレートを作るための様子（空のプレートの枚数、作れないと応答したステーション）。</summary>
    public StationPlateStock StationPlates { get; } = new();

    /// <summary>ステーションの選び方。</summary>
    public StationSelectionRule StationSelection { get; set; } = StationSelectionRule.Nearest;

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    public PlateCarrier PlateCarrier { get; set; } = PlateCarrier.NotSet;

    /// <summary>受け渡しの許可を断った搬送と、そのときの頼み（頼み直しに使う）と、最後に断ったわけ。許可するか取りやめたら忘れる。メモリーにだけ持つ。</summary>
    public Dictionary<TransportId, (TransferPermissionRequested Requested, RefusedTransfer Refusal)> Refused { get; } = [];

    /// <summary>ストッカーが詰まっていると知らせた装置（詰まりが解けるまで、もう知らせない。メモリーにだけ持つ）。</summary>
    public HashSet<DeviceSerialNumber> JamNoticed { get; } = [];

    /// <summary>画面で知らせた、ステーションと品種とわけ（そのステーションと品種でうまくいくまで、もう知らせない）。</summary>
    public HashSet<(StationSerialNumber Station, VarietyId Variety, StationPickProblem Problem)> PickNoticed { get; } = [];

    /// <summary>
    /// 段取り替えのエラーになった品種（装置ごと）。設定を変えるか、次のリクエストが通るか、装置を消したら消す。
    /// DB に残す（現場の知らせなので、再起動で消さない。2026-12-17）。変えるのは <see cref="AddSetupError"/> と <see cref="ClearSetupErrors"/> だけ（残してから覚える）。
    /// </summary>
    private readonly Dictionary<DeviceSerialNumber, HashSet<VarietyId>> _setupErrors = [];

    /// <summary>その装置の、段取り替えのエラーになった品種（ID の順。ロックの中で読む）。</summary>
    public IReadOnlyList<VarietyId> SetupErrorsOf(DeviceSerialNumber device) =>
        _setupErrors.TryGetValue(device, out var errors) ? [.. errors.OrderBy(v => v.Value, StringComparer.Ordinal)] : [];

    /// <summary>段取り替えのエラーを足す。DB に残してから覚える（残せなければ、覚えずに失敗を伝える。ロックの中で呼ぶ）。</summary>
    public void AddSetupError(DeviceSerialNumber device, VarietyId variety)
    {
        if (_setupErrors.TryGetValue(device, out var known) && known.Contains(variety))
        {
            return;
        }

        Save(p => p.SaveSetupError(device, variety));
        if (!_setupErrors.TryGetValue(device, out var errors))
        {
            errors = [];
            _setupErrors[device] = errors;
        }

        errors.Add(variety);
    }

    /// <summary>その装置の段取り替えのエラーを片付ける。DB から消してから忘れる（エラーがなければ、何もしない。ロックの中で呼ぶ）。</summary>
    public void ClearSetupErrors(DeviceSerialNumber device)
    {
        if (!_setupErrors.ContainsKey(device))
        {
            return;
        }

        Save(p => p.DeleteSetupErrors(device));
        _setupErrors.Remove(device);
    }

    /// <summary>DB に残してあった段取り替えのエラーを、起動のときに読み戻す（DB には書かない。ロックの中で呼ぶ）。</summary>
    public void RestoreSetupError(DeviceSerialNumber device, VarietyId variety)
    {
        if (!_setupErrors.TryGetValue(device, out var errors))
        {
            errors = [];
            _setupErrors[device] = errors;
        }

        errors.Add(variety);
    }

    public void Dispose() => _gate.Dispose();

    // ---- ロック ----

    /// <summary>
    /// ロックの中で読むだけの処理をする。状態を変えないので、保存に失敗したときに戻すための写しを取らない（AGV が多いと、
    /// 写しの手間が大きいため）。状態を変えるかもしれない処理は、<see cref="Locked{T}(Func{T})"/> を使う。
    /// </summary>
    /// <exception cref="InvalidOperationException">読むだけの処理が、残すものを変えたとき（呼ぶ側の誤り）。</exception>
    public T Read<T>(Func<T> read)
    {
        _gate.Wait();
        try
        {
            var result = read();
            return Ledger.HasChanges ? throw new InvalidOperationException("読むだけの処理の中で、消耗品の記録を変えました。") : result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Locked(Action action) => Locked(() =>
    {
        action();
        return true;
    });

    public T Locked<T>(Func<T> action)
    {
        _gate.Wait();
        Entered();
        try
        {
            return action();
        }
        finally
        {
            ReleaseGate();
        }
    }

    public async Task LockedAsync(Action action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Entered();
        try
        {
            action();
        }
        finally
        {
            ReleaseGate();
        }
    }

    public async Task<T> LockedAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Entered();
        try
        {
            return action();
        }
        finally
        {
            ReleaseGate();
        }
    }

    /// <summary>
    /// ロックの中で、下のコンテキスト（装置の登録）へ書くのを待てる処理をする（構成を変えるときだけ。ロックを取る順番は、消耗品の管理 → 下のコンテキスト）。
    /// </summary>
    public async Task<T> LockedAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Entered();
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            ReleaseGate();
        }
    }

    /// <summary>ロックに入った。今の状態（DB に残してある状態と同じ）の写しを取る。</summary>
    private void Entered() => _restoreSaved = Snapshot();

    /// <summary>
    /// ロックを外す（ロックを取る入り口は、すべてここを通る）。外す前に、ロックの中で変えたものを1つの束で DB に残す
    /// （後始末を1か所にまとめる。AGENTS.md「副作用の分離」）。残せなければ、ロックに入る前（か、最後に残せたとき）の状態に戻して、例外を返す。
    /// </summary>
    private void ReleaseGate()
    {
        try
        {
            SaveChanges(); // もうロックを外すので、次に戻す先の写しは要らない
        }
        finally
        {
            _restoreSaved = null;
            _gate.Release();
        }
    }

    /// <summary>
    /// ロックの中で変えたもの（変わった消耗品と補充待ち、ためた書き込み、これまでの動き）を、1つの束で DB に残す（ロックの中で呼ぶ）。
    /// 残せなければ、最後に残せたときの状態に戻し、ためたものを捨てて、例外をそのまま返す（docs/domain/system.md「状態を変える処理の順番」。2026-12-21）。
    /// 残せたら、補充と出庫の待ちを見張りに伝え、今の状態を、次に戻す先にする。
    /// </summary>
    public void SaveNow()
    {
        SaveChanges();
        if (_restoreSaved is not null)
        {
            _restoreSaved = Snapshot();
        }
    }

    /// <summary><see cref="SaveNow"/> の、残すところまで（残せなければ、最後に残せたときの状態に戻す）。</summary>
    private void SaveChanges()
    {
        IReadOnlyList<OutstandingReplenishment> changedOutstanding;
        try
        {
            changedOutstanding = QueueChanged();
            ConsumableHistoryEntry[] history = [.. _pendingHistory];
            _pendingHistory.Clear();
            _batch.Flush(history.Length == 0 ? null : () => History.Append(history));
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            _batch.Discard();
            _pendingHistory.Clear();
            _restoreSaved?.Invoke();
            throw;
        }

        ReplenishmentWatch.Changed(changedOutstanding);
        ShipmentWatch.Follow(Ledger.Shipping);
    }

    /// <summary>変わった消耗品と補充待ちの書き込みを、束にためる（変わったものの印は、ここで取り出す）。</summary>
    private IReadOnlyList<OutstandingReplenishment> QueueChanged()
    {
        foreach (var id in Ledger.TakeChanged().Concat(Replenishment.TakeChangedConsumables()).Distinct())
        {
            if (Ledger.RecordOf(id, Replenishment.IsArrivedUnregistered(id)) is { } record)
            {
                Save(p => p.SaveConsumable(record));
            }
            else
            {
                Save(p => p.DeleteConsumable(id));
            }
        }

        var changedOutstanding = Replenishment.TakeChangedOutstanding(Time.GetUtcNow());
        foreach (var outstanding in changedOutstanding)
        {
            Save(p => p.SaveOutstandingReplenishment(outstanding));
        }

        return changedOutstanding;
    }

    /// <summary>
    /// 消耗品の記録を変えて、その場で DB に残す（ロックの中で呼ぶ）。残せなかったら（変える途中で失敗しても）、最後に残せたときの状態に戻して、
    /// 例外をそのまま返す。これまでの動きも、残せたときだけ書く（docs/domain/system.md「受け渡しの完了を DB に残せなかったとき」。2026-12-10 に決定）。
    /// </summary>
    /// <param name="change">状態を変える処理（外への通信はしない）。</param>
    public T SaveOrRollBack<T>(Func<T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        T result;
        try
        {
            result = change();
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            _batch.Discard();
            _pendingHistory.Clear();
            _restoreSaved?.Invoke();
            throw;
        }

        SaveNow();
        return result;
    }

    /// <summary>
    /// 状態の写しを取り、写しに戻す処理を返す。メモリーにだけ持つもの（許可を待っている受け渡し、知らせた印など）も戻す
    /// （残せなかった処理は、状態を何も変えなかったことにする）。
    /// </summary>
    private Action Snapshot()
    {
        Action[] restores =
        [
            Catalog.Snapshot(), Ledger.Snapshot(), Replenishment.Snapshot(), PlateRequests.Snapshot(), PlatePlaces.Snapshot(), StationPlates.Snapshot(),
            CompletedTransfers.Snapshot(), HandledPermissionRequests.Snapshot(),
        ];
        var pending = new Dictionary<TransportId, PendingTransfer>(Pending);
        var refused = new Dictionary<TransportId, (TransferPermissionRequested Requested, RefusedTransfer Refusal)>(Refused);
        var jams = new HashSet<DeviceSerialNumber>(JamNoticed);
        var unrelayed = new HashSet<TransportId>(UnrelayedTransfers);
        var picks = new HashSet<(StationSerialNumber Station, VarietyId Variety, StationPickProblem Problem)>(PickNoticed);
        var setupErrors = _setupErrors.ToDictionary(e => e.Key, e => new HashSet<VarietyId>(e.Value));
        var selection = StationSelection;
        var carrier = PlateCarrier;
        return () =>
        {
            foreach (var restore in restores)
            {
                restore();
            }

            StateCopies.Refill(Pending, pending);
            StateCopies.Refill(Refused, refused);
            StateCopies.Refill(JamNoticed, jams);
            StateCopies.Refill(UnrelayedTransfers, unrelayed);
            StateCopies.Refill(PickNoticed, picks);
            StateCopies.Refill(_setupErrors, setupErrors.ToDictionary(e => e.Key, e => new HashSet<VarietyId>(e.Value)));
            StationSelection = selection;
            PlateCarrier = carrier;
        };
    }

    // ---- 引く（ロックの中で呼ぶ） ----

    public ConsumableItem Consumable(ConsumableId id) =>
        Ledger.Find(id) ?? throw new InvalidOperationException($"消耗品 {id} は登録されていません。");

    public DeviceLayout Layout(DeviceSerialNumber device) => Catalog.Layout(device);

    public StationLayout Station(StationSerialNumber station) => Catalog.Station(station);

    public ConsumableKindSettings KindSettings(ConsumableKind kind) => Catalog.KindSettings(kind);

    public ConsumableKind VarietyKind(VarietyId variety) => Catalog.VarietyKind(variety);

    /// <summary>ほかのコンテキストに見せる品種（わからないこともある）。</summary>
    public static ConsumableVariety VarietyOf(ConsumableItem consumable) => consumable.VarietyOrUnknown;

    // ---- 判断と読み方（ロックの中で呼ぶ） ----

    /// <summary>装置の不足と回収を判断する。</summary>
    public DeviceNeeds Evaluate(DeviceSerialNumber device) =>
        DeviceEvaluator.Evaluate(Layout(device), Catalog.Settings.GetValueOrDefault(device), Ledger);

    /// <summary>
    /// ステーションにある、要確認でない新品で、出庫を頼んでいないもの（届けられるもの）か。
    /// </summary>
    public bool IsDeliverable(ConsumableItem consumable) => Ledger.IsDeliverable(consumable);

    /// <summary>
    /// 条件に合わなくなった（積み込んだ、出庫した、要確認になったなど）指名を外す。
    /// </summary>
    public void ForgetInvalidDesignations() => Ledger.ForgetInvalidDesignations();

    /// <summary>そのステーションが扱えない種類か（種類がわからなければ、扱えないとはしない）。</summary>
    public bool Unhandled(StationSerialNumber station, ConsumableKind? kind) => kind is not null && !Station(station).Handles(kind);

    /// <summary>できたプレートに載っている消耗品か。</summary>
    public bool IsOnMadePlate(ConsumableId id) => PlateRequests.IsOnMadePlate(id);

    /// <summary>頼んだ中身が、今の置き場所の設定のとおりか。</summary>
    public bool MatchesSetting(PlateRequestRecord request) => PlateNeedFinder.MatchesSetting(Catalog, request);

    /// <summary>その置き場所に、プレートがあるか、頼んでいるプレートがあるか、「確かめてください」か。</summary>
    public bool IsPlaceOccupied(DeviceSerialNumber device, int place) =>
        PlatePlaces.IsPlaced(device, place) || PlateRequests.HasFor(device, place) || PlatePlaces.NeedsCheck(device, place);

    /// <summary>置き場所の設定の品種の、消耗品の種類のプレートの種類。設定がないか空なら、わからない（null）。</summary>
    public PlateTypeId? PlateTypeOfSetting(DeviceSerialNumber device, int place) =>
        Catalog.TryGetPlaceSetting(device, place, out var placeSetting)
        && placeSetting.Counts.Keys.Select(VarietyKind).FirstOrDefault() is { } kind
        && KindSettings(kind).Carriage is PlateCarriage carriage
            ? carriage.Plate
            : null;

    /// <summary>そのプレートから、加工部に取り込んでいる消耗品か。</summary>
    public static bool IsTakenFrom(ConsumableItem item, OnPlate plate) =>
        item.Location is InProcessing { Home: ProcessingHome.HomePlace home } processing && processing.Device == plate.Device && home.Place == plate.Place;

    /// <summary>そのプレートから、加工部に取り込んでいる消耗品があるか。</summary>
    public bool HasTakenFrom(DeviceSerialNumber device, int place) =>
        Ledger.Items.Any(c => IsTakenFrom(c, new OnPlate(device, place)));

    /// <summary>そのスロットにあると記録されている消耗品（ストッカーにあるものと、現物がスロットにある所在不明のもの）。</summary>
    public IEnumerable<ConsumableItem> AtSlot(DeviceSerialNumber device, SlotRef slot) =>
        Ledger.Items.Where(c => c.Location == new InStocker(device, slot) || c.Location == new LostInSlot(device, slot));

    public void EnsureSlot(DeviceSerialNumber device, SlotRef slot)
    {
        if (!Layout(device).AllSlots.Contains(slot))
        {
            throw new ArgumentOutOfRangeException(nameof(slot), slot, $"装置 {device} に、そのスロットはありません。");
        }
    }

    public void EnsurePlace(DeviceSerialNumber device, int place)
    {
        if (!Layout(device).HasPlace(place))
        {
            throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
        }
    }

    /// <summary>置き場所にプレートがある記録にする（残してから、メモリーを変える）。</summary>
    public void PutPlate(DeviceSerialNumber device, int place, PlateTypeId plateType)
    {
        Save(p => p.SavePlacedPlate(device, place, plateType));
        PlatePlaces.Place(device, place, plateType);
    }

    /// <summary>その消耗品の種類の品種があるか。</summary>
    public bool HasVarieties(ConsumableKind kind) => Catalog.Varieties.Values.Any(v => v.Kind == kind);

    /// <summary>そのプレートの種類を使っている消耗品の種類（コードで決めた順）。</summary>
    public ConsumableKind[] PlateTypeUsers(PlateTypeId plateType) =>
        [.. ConsumableKind.All.Where(kind => Catalog.Kinds.TryGetValue(kind, out var settings) && settings.Carriage is PlateCarriage plate && plate.Plate == plateType)];

    /// <summary>品種が使われているか（消耗品の記録にあるか、ストッカーの設定で1個以上にしている装置がある）。</summary>
    public bool IsVarietyInUse(VarietyId variety) =>
        Ledger.Items.Any(c => c.Variety == variety)
        || Catalog.Settings.Values.Any(setting => setting.Includes(variety));

    /// <summary>公開中のマップの受け渡しパネルで、ほかの装置もステーションも使っていないか。</summary>
    public bool IsPanelAvailable(PanelId panel, IReadOnlySet<PanelId> transferPanels) =>
        transferPanels.Contains(panel)
        && Catalog.Devices.Values.All(d => d.TransferPanel != panel)
        && Catalog.Stations.Values.All(s => s.TransferPanel != panel);

    /// <summary>
    /// 装置が使われているか：その装置にある消耗品（ストッカー、加工部、受け渡し部、スロットにある所在不明）、
    /// 置き場所のプレート、頼んでいるプレート、「確かめてください」の置き場所、
    /// その装置へ届ける予約と指名、許可を出して完了を待っている受け渡しのどれかがある。
    /// </summary>
    public bool IsDeviceInUse(DeviceSerialNumber device)
    {
        ForgetInvalidDesignations();
        return Ledger.InDevice(device).Count > 0
            || PlatePlaces.HasPlacedAt(device)
            || PlatePlaces.HasNeedsCheckAt(device)
            || PlateRequests.All.Any(r => r.Device == device)
            || Ledger.HasDeliveryTo(device)
            || Ledger.HasDesignationTo(device)
            || Pending.Values.Any(p => p.IsAt(device));
    }

    /// <summary>
    /// その種類の消耗品が、そのステーションにあるか、届ける・返す予定があるか（扱える種類から外せるか）。
    /// 返す先のステーションは、まだ記録していないので、その種類の回収の予約と、AGV に積んだものがあれば予定があるとみなす。
    /// </summary>
    public bool IsKindInUseAt(StationSerialNumber station, ConsumableKind kind) =>
        Ledger.Items.Any(c => c.Kind == kind && (c.Location is AtStation at && at.Station == station || c.Location is OnAgv || Ledger.IsReservedForRecovery(c.Id)))
        || Pending.Values.Any(p => p.IsAt(station));

    /// <summary>
    /// ステーションが使われているか：そのステーションにある消耗品、許可を出して完了を待っている受け渡し、
    /// AGV が積んでいる消耗品、届ける予約と回収の予約のどれかがある（ステーションは1台だけなので、届ける・回収する搬送はどれもこのステーションにかかわる）。
    /// </summary>
    public bool IsStationInUse(StationSerialNumber station) =>
        Ledger.Items.Any(c => c.Location is AtStation at && at.Station == station || c.Location is OnAgv)
        || Pending.Values.Any(p => p.IsAt(station))
        || Ledger.HasDeliveries
        || Ledger.HasRecoveries;

    /// <summary>
    /// 装置のふさがっているスロット（減らせない）：消耗品があるスロット（所在不明でスロットがわかっているものを含む）、
    /// 届ける入れ先に決めたスロット、加工中の消耗品の元のスロット。
    /// </summary>
    public IReadOnlySet<SlotRef> OccupiedSlots(DeviceSerialNumber device) => SlotPlanner.Occupied(device, Ledger.Items, Pending.Values);

    // ---- これまでの動きに残す変え方（ロックの中で呼ぶ） ----

    /// <summary>
    /// ステーションに入ったら、入庫した順の番号と日時を付ける。
    /// </summary>
    public void NoteArrival(ConsumableId id, ConsumableLocation location) => Ledger.NoteArrival(id, location, Time.GetUtcNow());

    /// <summary>
    /// ステーションに在庫が増えた（入庫、読み取り、降ろした完了、要確認を直した、手入力）。プレートを作れないと応答していたら、
    /// また頼めるようにして残す（在庫が増えるまで。docs/domain/consumables.md「ステーション」。ロックの中で呼ぶ）。
    /// </summary>
    public void NoteStockArrived(StationSerialNumber station)
    {
        if (StationPlates.NoteStockArrived(station))
        {
            Save(p => p.DeleteRefusedStation(station));
        }
    }

    /// <summary>その所在がステーションなら、そのステーションに在庫が増えたものとする（<see cref="NoteStockArrived"/>。ロックの中で呼ぶ）。</summary>
    public void NoteStockArrivedAt(ConsumableLocation location)
    {
        if (location is AtStation at)
        {
            NoteStockArrived(at.Station);
        }
    }

    /// <summary>
    /// 消耗品の様子を置き換え（なければ加え）、変わり方（所在、新品・中古品、入れ先のスロット、要確認）を、これまでの動きに残す。
    /// 手入力のように、何をしたかを別に残すときは使わない。
    /// </summary>
    public void Put(ConsumableItem after)
    {
        var before = Ledger.Put(after);
        if (before is null)
        {
            ForgetDiscarded(after.Id);
        }

        Record(after.Id, HistoryChanges.Between(before is null ? null : StateOf(before), StateOf(after)));
    }

    /// <summary>消耗品を記録から消し（システムの外に出た）、これまでの動きに残す。</summary>
    /// <param name="exit">行き先（省けば、システムの外）。</param>
    /// <returns>消した消耗品。記録になければ null。</returns>
    public ConsumableItem? Drop(ConsumableId id, HistoryPlace? exit = null)
    {
        if (Ledger.Drop(id) is not { } removed)
        {
            return null;
        }

        Record(id, HistoryChanges.Between(StateOf(removed), null, exit));
        return removed;
    }

    /// <summary>その ID が、またシステムに入ったので、「廃棄した」記録を消す（廃棄したことは、これまでの動きに残っている。ロックの中で呼ぶ）。</summary>
    public void ForgetDiscarded(ConsumableId id) => Save(_ => Discarded.DeleteDiscarded(id));

    /// <summary>所在不明にし、付いていた予約を解く。</summary>
    public void MarkLost(ConsumableId id)
    {
        Put(Ledger[id] with { Location = new LostLocation() });
        Ledger.ReleaseAll(id);
    }

    /// <summary>これまでの動きに、今の日時で残す。</summary>
    public void Record(ConsumableId id, IEnumerable<HistoryChange> changes)
    {
        var at = Time.GetUtcNow();
        var entries = changes.Select(change => new ConsumableHistoryEntry(id, at, change)).ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        _pendingHistory.AddRange(entries); // ロックの中で変えたものと同じ束で残す
    }

    private static HistorySnapshot StateOf(ConsumableItem view) => new(view.Location, view.Condition, view.Check);
}
