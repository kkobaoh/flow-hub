using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 消耗品1個の記録。
/// </summary>
/// <param name="Variety">品種。未登録の ID を仮に登録したもの（照合のエラーなど）は、わからないので null。</param>
/// <param name="Kind">消耗品の種類。ステーションで読み取った未登録の ID など、わからなければ null。</param>
/// <param name="Check">記録と現物が合わず、人の確認が要るか（要確認なら、ステーションで届ける候補にしない）と、そのわけ。</param>
internal sealed record ConsumableItem(
    ConsumableId Id,
    VarietyId? Variety,
    ConsumableKind? Kind,
    ConsumableCondition Condition,
    ConsumableLocation Location,
    NeedsCheckReason Check = NeedsCheckReason.NotNeeded)
{
    /// <summary>人の確認が要る。</summary>
    public bool NeedsCheck => Check != NeedsCheckReason.NotNeeded;

    /// <summary>ほかのコンテキストに見せる品種（わからないこともある）。</summary>
    public ConsumableVariety VarietyOrUnknown => Variety is { } variety ? ConsumableVariety.Of(variety) : ConsumableVariety.Unknown;

    /// <summary>消耗品の種類（装置にあるものは、必ずわかっている）。</summary>
    /// <exception cref="InvalidOperationException">消耗品の種類がわからないとき。</exception>
    public ConsumableKind KnownKind => Kind ?? throw new InvalidOperationException($"消耗品 {Id} の消耗品の種類がわかりません。");
}

/// <summary>
/// 消耗品の台帳（docs/domain/consumables.md「消耗品」「ステーション」「配車」）。消耗品の記録と、それに付く予約（届ける、回収する）、廃棄リクエスト、
/// 出庫の頼み、指名、入庫した順、出したステーションを、1つにまとめて持つ。
/// </summary>
/// <remarks>
/// これまでの動きを残すこと（副作用）は、呼ぶ側（Application）が行う。そのために、記録を書き換えるメソッドは、前の記録を返す。
/// </remarks>
internal sealed class ConsumableLedger
{
    private readonly Dictionary<ConsumableId, ConsumableItem> _items = [];

    /// <summary>
    /// 装置とステーションごとの、そこにある消耗品（<see cref="_items"/> から引ける索引）。使い終えたものもステーションにたまるので、
    /// 装置ごとにすべての記録を見ると、たまるほど遅くなるため。記録を変えるときは、必ず <see cref="SetItem"/> と <see cref="RemoveItem"/> を通す。
    /// </summary>
    private readonly Dictionary<DeviceSerialNumber, HashSet<ConsumableId>> _atDevices = [];
    private readonly Dictionary<StationSerialNumber, HashSet<ConsumableId>> _atStations = [];

    /// <summary>ステーションに入庫した順の番号（先入れ先出しの基準）と日時。</summary>
    private readonly Dictionary<ConsumableId, (long Order, DateTimeOffset At)> _arrivals = [];
    private long _nextArrival = 1;

    /// <summary>消耗品を出したステーション（回収したものを返す先）。</summary>
    private readonly Dictionary<ConsumableId, StationSerialNumber> _origins = [];

    /// <summary>届ける予約（消耗品 → 届け先の装置）。装置で降ろしたら外す。</summary>
    private readonly Dictionary<ConsumableId, DeviceSerialNumber> _deliveries = [];

    /// <summary>回収の予約。装置から積み込んだら外す。</summary>
    private readonly HashSet<ConsumableId> _recoveries = [];

    /// <summary>廃棄リクエストを受けた消耗品と装置。装置から積み込んだら外す。</summary>
    private readonly Dictionary<ConsumableId, DeviceSerialNumber> _discards = [];

    /// <summary>出庫を頼んで、まだ出ていない消耗品と、頼んだ時刻（届ける候補にしない）。</summary>
    private readonly Dictionary<ConsumableId, DateTimeOffset> _shipping = [];

