using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// プレートに載ったまま置く装置の、プレートの要る置き場所と、ステーションへのプレートの頼み（docs/domain.md「ステーション」「装置のストッカー」）。
/// どの置き場所のプレートを、どのステーションに、いつ頼むかは搬送計画が決め、ここは頼みの記録と、ステーションとのやり取りを受け持つ。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>頼んだプレートの台帳。段階の進み方は台帳が決め、ここは保存、タイマー、通信、イベントを受け持つ。</summary>
    private readonly PlateRequestBook _plateRequests = new();

    /// <summary>装置のプレートの置き場所の様子（置いてあるプレート、要るようになった時刻、作れないと知らせた置き場所）。</summary>
    private readonly PlatePlaceBook _platePlaces = new();

    /// <summary>ステーションの、プレートを作るための様子（空のプレートの枚数、作れないと応答したステーション）。</summary>
    private readonly StationPlateStock _stationPlates = new();

    /// <summary>ステーションでプレートを作れるかの判断（台帳を読むだけ）。</summary>
    private PlateMaking PlateMaking => new(_ledger, _plateRequests, _stationPlates);

    /// <summary>応答を待っているプレートの、応答待ちのタイマー。</summary>
    private readonly Dictionary<PlateRequestId, ITimer> _plateTimers = [];

    /// <summary>頼んでから、応答もできた知らせもないときに画面で知らせるまでの時間。</summary>
    public TimeSpan PlateAnswerTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// プレートの要る置き場所（設定の個数の合計が1個以上で、頼んでいる途中のプレートがない）。装置の ID と置き場所の番号の順。
    /// </summary>
    public IReadOnlyList<PlateNeed> PlateNeeds() => Locked(() =>
    {
        ForgetInvalidDesignations();
        return PlateNeedFinder.Find(_catalog, _ledger, _plateRequests, _platePlaces, timeProvider.GetUtcNow());
    });

    /// <summary>
    /// そのプレートを作れるステーション（その種類を扱い、作れないと応答しておらず、載せる品種と個数と、空のプレートがそろう）。ID の順。
    /// 頼んでいる途中のプレートのぶんの在庫と空のプレートは、取ってあるものとして数えない。指名したものがあれば、それがあるステーションだけ。
    /// </summary>
    public IReadOnlyList<PlateStationCandidate> PlateStationCandidates(PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return Locked(() =>
        {
            ForgetInvalidDesignations();
            var making = PlateMaking;
            return _catalog.Stations.Values
                .Where(s => s.Handles(need.Kind) && !_stationPlates.IsRefused(s.Id) && making.CanMake(s.Id, need))
                .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
                .Select(s => new PlateStationCandidate(s.Id, making.OldestArrivalAt(s.Id, need)))
                .ToArray();
        });
    }

    /// <summary>そのプレートが、どのステーションでも作れないわけ。</summary>
    public PlateLack PlateLackOf(PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return Locked(() =>
        {
            var handling = _catalog.Stations.Values.Where(s => s.Handles(need.Kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray();
            return PlateMaking.LackOf(need, handling);
        });
    }

    /// <summary>
    /// どのステーションでも作れないことを知らせる（置き場所ごとに、足りなくなったときに1回）。足りない品種は補充を頼み、
    /// 空のプレートが足りないステーションは上位システムに知らせる。
    /// </summary>
    public Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, CancellationToken cancellationToken) =>
        SendingAsync(outbox => NotifyPlateShortageAsync(need, lack, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="NotifyPlateShortageAsync(PlateNeed, PlateLack, CancellationToken)"/>
    /// <param name="outbox">頼む・知らせる通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(lack);
        ArgumentNullException.ThrowIfNull(outbox);
        var (first, emptyShort) = await LockedAsync(() =>
        {
            var first = _platePlaces.NoteShortage(need.Device, need.Place);
            var emptyShort = lack.StationsWithoutEmptyPlate.Where(station => _stationPlates.NoteShort(station, need.PlateType)).ToArray();
            return (first, emptyShort);
        }, cancellationToken).ConfigureAwait(false);

        if (!first)
        {
            return;
        }

        foreach (var variety in lack.Varieties)
        {
            await RequestReplenishmentAsync(variety.Variety, variety.Count, outbox, cancellationToken).ConfigureAwait(false);
        }

        foreach (var station in emptyShort)
        {
            Defer(
                outbox,
                new OutboundCall(ExternalPartner.Upstream, ExternalCall.EmptyPlateShortage, ct => upstream.NotifyEmptyPlatesShortAsync(station, need.PlateType, ct)),
                $"plate:{need.Device}:{need.Place}");
        }

        await publisher.PublishAsync(
            new PlateShortageNoticed(EventMetadata.Start($"plate:{need.Device}:{need.Place}", timeProvider), need.Device, need.Place, lack),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// ステーションにプレートを頼む（同じ装置のぶんをまとめて）。頼んでから作れなくなったもの（ほかの頼みで在庫を取った、など）は頼まない。
    /// 頼む通信が失敗しても、届いたかわからないので、頼んだものとして扱う（応答がなければ、決まった時間で画面に知らせる）。
    /// </summary>
    /// <returns>頼んだプレートの番号。</returns>
    public Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, CancellationToken cancellationToken) =>
        SendingAsync(outbox => RequestPlatesAsync(station, needs, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestPlatesAsync(StationSerialNumber, IReadOnlyList{PlateNeed}, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(outbox);
        var orders = await LockedAsync(() =>
        {
            Station(station);
            var now = timeProvider.GetUtcNow();
            var made = new List<PlateOrder>();
            foreach (var need in needs)
            {
                if (!Station(station).Handles(need.Kind) || _stationPlates.IsRefused(station) || !PlateMaking.CanMake(station, need)
                    || _plateRequests.Open(need, station, now) is not PlateRequestChange.Saved { Record: var record } opened)
                {
                    continue;
                }

                Apply(opened);
                _platePlaces.NoteRequested(need.Device, need.Place);
                StartAnswerTimer(record);
                made.Add(new PlateOrder(record.Id, record.Device, record.Place, record.PlateType, record.Contents, record.Designated));
            }

            return made;
        }, cancellationToken).ConfigureAwait(false);

        if (orders.Count == 0)
        {
            return [];
        }

        foreach (var group in orders.GroupBy(o => o.Device))
        {
            // 失敗しても、頼んだものとして扱う（記録は残したまま。応答がなければ、決まった時間でも画面に知らせる）
            PlateOrder[] batch = [.. group];
            Defer(outbox, new OutboundCall(new StationPartner(station), ExternalCall.PlateRequest, ct => stations.RequestPlatesAsync(station, batch, ct)), $"station:{station}");
        }

        await PublishStockChangedAsync($"station:{station}", cancellationToken).ConfigureAwait(false);
        return [.. orders.Select(o => o.Id)];
    }

    /// <summary>
    /// ステーションが、頼んだプレートを作れるかを応答した。作れないなら頼みを消し、そのステーションには、在庫か空のプレートが増えるまで頼まない。
    /// 知らない番号や、もう応答した頼みへの応答は、何もしない（同じ知らせが2回届いたときや、取りやめたあと）。
    /// </summary>
    public async Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var changed = await LockedAsync(() =>
        {
            var change = _plateRequests.Answer(request, answer);
            Apply(change);
            if (change is PlateRequestChange.Removed { Record: var refused })
            {
                // 作れないと応答したステーションには、在庫か空のプレートが増えるまで頼まない
                if (_stationPlates.NoteRefused(refused.Station))
                {
                    _persistence.SaveRefusedStation(refused.Station);
                }
            }

            return change is not PlateRequestChange.Unchanged;
        }, cancellationToken).ConfigureAwait(false);

        if (changed)
        {
            await PublishStockChangedAsync($"plate:{request}", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// ステーションが、頼んだプレートができたと知らせてきた（載せた消耗品の ID）。知らせを正とし、その ID を在庫から外す。
    /// 頼んだ品種や個数と合わなければ、そのまま届け、画面で知らせる。知らない番号や、もうできた頼みへの知らせは、何もしない。
    /// </summary>
    public async Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(made);
        var (changed, mismatch, station) = await LockedAsync(() =>
        {
            if (_plateRequests.Made(request, made) is not PlateRequestChange.Saved { Record: var done } change)
            {
                return (false, false, (StationSerialNumber?)null);
            }

            Apply(change);
            var matches = PlateRequestBook.ContentsMatch(done, made.Select(id => _ledger.TryFind(id, out var c) ? c.Variety : null));
            return (true, !matches, (StationSerialNumber?)done.Station);
        }, cancellationToken).ConfigureAwait(false);

        if (!changed)
        {
            return;
        }

        if (mismatch)
        {
            await publisher.PublishAsync(new PlateContentsMismatched(EventMetadata.Start($"plate:{request}", timeProvider), request, station!, made), cancellationToken).ConfigureAwait(false);
        }

        await PublishStockChangedAsync($"plate:{request}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>装置の置き場所にあるプレートの種類。プレートがなければ false。</summary>
    public bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateTypeId? plateType)
    {
        plateType = Locked(() => _platePlaces.PlacedType(device, place));
        return plateType is not null;
    }

    /// <summary>頼んだプレート（取りやめたか届けたあとなら null）。</summary>
    public PlateRequestRecord? PlateRequest(PlateRequestId request) => Locked(() => _plateRequests.Find(request));

    bool IConsumablesPlanning.TryGetPlateRequest(PlateRequestId request, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestRecord? record)
    {
        record = PlateRequest(request);
        return record is not null;
    }

    /// <summary>作れると応答があったか、できたプレートのうち、まだ搬送を頼んでいないもの（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> PlatesToDeliver() => Locked(_plateRequests.ToDeliver);

    /// <summary>搬送を頼んだのに、置き場所の設定が頼んだ中身と変わったもの（番号の順）。AGV を割り当てる前なら、取りやめて頼み直す。</summary>
    public IReadOnlyList<PlateRequestRecord> StalePlateDeliveries() => Locked(() =>
        _plateRequests.WithDelivery().Where(r => !MatchesSetting(r) && !IsPlateLoaded(r)).ToArray());

    /// <summary>その頼みのプレートを、AGV が積んでいるか（積んだあとは、搬送を取りやめ直さない。止まったら、届け先を探すか返す）。</summary>
    private bool IsPlateLoaded(PlateRequestRecord request) =>
        request.Delivery is PlateDeliveryRequested { Transport: var transport } && _ledger.Carried(transport).Count > 0;

    bool IConsumablesPlanning.TryGetPlateLoadedBy(TransportId loadedBy, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestRecord? record)
    {
        record = Locked(() => _plateRequests.DeliveredBy(loadedBy) is { } found && IsPlateLoaded(found) ? found : null);
        return record is not null;
    }

    /// <summary>積んだまま止まっているプレートの、届け先にできる置き場所（docs/domain.md「配車」）。</summary>
    public IReadOnlyList<PlateDestination> PlateDestinationsFor(PlateRequestId request) => Locked(() =>
        _plateRequests.Find(request) is { } record
            ? PlateNeedFinder.DestinationsFor(_catalog, _plateRequests, _platePlaces, record, LoadedVarieties(record), timeProvider.GetUtcNow())
            : []);

    /// <summary>プレートに載っている（載せる）品種。できたあとは現物、できる前は頼んだ中身。品種のわからない現物は null。</summary>
    private IEnumerable<VarietyId?> LoadedVarieties(PlateRequestRecord record) =>
        record.Stage == PlateRequestStage.Made
            ? record.Made.Select(id => _ledger.Find(id)?.Variety)
            : record.Contents.SelectMany(c => Enumerable.Repeat<VarietyId?>(c.Variety, c.Count));

    /// <summary>積んだまま止まっているプレートの届け先を、その置き場所に変える。</summary>
    public void RedirectPlate(PlateRequestId request, DeviceSerialNumber device, int place) => Locked(() =>
    {
        if (!Layout(device).HasPlace(place))
        {
            throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
        }

        if (_platePlaces.IsPlaced(device, place))
        {
            throw new InvalidOperationException($"装置 {device} の置き場所 {place} には、プレートが置いてあります。");
        }

        var priority = _catalog.Settings.TryGetValue(device, out var setting) && setting.Places.TryGetValue(place, out var placeSetting)
            ? placeSetting.Priority
            : DevicePriority.Unranked;
        Apply(_plateRequests.Redirect(request, device, place, priority, _platePlaces.NeededSince(device, place, timeProvider.GetUtcNow())));
    });

    /// <summary>そのプレートを届ける搬送を頼んだ。</summary>
    public void NotePlateDeliveryRequested(PlateRequestId request, TransportId transport) => Locked(() =>
    {
        Apply(_plateRequests.SetDelivery(request, PlateDelivery.By(transport)));
        if (_plateRequests.Find(request) is { } record)
        {
            _platePlaces.ClearWaiting(record.Device, record.Place); // 搬送を頼めたので、もう待っていない
        }
    });

    /// <summary>そのプレートを届ける搬送が、積む前に取りやめになった（また頼む）。</summary>
    public void NotePlateDeliveryCanceled(PlateRequestId request) => Locked(() => Apply(_plateRequests.SetDelivery(request, PlateDelivery.NotRequested)));

    /// <summary>頼んだ中身が、今の置き場所の設定のとおりか（頼みがなければ false）。</summary>
    public bool PlateMatchesSetting(PlateRequestId request) =>
        Locked(() => _plateRequests.Find(request) is { } record && MatchesSetting(record) && !_platePlaces.IsPlaced(record.Device, record.Place));

    /// <summary>搬送を頼んだプレートのうち、届け先の置き場所に、もうプレートがあるもの（docs/domain.md「プレート」）。</summary>
    public IReadOnlyList<PlateRequestRecord> BlockedPlateDeliveries() => Locked(() =>
        _plateRequests.WithDelivery().Where(r => _platePlaces.IsPlaced(r.Device, r.Place)).ToArray());

    /// <summary>
    /// できたプレートを、ステーションに置いたまま頼みを終える（docs/domain.md「ステーション」。設定が変わって、届け先がなくなったとき）。
    /// ステーションへの頼みは取り消さない（外へ出した依頼は変えない）。まだできていない頼みや、搬送を頼んだ頼みは、終えない。
    /// </summary>
    public void ReleaseMadePlate(PlateRequestId request) => Locked(() =>
    {
        if (_plateRequests.Find(request) is { Stage: PlateRequestStage.Made, Delivery: PlateDeliveryNotRequested } record)
        {
            _platePlaces.ClearWaiting(record.Device, record.Place);
            Apply(_plateRequests.Close(request));
        }
    });

    /// <summary>
    /// 台帳が決めた変わり方の後始末（ロックの中で呼ぶ）。保存してから台帳に反映し、応答を待たなくなった頼みのタイマーを止める。
    /// 頼みの変わり方は、すべてここを通す。
    /// </summary>
    private void Apply(PlateRequestChange change)
    {
        switch (change)
        {
            case PlateRequestChange.Unchanged:
                return;
            case PlateRequestChange.Saved { Record: var record }:
                _persistence.SavePlateRequest(record);
                _plateRequests.Commit(change);
                if (record.Stage != PlateRequestStage.Requested)
                {
                    StopAnswerTimer(record.Id);
                }

                return;
            case PlateRequestChange.Removed { Record: var record }:
                _persistence.DeletePlateRequest(record.Id);
                _plateRequests.Commit(change);
                StopAnswerTimer(record.Id);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "知らない変わり方です。");
        }
    }

    /// <summary>頼んだ中身が、今の置き場所の設定のとおりか。</summary>
    private bool MatchesSetting(PlateRequestRecord request) => PlateNeedFinder.MatchesSetting(_catalog, request);

    /// <summary>できたプレートに載っている消耗品か。</summary>
    private bool IsOnMadePlate(ConsumableId id) => _plateRequests.IsOnMadePlate(id);

    /// <summary>応答待ちのタイマーを始める。頼んだ時刻から数え、もう過ぎていればすぐ知らせる。</summary>
    private void StartAnswerTimer(PlateRequestRecord record)
    {
        var due = record.RequestedAt + PlateAnswerTimeout - timeProvider.GetUtcNow();
        _plateTimers[record.Id] = timeProvider.CreateTimer(_ => _ = OnPlateUnansweredAsync(record.Id), null, due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
    }

    private void StopAnswerTimer(PlateRequestId request)
    {
        if (_plateTimers.Remove(request, out var timer))
        {
            timer.Dispose();
        }
    }

    /// <summary>応答もできた知らせもないまま、決まった時間がたった。まだ応答を待っていれば、1回だけ画面で知らせる。</summary>
    private async Task OnPlateUnansweredAsync(PlateRequestId request)
    {
        var record = await LockedAsync(() =>
        {
            StopAnswerTimer(request);
            var change = _plateRequests.NoteUnanswered(request);
            Apply(change);
            return change is PlateRequestChange.Saved saved ? saved.Record : null;
        }, CancellationToken.None).ConfigureAwait(false);

        if (record is not null)
        {
            await publisher.PublishAsync(
                new PlateRequestUnanswered(EventMetadata.Start($"plate:{request}", timeProvider), request, record.Station, record.Device, record.Place),
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 置き場所の設定が変わったところの、プレートが要るようになった時刻を、設定した時刻にする（ロックの中で呼ぶ）。
    /// ステーションに頼んだプレートは、取り消さない（外へ出した依頼は変えない。できたあと、搬送計画が届け先を決め直す）。
    /// </summary>
    private void ApplyPlaceSettingChanges(DeviceSerialNumber device, DeviceStockerSetting before, DeviceStockerSetting after)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var place in before.Places.Keys.Union(after.Places.Keys))
        {
            var old = before.Places.GetValueOrDefault(place);
            var current = after.Places.GetValueOrDefault(place);
            if (old == current)
            {
                continue;
            }

            if (current is null)
            {
                _persistence.DeletePlateNeededSince(device, place);
                _platePlaces.NoteSettingRemoved(device, place);
            }
            else
            {
                _persistence.SavePlateNeededSince(device, place, now);
                _platePlaces.NoteSettingChanged(device, place, now);
            }
        }
    }

    /// <summary>
    /// プレートの搬送の受け渡しの許可を出す（ロックの中で呼ぶ。通信は、ロックを外してから送る）。ステーションで積むときは、できる前でも許可を出す。
    /// 装置で降ろすときは、置き場所の番号と、その搬送で積んだ消耗品の ID を入れる。
    /// </summary>
    private void GrantPlateTransfer(TransferPermissionRequested requested, PlateRequestId plate, List<OutboundCall> outbox)
    {
        var request = _plateRequests.Find(plate)
            ?? throw new InvalidOperationException($"プレート {plate} は頼んでいません（取りやめたあとか、届けたあと）。");

        var (device, station) = Endpoints.Parse(requested.Endpoint);
        switch ((requested.Side, device, station))
        {
            case (TransferSide.Load, null, { } from):
                _pending[requested.Transport] = new PendingTransfer(new TransferEnd.Station(from), TransferSide.Load, request.Made) { Plate = plate };
                outbox.Add(new OutboundCall(new StationPartner(from), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Station(from), requested.Transport, TransferSide.Load, new StationPlateTransferContents(plate), ct)));
                break;
            case (TransferSide.Unload, null, { } back):
                // 積んだまま止まったプレートを、出したステーションへ返す（載っているものは、ステーションの在庫に戻る）
                var returned = _ledger.Carried(LoadedBy(request, requested.Transport)).Select(c => c.Id).ToArray();
                _pending[requested.Transport] = new PendingTransfer(new TransferEnd.Station(back), TransferSide.Unload, returned) { Plate = plate };
                outbox.Add(new OutboundCall(new StationPartner(back), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Station(back), requested.Transport, TransferSide.Unload, new StationPlateTransferContents(plate), ct)));
                break;
            case (TransferSide.Unload, { } to, null):
                var cargo = _ledger.Carried(LoadedBy(request, requested.Transport))
                    .Select(c => c.Id)
                    .OrderBy(id => request.Made.ToList().IndexOf(id) is var i && i >= 0 ? i : int.MaxValue)
                    .ThenBy(id => id.Value, StringComparer.Ordinal)
                    .ToArray();
                _pending[requested.Transport] = new PendingTransfer(new TransferEnd.PlatePlace(to, request.Place), TransferSide.Unload, cargo) { Plate = plate };
                outbox.Add(new OutboundCall(new DevicePartner(to), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Device(to), requested.Transport, TransferSide.Unload, new DevicePlateTransferContents(request.Place, cargo), ct)));
                break;
            default:
                throw new InvalidOperationException($"プレートの搬送で、思わない受け渡しです（{requested.Endpoint}、{requested.Side}）。");
        }
    }

    /// <summary>
    /// プレートを積んだ搬送。積んだまま止まって、AGV 自身を搬送元にした搬送で降ろすときも、ものは最初に積んだ搬送のまま。
    /// </summary>
    private static TransportId LoadedBy(PlateRequestRecord request, TransportId unloading) =>
        request.Delivery is PlateDeliveryRequested { Transport: var loadedBy } ? loadedBy : unloading;

    /// <summary>
    /// プレートの受け渡しが終わった（ロックの中で呼ぶ）。積んだなら、できる前に積んだときは積んだ ID をプレートの中身とする。
    /// 降ろしたなら、置き場所にプレートを置き、頼みを終える。
    /// </summary>
    private void CompletePlateTransfer(PendingTransfer pending, IReadOnlyList<ConsumableId> transferred)
    {
        if (pending.Plate is not { } plate || _plateRequests.Find(plate) is not { } request)
        {
            return;
        }

        if (pending.Side == TransferSide.Load)
        {
            Apply(_plateRequests.Made(plate, transferred)); // できる前に積んだら、積んだ ID を中身とする（もうできていれば変えない）
            return;
        }

        if (pending.End is TransferEnd.Station { Id: var station })
        {
            _platePlaces.ClearWaiting(request.Device, request.Place);

            // ステーションへ返した：頼みを終える。在庫が増えたので、そのステーションにまた頼める（空のプレートの枚数は、ステーションの知らせを待つ）
            NoteStockArrived(station);
            Apply(_plateRequests.Close(plate));
            return;
        }

        _persistence.SavePlacedPlate(request.Device, request.Place, request.PlateType);
        _platePlaces.Place(request.Device, request.Place, request.PlateType);
        Apply(_plateRequests.Close(plate));
    }

    /// <summary>プレートの受け渡しの途中で中断した（ロックの中で呼ぶ）。プレートそのものも所在不明になるので、頼みを終える。</summary>
    private void AbandonPlateTransfer(PendingTransfer pending)
    {
        if (pending.Plate is { } plate)
        {
            Apply(_plateRequests.Close(plate));
        }
    }

    /// <summary>その置き場所に、プレートがあるか、頼んでいるプレートがあるか。</summary>
    private bool IsPlaceOccupied(DeviceSerialNumber device, int place) =>
        _platePlaces.IsPlaced(device, place) || _plateRequests.HasFor(device, place);

    /// <summary>起動したときに、頼んだプレートを戻す（応答待ちのタイマーは、頼んだ時刻から数え続ける）。</summary>
    private void LoadPlateRequests(IReadOnlyList<PlateRequestRecord> requests)
    {
        foreach (var request in requests)
        {
            Station(request.Station);
            _plateRequests.Restore(request);
            if (request.Stage == PlateRequestStage.Requested && !request.UnansweredNoticed)
            {
                StartAnswerTimer(request);
            }
        }
    }

    // ---- プレートの回収（docs/domain.md「プレート」「装置のストッカー」） ----

    /// <summary>
    /// 装置から、プレートごとの回収の指示が来た（載っている消耗品を使い切っていなくても回収する）。
    /// 記録ではその置き場所にプレートがなければ、装置の知らせを正とする（基本の原則4）。置き場所の設定からプレートの種類がわかれば、
    /// プレートがあるものとして記録を直し（載っているものは、わからない）、回収を決める。わからなければ、記録は変えない。どちらも画面で知らせる。
    /// もう回収を決めていれば、何もしない（同じ知らせが2回届いたときと同じ）。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">装置に、その置き場所がないとき。</exception>
    public async Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken)
    {
        var (unrecorded, decided) = await LockedAsync(() =>
        {
            if (!Layout(device).HasPlace(place))
            {
                throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
            }

            var unrecorded = !_platePlaces.IsPlaced(device, place);
            if (unrecorded && PlateTypeOfSetting(device, place) is { } plateType)
            {
                // 装置の知らせを正として、プレートがあるものとして記録を直す
                _persistence.SavePlacedPlate(device, place, plateType);
                _platePlaces.Place(device, place, plateType);
            }

            return (unrecorded, DecidePlateRecovery(device, place, PlateRecoveryReason.DeviceInstruction));
        }, cancellationToken).ConfigureAwait(false);

        if (unrecorded)
        {
            await publisher.PublishAsync(
                new UnrecordedPlateReported(EventMetadata.Start($"plate:{device}:{place}", timeProvider), device, place, Recorded: decided, UnrecordedPlateReport.RecoveryInstruction), cancellationToken).ConfigureAwait(false);
        }

        if (decided)
        {
            await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>置き場所の設定の品種の、消耗品の種類のプレートの種類。設定がないか空なら、わからない（null）。</summary>
    private PlateTypeId? PlateTypeOfSetting(DeviceSerialNumber device, int place) =>
        _catalog.Settings.TryGetValue(device, out var setting)
        && setting.Places.TryGetValue(place, out var placeSetting)
        && placeSetting.Counts.Keys.Select(VarietyKind).FirstOrDefault() is { } kind
        && KindSettings(kind).Carriage is PlateCarriage carriage
            ? carriage.Plate
            : null;

    /// <summary>
    /// その置き場所のプレートの搬送を頼めずに、待っていることを知らせる（基本の原則5。置き場所とわけごとに、待ちはじめたときに1回）。
    /// </summary>
    public async Task NotifyPlateWaitingAsync(DeviceSerialNumber device, int place, PlateWaitReason reason, CancellationToken cancellationToken)
    {
        var first = await LockedAsync(() =>
        {
            Layout(device);
            return _platePlaces.NoteWaiting(device, place, reason);
        }, cancellationToken).ConfigureAwait(false);

        if (first)
        {
            await publisher.PublishAsync(
                new PlateTransportWaiting(EventMetadata.Start($"plate:{device}:{place}", timeProvider), device, place, reason), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// その消耗品の搬送を頼めずに、待っていることを知らせる（基本の原則5。消耗品とわけごとに、待ちはじめたときに1回）。
    /// </summary>
    public async Task NotifyTransportWaitingAsync(IReadOnlyList<ConsumableId> consumables, TransportWaitReason reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        var fresh = await LockedAsync(() => consumables.Where(id => _ledger.NoteWaiting(id, reason)).ToArray(), cancellationToken).ConfigureAwait(false);
        if (fresh.Length > 0)
        {
            await publisher.PublishAsync(
                new ConsumableTransportWaiting(EventMetadata.Start($"waiting:{fresh[0]}", timeProvider), fresh, reason), cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task NotifyStockerJamsAsync(IReadOnlyList<StockerJam> jams, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jams);
        var fresh = await LockedAsync(
            () =>
            {
                _jamNoticed.IntersectWith(jams.Select(j => j.Device)); // 詰まりが解けた装置は、また知らせられる
                return jams.Where(j => _jamNoticed.Add(j.Device)).ToArray();
            },
            cancellationToken).ConfigureAwait(false);
        foreach (var jam in fresh)
        {
            await publisher.PublishAsync(
                new StockerJammed(EventMetadata.Start($"stocker:{jam.Device}", timeProvider), jam.Device, jam.Lacking), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>回収すると決めて、まだ搬送を頼んでいないプレート。加工部に取り込んでいるものがあるプレートは、戻るまで入れない。</summary>
    public IReadOnlyList<PlateRecovery> PlatesToRecover() => Locked(() =>
        _platePlaces.RecoveriesToRequest().Where(r => !HasTakenFrom(r.Device, r.Place)).Select(r =>
        {
            var items = _ledger.Items.Where(c => c.Location == new OnPlate(r.Device, r.Place)).OrderBy(c => c.Id.Value, StringComparer.Ordinal).ToArray();
            var priority = _catalog.Settings.TryGetValue(r.Device, out var setting) && setting.Places.TryGetValue(r.Place, out var place)
                ? place.Priority
                : DevicePriority.Unranked;
            var origin = items.Select(c => _ledger.OriginOf(c.Id)).OfType<StationSerialNumber>().FirstOrDefault() is { } station
                ? ConsumableOrigin.From(station)
                : ConsumableOrigin.Unknown;

            // プレートは消耗品の種類ごとに専用。載っているものの種類か、プレートの種類から、扱うステーションを決める。
            // 種類がわからなければ、推測で返す先を選ばない（候補なし。返す先が決まらないので、搬送は頼まれない）
            // 回収すると決めたプレートは、置いてあるあいだだけ決めておく（積んだら決めたことも消える）
            var plateType = _platePlaces.PlacedType(r.Device, r.Place) ?? throw new InvalidOperationException($"装置 {r.Device} の置き場所 {r.Place} に、回収するプレートがありません。");
            var kind = items.Select(c => c.Kind).OfType<ConsumableKind>().FirstOrDefault()
                ?? _catalog.Kinds.Values.Where(k => k.Carriage is PlateCarriage carriage && carriage.Plate == plateType).Select(k => k.Kind).FirstOrDefault();
            var handling = _catalog.Stations.Values
                .Where(s => kind is not null && s.Handles(kind))
                .Select(s => s.Id)
                .OrderBy(id => id.Value, StringComparer.Ordinal)
                .ToArray();
            return new PlateRecovery(r.Device, r.Place, plateType, priority, r.DecidedAt, r.Reason, origin, handling, [.. items.Select(c => c.Id)]);
        }).ToArray());

    /// <summary>そのプレートを回収する搬送を頼んだ。</summary>
    public void NotePlateRecoveryRequested(DeviceSerialNumber device, int place, TransportId transport) =>
        Locked(() => _platePlaces.NoteRecoveryRequested(device, place, transport));

    /// <summary>そのプレートを回収する搬送が、積む前に取りやめになった（また頼む）。</summary>
    public void NotePlateRecoveryCanceled(DeviceSerialNumber device, int place) => Locked(() => _platePlaces.NoteRecoveryCanceled(device, place));

    /// <summary>
    /// プレートの消耗品が、すべて廃棄になっていたら、回収すると決める（ロックの中で呼ぶ）。そのプレートから加工部に取り込んでいるものも、
    /// プレートの消耗品として数える。
    /// </summary>
    private void DecidePlateRecoveryIfAllDiscarded(OnPlate plate)
    {
        var items = _ledger.Items.Where(c => c.Location == plate || IsTakenFrom(c, plate)).ToArray();
        if (items.Length > 0 && items.All(c => _ledger.IsDiscardRequested(c.Id)))
        {
            DecidePlateRecovery(plate.Device, plate.Place, PlateRecoveryReason.AllDiscarded);
        }
    }

    /// <summary>そのプレートから、加工部に取り込んでいる消耗品か。</summary>
    private static bool IsTakenFrom(ConsumableItem item, OnPlate plate) =>
        item.Location is InProcessing { Home: ProcessingHome.HomePlace home } processing && processing.Device == plate.Device && home.Place == plate.Place;

    /// <summary>そのプレートから、加工部に取り込んでいる消耗品があるか（ロックの中で呼ぶ）。</summary>
    private bool HasTakenFrom(DeviceSerialNumber device, int place) =>
        _ledger.Items.Any(c => IsTakenFrom(c, new OnPlate(device, place)));

    /// <summary>
    /// 回収すると決めたが、加工部に取り込んでいる消耗品があるので、まだ回収を頼めないプレート（すべてプレートに戻るまで待つ）。
    /// </summary>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlateRecoveriesWaitingForProcessing() => Locked(() =>
        (IReadOnlyList<(DeviceSerialNumber, int)>)[.. _platePlaces.RecoveriesToRequest().Where(r => HasTakenFrom(r.Device, r.Place)).Select(r => (r.Device, r.Place))]);

    /// <summary>置き場所のプレートを回収すると決め、決めたら残す（ロックの中で呼ぶ）。</summary>
    /// <returns>決めたか（プレートがないか、もう決めていれば false）。</returns>
    private bool DecidePlateRecovery(DeviceSerialNumber device, int place, PlateRecoveryReason reason)
    {
        var now = timeProvider.GetUtcNow();
        if (!_platePlaces.DecideRecovery(device, place, now, reason))
        {
            return false;
        }

        _persistence.SavePlateRecovery(device, place, now, reason);
        return true;
    }

    /// <summary>ステーションに在庫が増えた。作れないと応答していたら、また頼めるようにして残す（ロックの中で呼ぶ）。</summary>
    private void NoteStockArrived(StationSerialNumber station)
    {
        if (_stationPlates.NoteStockArrived(station))
        {
            _persistence.DeleteRefusedStation(station);
        }
    }

    /// <summary>
    /// 装置の置き場所から回収するプレートの、受け渡しの許可を出す（ロックの中で呼ぶ）。装置で積むときは、取り出す置き場所の番号を入れる。
    /// ステーションで降ろすときは、載っている消耗品の ID を入れる。
    /// </summary>
    private void GrantPlateRecoveryTransfer(TransferPermissionRequested requested, DeviceSerialNumber device, int place, List<OutboundCall> outbox)
    {
        var (endDevice, endStation) = Endpoints.Parse(requested.Endpoint);
        switch ((requested.Side, endDevice, endStation))
        {
            case (TransferSide.Load, { } from, null) when from == device && _platePlaces.IsPlaced(device, place):
                var onPlate = _ledger.Items.Where(c => c.Location == new OnPlate(device, place)).Select(c => c.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray();
                _pending[requested.Transport] = new PendingTransfer(new TransferEnd.PlatePlace(from, place), TransferSide.Load, onPlate);
                outbox.Add(new OutboundCall(new DevicePartner(from), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Device(from), requested.Transport, TransferSide.Load, new DevicePlateTransferContents(place, onPlate), ct)));
                break;
            case (TransferSide.Unload, null, { } to):
                var carried = _ledger.Carried(requested.Transport).Select(c => c.Id).ToArray();
                _pending[requested.Transport] = new PendingTransfer(new TransferEnd.Station(to), TransferSide.Unload, carried);
                outbox.Add(new OutboundCall(new StationPartner(to), ExternalCall.TransferPermission, ct => transfers.GrantAsync(Requester, TransferPartner.Station(to), requested.Transport, TransferSide.Unload, new StationTransferContents(carried), ct)));
                break;
            default:
                throw new InvalidOperationException($"プレートの回収で、思わない受け渡しです（{requested.Endpoint}、{requested.Side}、装置 {device} の置き場所 {place}）。");
        }
    }

    /// <summary>
    /// 回収するプレートの受け渡しが終わった（ロックの中で呼ぶ）。装置で積んだら、置き場所を空ける。
    /// ステーションで降ろしても、空のプレートの枚数は増やさない（枚数は、ステーションの知らせを正とする。基本の原則4）。
    /// </summary>
    private void CompletePlateRecoveryTransfer(PendingTransfer pending)
    {
        if (pending is { End: TransferEnd.PlatePlace { Device: var device, Place: var place }, Plate: null, Side: TransferSide.Load } && _platePlaces.IsPlaced(device, place))
        {
            // 置き場所が空き、回収の決定も消える（DB では、プレートの行と一緒に消える）。プレートが要るようになった時刻は、空いた今
            var now = timeProvider.GetUtcNow();
            _persistence.DeletePlacedPlate(device, place);
            _persistence.SavePlateNeededSince(device, place, now);
            _platePlaces.Lift(device, place, now);
        }
    }

    /// <summary>
    /// 回収するプレートを、装置で積んでいる途中で中断した（ロックの中で呼ぶ）。プレートがどうなったかわからないので、置き場所はふさがったままにし、
    /// 回収すると決めたことは取り消す（システムからは回収に行かず、装置の指示か人の確認を待つ。基本の原則2）。
    /// </summary>
    private void AbandonPlateRecoveryTransfer(PendingTransfer pending)
    {
        if (pending is { End: TransferEnd.PlatePlace { Device: var device, Place: var place }, Plate: null, Side: TransferSide.Load })
        {
            _persistence.DeletePlateRecovery(device, place);
            _platePlaces.ForgetRecovery(device, place);
        }
    }
}