    /// <summary>指名（消耗品 → 届け先の装置）。条件に合わなくなったものは、参照する前に外す（<see cref="ForgetInvalidDesignations"/>）。</summary>
    private readonly Dictionary<ConsumableId, DeviceSerialNumber> _designations = [];

    /// <summary>搬送を頼めずに待っていることを知らせた消耗品とわけ（待たなくなるまで、もう知らせない）。</summary>
    private readonly HashSet<(ConsumableId Id, TransportWaitReason Reason)> _waitNoticed = [];

    /// <summary>DB に残す中身（予約のほか）が変わった消耗品（保存するまで覚える）。</summary>
    private readonly HashSet<ConsumableId> _changed = [];

    /// <summary>DB に残す中身が変わって、まだ取り出していない（<see cref="TakeChanged"/>）消耗品があるか。</summary>
    public bool HasChanges => _changed.Count > 0;

    /// <summary>DB に残す中身が変わった消耗品を取り出す（取り出したら忘れる）。</summary>
    public IReadOnlyList<ConsumableId> TakeChanged()
    {
        ConsumableId[] changed = [.. _changed];
        _changed.Clear();
        return changed;
    }

    /// <summary>DB に残す記録（記録になければ null）。届ける・回収する予約は入れない。</summary>
    public StoredConsumable? RecordOf(ConsumableId id, bool arrivedUnregistered) =>
        _items.TryGetValue(id, out var item)
            ? new StoredConsumable(
                item.Id,
                item.Variety is { } variety ? ConsumableVariety.Of(variety) : ConsumableVariety.Unknown,
                item.Kind is { } kind ? StoredKind.Of(kind) : StoredKind.Unknown,
                item.Condition,
                item.Location,
                item.Check)
            {
                Arrival = _arrivals.TryGetValue(id, out var arrival) ? StoredArrival.Of(arrival.Order, arrival.At) : StoredArrival.None,
                Origin = _origins.TryGetValue(id, out var origin) ? ConsumableOrigin.From(origin) : ConsumableOrigin.Unknown,
                Discard = _discards.TryGetValue(id, out var discard) ? StoredDiscard.By(discard) : StoredDiscard.None,
                Shipment = _shipping.TryGetValue(id, out var requestedAt) ? StoredShipment.Requested(requestedAt) : StoredShipment.None,
                Designation = _designations.TryGetValue(id, out var designated) ? DeviceTarget.To(designated) : DeviceTarget.None,
                ArrivedUnregistered = arrivedUnregistered,
            }
            : null;

    /// <summary>起動したときに、残してあった記録を戻す（変わったものとしては覚えない）。</summary>
    public void Restore(StoredConsumable record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var variety = record.Variety is KnownVariety known ? known.Variety : null;
        var kind = record.Kind is KnownStoredKind knownKind ? knownKind.Kind : null;
        SetItem(new ConsumableItem(record.Id, variety, kind, record.Condition, record.Location, record.Check));
        if (record.Arrival is ArrivedAt arrival)
        {
            _arrivals[record.Id] = (arrival.Order, arrival.At);
            _nextArrival = Math.Max(_nextArrival, arrival.Order + 1);
        }

        if (record.Origin is KnownOrigin origin)
        {
            _origins[record.Id] = origin.Station;
        }

        if (record.Discard is DiscardRequested discard)
        {
            _discards[record.Id] = discard.Device;
        }

        if (record.Shipment is ShipmentWaiting shipment)
        {
            _shipping[record.Id] = shipment.RequestedAt;
        }

        if (record.Designation is DeviceTargeted designated)
        {
            _designations[record.Id] = designated.Device;
        }
    }

    /// <summary>その消耗品の搬送を頼めずに、待っていることを知らせる。</summary>
    /// <returns>まだ知らせていなかったか（知らせるのは、消耗品とわけごとに、待たなくなるまでに1回）。記録にない消耗品は false。</returns>
    public bool NoteWaiting(ConsumableId id, TransportWaitReason reason) => _items.ContainsKey(id) && _waitNoticed.Add((id, reason));

    /// <summary>もう待っていない（予約した、所在が変わった、記録から消えた）。また待つことになったら、知らせられるようにする。</summary>
    private void ClearWaiting(ConsumableId id) => _waitNoticed.RemoveWhere(w => w.Id == id);

    // ---- 記録 ----

    /// <summary>すべての消耗品の記録（読むだけ）。</summary>
    public IReadOnlyCollection<ConsumableItem> Items => _items.Values;

    /// <summary>その消耗品の記録。</summary>
    /// <exception cref="KeyNotFoundException">登録されていないとき。</exception>
    public ConsumableItem this[ConsumableId id] => _items[id];

    public bool Contains(ConsumableId id) => _items.ContainsKey(id);

    public ConsumableItem? Find(ConsumableId id) => _items.GetValueOrDefault(id);

    public bool TryFind(ConsumableId id, [NotNullWhen(true)] out ConsumableItem? item) => _items.TryGetValue(id, out item);

    /// <summary>
    /// 記録を置き換える（なければ加える）。ステーションを出たら、出したステーションを覚える（回収したものを返す先）。
    /// </summary>
    /// <returns>前の記録。なかったら null。</returns>
    public ConsumableItem? Put(ConsumableItem after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var before = _items.GetValueOrDefault(after.Id);
        if (before?.Location is AtStation from && after.Location is not AtStation)
        {
            _origins[after.Id] = from.Station;
        }

        if (before?.Location != after.Location)
        {
            ClearWaiting(after.Id);
        }

        SetItem(after);
        _changed.Add(after.Id);
        return before;
    }

    /// <summary>記録を消す（システムの外に出た）。出したステーションの覚えも消す。</summary>
    /// <returns>消した記録。なかったら null。</returns>
    public ConsumableItem? Drop(ConsumableId id)
    {
        if (RemoveItem(id) is not { } removed)
        {
            return null;
        }

        _origins.Remove(id);
        ClearWaiting(id);
        _changed.Add(id);
        return removed;
    }

    /// <summary>手入力で、記録を消す。出したステーションの覚えは残る（同じ ID をまた登録したときに使われる）。</summary>
    public void Erase(ConsumableId id)
    {
        RemoveItem(id);
        ClearWaiting(id);
        _changed.Add(id);
    }

    /// <summary>その装置にある消耗品（受け渡し部、ストッカー、加工中、プレートの上、スロットで所在不明になったもの。ID の順）。</summary>
    public IReadOnlyList<ConsumableItem> InDevice(DeviceSerialNumber device) =>
        _atDevices.TryGetValue(device, out var ids) ? [.. ids.Select(id => _items[id]).OrderBy(c => c.Id.Value, StringComparer.Ordinal)] : [];

    /// <summary>そのステーションにある消耗品（順は決まっていない）。</summary>
    public IReadOnlyList<ConsumableItem> InStation(StationSerialNumber station) =>
        _atStations.TryGetValue(station, out var ids) ? [.. ids.Select(id => _items[id])] : [];

    private void SetItem(ConsumableItem item)
    {
        RemoveItem(item.Id);
        _items[item.Id] = item;
        Index(item);
    }

    private ConsumableItem? RemoveItem(ConsumableId id)
    {
        if (!_items.Remove(id, out var removed))
        {
            return null;
        }

        if (DeviceOf(removed.Location) is { } device)
        {
            _atDevices[device].Remove(id);
        }
        else if (removed.Location is AtStation at)
        {
            _atStations[at.Station].Remove(id);
        }

        return removed;
    }

    private void Index(ConsumableItem item)
    {
        if (DeviceOf(item.Location) is { } device)
        {
            IdsOf(_atDevices, device).Add(item.Id);
        }
        else if (item.Location is AtStation at)
        {
            IdsOf(_atStations, at.Station).Add(item.Id);
        }
    }

    private static HashSet<ConsumableId> IdsOf<TPlace>(Dictionary<TPlace, HashSet<ConsumableId>> index, TPlace place)
        where TPlace : notnull
    {
        if (!index.TryGetValue(place, out var ids))
        {
            index[place] = ids = [];
        }

        return ids;
    }

    /// <summary>その所在の装置。装置の中でなければ null。</summary>
    private static DeviceSerialNumber? DeviceOf(ConsumableLocation location) => location switch
    {
        AtTransferUnit at => at.Device,
        InStocker at => at.Device,
        InProcessing at => at.Device,
        OnPlate at => at.Device,
        LostInSlot at => at.Device,
        _ => null,
    };

    /// <summary>その搬送で AGV に積んでいる消耗品（ID の順）。</summary>
    public IReadOnlyList<ConsumableItem> Carried(TransportId transport) =>
        [.. _items.Values.Where(c => c.Location is OnAgv onAgv && onAgv.Transport == transport).OrderBy(c => c.Id.Value, StringComparer.Ordinal)];

    // ---- 入庫した順と、出したステーション ----

    /// <summary>ステーションに入ったら、入庫した順の番号と日時を付ける（ステーションでなければ、何もしない）。</summary>
    public void NoteArrival(ConsumableId id, ConsumableLocation location, DateTimeOffset now)
    {
        if (location is AtStation)
        {
            _arrivals[id] = (_nextArrival++, now);
            _changed.Add(id);
        }
    }

    public void ForgetArrival(ConsumableId id)
    {
        _arrivals.Remove(id);
        _changed.Add(id);
    }

    /// <summary>入庫した順の番号（ステーションに入っていなければ 0）。</summary>
    public long ArrivalOrder(ConsumableId id) => _arrivals.TryGetValue(id, out var arrival) ? arrival.Order : 0;

    /// <summary>入庫した日時。</summary>
    /// <exception cref="KeyNotFoundException">ステーションに入っていないとき。</exception>
    public DateTimeOffset ArrivedAt(ConsumableId id) => _arrivals[id].At;

    /// <summary>消耗品を出したステーション。ステーションにあるあいだや、記録にないもの、覚えていないものは null。</summary>
    public StationSerialNumber? OriginOf(ConsumableId id) =>
        _items.TryGetValue(id, out var item) && item.Location is not AtStation && _origins.TryGetValue(id, out var station) ? station : null;

    // ---- 予約、廃棄リクエスト、出庫の頼み ----

    /// <summary>装置へ届けるものとして予約する。</summary>
    public void ReserveForDelivery(ConsumableId id, DeviceSerialNumber device)
    {
        _deliveries[id] = device;
        ClearWaiting(id);
    }

    /// <summary>回収するものとして予約する。</summary>
    public void ReserveForRecovery(ConsumableId id)
    {
        _recoveries.Add(id);
        ClearWaiting(id);
    }

    public void RequestDiscard(ConsumableId id, DeviceSerialNumber device)
    {
        _discards[id] = device;
        _changed.Add(id);
    }

    /// <summary>出庫を頼んだ。</summary>
    public void RequestShipping(ConsumableId id, DateTimeOffset now)
    {
        _shipping[id] = now;
        _changed.Add(id);
    }

    /// <summary>出庫の頼みを取り消す（また届けられるものになる）。</summary>
    /// <returns>取り消したか。頼んでいなければ、何も変えない。</returns>
    public bool CancelShipping(ConsumableId id)
    {
        if (!_shipping.Remove(id))
        {
            return false;
        }

        _changed.Add(id);
        return true;
    }

    /// <summary>届ける・回収する予約を解く（搬送の要求を取りやめたとき）。廃棄リクエストと出庫の頼みは残す。</summary>
    public void ReleasePlanned(ConsumableId id)
    {
        _deliveries.Remove(id);
        _recoveries.Remove(id);
    }

    /// <summary>
    /// その消耗品の届ける・回収する予約を外したまま <paramref name="evaluate"/> を計算し、予約を元のとおりに戻す
    /// （計算が例外で終わっても戻す。待っていることを知らせた覚えは変えない）。
    /// </summary>
    public T WithoutPlanned<T>(IReadOnlyCollection<ConsumableId> ids, Func<T> evaluate)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(evaluate);
        var deliveries = ids.Where(_deliveries.ContainsKey).Select(id => (Id: id, Device: _deliveries[id])).ToArray();
        var recoveries = ids.Where(_recoveries.Contains).ToArray();
        foreach (var id in ids)
        {
            _deliveries.Remove(id);
            _recoveries.Remove(id);
        }

        try
        {
            return evaluate();
        }
        finally
        {
            foreach (var (id, device) in deliveries)
            {
                _deliveries[id] = device;
            }

            _recoveries.UnionWith(recoveries);
        }
    }

    /// <summary>届ける・回収する予約と、廃棄リクエスト、出庫の頼みを外す（所在が記録と変わったときなど）。</summary>
    public void ReleaseAll(ConsumableId id)
    {
        _deliveries.Remove(id);
        _recoveries.Remove(id);
        if (_discards.Remove(id) | _shipping.Remove(id))
        {
            _changed.Add(id);
        }
    }

    /// <summary>
    /// 装置での受け渡しが終わった。降ろしたら届ける予約を、積み込んだら回収の予約と廃棄リクエストを外す（もう所在で数えられるため）。
    /// </summary>
    public void ForgetAfterDeviceTransfer(TransferSide side, ConsumableId id)
    {
        switch (side)
        {
            case TransferSide.Unload:
                _deliveries.Remove(id);
                break;
            case TransferSide.Load:
                _recoveries.Remove(id);
                if (_discards.Remove(id))
                {
                    _changed.Add(id);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(side), side, "想定していない受け渡しの向きです。");
        }
    }

    public bool IsReservedForDelivery(ConsumableId id) => _deliveries.ContainsKey(id);

    public bool TryGetDeliveryTarget(ConsumableId id, [NotNullWhen(true)] out DeviceSerialNumber? device) => _deliveries.TryGetValue(id, out device);

    /// <summary>その装置へ届ける予約をした消耗品。</summary>
    public IReadOnlyList<ConsumableItem> ReservedFor(DeviceSerialNumber device) => [.. _deliveries.Where(pair => pair.Value == device).Select(pair => _items[pair.Key])];

    public bool HasDeliveryTo(DeviceSerialNumber device) => _deliveries.ContainsValue(device);

    public bool HasDeliveries => _deliveries.Count > 0;

    public bool IsReservedForRecovery(ConsumableId id) => _recoveries.Contains(id);

    /// <summary>回収の予約をした消耗品（読むだけ）。</summary>
    public IReadOnlySet<ConsumableId> Recoveries => _recoveries;

    public bool HasRecoveries => _recoveries.Count > 0;

    public bool IsDiscardRequested(ConsumableId id) => _discards.ContainsKey(id);

    public bool IsShipping(ConsumableId id) => _shipping.ContainsKey(id);

    /// <summary>出庫を頼んで、まだ出ていない消耗品と、頼んだ時刻。</summary>
    public IReadOnlyDictionary<ConsumableId, DateTimeOffset> Shipping => _shipping;

    // ---- 届けられるものと、指名 ----

    /// <summary>ステーションにある、要確認でない新品で、出庫を頼んでいないもの（届けられるもの）か。</summary>
    public bool IsDeliverable(ConsumableItem item) =>
        item is { Location: AtStation, Condition: ConsumableCondition.New, NeedsCheck: false, Variety: not null } && !_shipping.ContainsKey(item.Id);

    /// <summary>届けられるもののうち、届ける予約も指名もしていないもの（だれでも使える在庫）か。</summary>
    public bool IsFreeStock(ConsumableItem item) => IsDeliverable(item) && !_deliveries.ContainsKey(item.Id) && !_designations.ContainsKey(item.Id);

    /// <summary>
    /// 届ける消耗品を指名する。届けられるもので、届ける予約も指名もないものに限る（登録されていないものも、指名できない）。
    /// </summary>
    /// <returns>指名したか。</returns>
    public bool Designate(ConsumableId id, DeviceSerialNumber device)
    {
        ForgetInvalidDesignations();
        if (!_items.TryGetValue(id, out var item) || !IsFreeStock(item))
        {
            return false;
        }

        _designations[id] = device;
        _changed.Add(id);
        return true;
    }

    /// <summary>指名を取り消す。</summary>
    /// <returns>指名していたか（していたら、その装置）。</returns>
    public bool CancelDesignation(ConsumableId id, [NotNullWhen(true)] out DeviceSerialNumber? device)
    {
        var canceled = _designations.Remove(id, out device);
        if (canceled)
        {
            _changed.Add(id);
        }

        return canceled;
    }

    public void ForgetDesignation(ConsumableId id)
    {
        if (_designations.Remove(id))
        {
            _changed.Add(id);
        }
    }

    public bool IsDesignated(ConsumableId id) => _designations.ContainsKey(id);

    public bool TryGetDesignation(ConsumableId id, [NotNullWhen(true)] out DeviceSerialNumber? device) => _designations.TryGetValue(id, out device);

    public bool HasDesignationTo(DeviceSerialNumber device) => _designations.ContainsValue(device);

    /// <summary>その装置へ届けるように指名した消耗品。</summary>
    public IReadOnlyList<ConsumableItem> DesignatedTo(DeviceSerialNumber device) => [.. _designations.Where(d => d.Value == device).Select(d => _items[d.Key])];

    /// <summary>その装置へ届けるように指名した、その品種の消耗品のうち、届ける予約をしていないもの（入庫した順）。</summary>
    public IReadOnlyList<ConsumableId> UnreservedDesignated(DeviceSerialNumber device, VarietyId variety) =>
        [.. _designations
            .Where(pair => pair.Value == device && _items[pair.Key].Variety == variety && !_deliveries.ContainsKey(pair.Key))
            .Select(pair => pair.Key)
            .OrderBy(ArrivalOrder)];

    /// <summary>条件に合わなくなった（積み込んだ、出庫した、要確認になったなど）指名を外す。</summary>
    public void ForgetInvalidDesignations()
    {
        foreach (var id in _designations.Keys.Where(id => !_items.TryGetValue(id, out var item) || !IsDeliverable(item)).ToArray())
        {
            _designations.Remove(id);
            _changed.Add(id);
        }
    }
    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var items = new Dictionary<ConsumableId, ConsumableItem>(_items, _items.Comparer);
        var arrivals = new Dictionary<ConsumableId, (long Order, DateTimeOffset At)>(_arrivals, _arrivals.Comparer);
        var origins = new Dictionary<ConsumableId, StationSerialNumber>(_origins, _origins.Comparer);
        var deliveries = new Dictionary<ConsumableId, DeviceSerialNumber>(_deliveries, _deliveries.Comparer);
        var recoveries = new HashSet<ConsumableId>(_recoveries, _recoveries.Comparer);
        var discards = new Dictionary<ConsumableId, DeviceSerialNumber>(_discards, _discards.Comparer);
        var shipping = new Dictionary<ConsumableId, DateTimeOffset>(_shipping, _shipping.Comparer);
        var designations = new Dictionary<ConsumableId, DeviceSerialNumber>(_designations, _designations.Comparer);
        var waitNoticed = new HashSet<(ConsumableId Id, TransportWaitReason Reason)>(_waitNoticed, _waitNoticed.Comparer);
        var changed = new HashSet<ConsumableId>(_changed, _changed.Comparer);
        var nextArrival = _nextArrival;
        return () =>
        {
            StateCopies.Refill(_items, items);
            _atDevices.Clear();
            _atStations.Clear();
            foreach (var item in _items.Values)
            {
                Index(item);
            }

            StateCopies.Refill(_arrivals, arrivals);
            StateCopies.Refill(_origins, origins);
            StateCopies.Refill(_deliveries, deliveries);
            StateCopies.Refill(_recoveries, recoveries);
            StateCopies.Refill(_discards, discards);
            StateCopies.Refill(_shipping, shipping);
            StateCopies.Refill(_designations, designations);
            StateCopies.Refill(_waitNoticed, waitNoticed);
            StateCopies.Refill(_changed, changed);
            _nextArrival = nextArrival;
        };
    }
}
