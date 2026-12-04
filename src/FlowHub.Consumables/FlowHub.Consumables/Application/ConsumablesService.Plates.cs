using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// プレートに載ったまま置く装置の、プレートの要る置き場所と、ステーションへのプレートの頼み（docs/domain.md「ステーション」「装置のストッカー」）。
/// どの置き場所のプレートを、どのステーションに、いつ頼むかは搬送計画が決め、ここは頼みの記録と、ステーションとのやり取りを受け持つ。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>頼んだプレートの台帳。段階の進み方は台帳が決め、ここは保存、タイマー、通信、イベントを受け持つ。</summary>
    private readonly PlateRequestBook _plateRequests = new();

    /// <summary>装置の置き場所にあるプレート（プレートの種類）。回収するまで、その置き場所はふさがっている。</summary>
    private readonly Dictionary<(DeviceId Device, int Place), PlateTypeId> _placedPlates = [];

    /// <summary>応答を待っているプレートの、応答待ちのタイマー。</summary>
    private readonly Dictionary<PlateRequestId, ITimer> _plateTimers = [];

    /// <summary>置き場所ごとの、プレートが要るようになった時刻（空いた時刻と、設定した時刻の遅いほう）。</summary>
    private readonly Dictionary<(DeviceId Device, int Place), DateTimeOffset> _placeSince = [];

    /// <summary>作れないと応答したステーション（その在庫か空のプレートが増えるまで、頼まない）。</summary>
    private readonly HashSet<StationId> _plateRefused = [];

    /// <summary>作れないことを知らせた置き場所（その置き場所のプレートを頼むまで、もう知らせない）。</summary>
    private readonly HashSet<(DeviceId Device, int Place)> _plateShortageNoticed = [];

    /// <summary>空のプレートが足りないことを、上位システムに知らせたステーションとプレートの種類（空のプレートが増えるまで、もう知らせない）。</summary>
    private readonly HashSet<(StationId Station, PlateTypeId PlateType)> _emptyShortNoticed = [];

    /// <summary>頼んでから、応答もできた知らせもないときに画面で知らせるまでの時間。</summary>
    public TimeSpan PlateAnswerTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// プレートの要る置き場所（設定の個数の合計が1個以上で、頼んでいる途中のプレートがない）。装置の ID と置き場所の番号の順。
    /// </summary>
    public IReadOnlyList<PlateNeed> PlateNeeds() => Locked(() =>
    {
        ForgetInvalidDesignations();
        var needs = new List<PlateNeed>();
        foreach (var (device, setting) in _settings.OrderBy(s => s.Key.Value, StringComparer.Ordinal))
        {
            foreach (var (place, placeSetting) in setting.Places.OrderBy(p => p.Key))
            {
                if (placeSetting.Total == 0 || _placedPlates.ContainsKey((device, place)) || _plateRequests.HasFor(device, place))
                {
                    continue;
                }

                var kind = VarietyKind(placeSetting.Counts.First(c => c.Value > 0).Key);
                var plate = KindSettings(kind).Carriage is PlateCarriage carriage ? carriage.Plate : throw new InvalidOperationException($"{kind.Name} はプレート搬送ではありません。");
                var contents = placeSetting.Counts.Where(c => c.Value > 0).OrderBy(c => c.Key.Value, StringComparer.Ordinal).Select(c => new PlaceCount(c.Key, c.Value)).ToArray();
                var designated = _designations
                    .Where(d => d.Value == device && _consumables[d.Key].Variety is { } variety && placeSetting.Counts.GetValueOrDefault(variety) > 0)
                    .Select(d => d.Key)
                    .OrderBy(id => id.Value, StringComparer.Ordinal)
                    .ToArray();
                needs.Add(new PlateNeed(device, place, kind, plate, contents, designated, placeSetting.Priority, _placeSince.GetValueOrDefault((device, place), timeProvider.GetUtcNow())));
            }
        }

        return needs;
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
            return _stations.Values
                .Where(s => s.Handles(need.Kind) && !_plateRefused.Contains(s.Id) && CanMake(s.Id, need))
                .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
                .Select(s => new PlateStationCandidate(s.Id, OldestArrivalAt(s.Id, need)))
                .ToArray();
        });
    }

    /// <summary>そのプレートが、どのステーションでも作れないわけ。</summary>
    public PlateLack PlateLackOf(PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return Locked(() =>
        {
            var handling = _stations.Values.Where(s => s.Handles(need.Kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray();
            var varieties = need.Contents
                .Select(c => new PlaceCount(c.Variety, c.Count - handling.Sum(station => FreeStock(station, c.Variety).Length - Pending(station, c.Variety))))
                .Where(c => c.Count > 0)
                .ToArray();
            var withoutEmpty = handling.Where(station => FreeEmptyPlates(station, need.PlateType) < 1).ToArray();
            return new PlateLack(varieties, withoutEmpty);
        });
    }

    /// <summary>
    /// どのステーションでも作れないことを知らせる（置き場所ごとに、足りなくなったときに1回）。足りない品種は補充を頼み、
    /// 空のプレートが足りないステーションは上位システムに知らせる。
    /// </summary>
    public async Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(lack);
        var (first, emptyShort) = await LockedAsync(() =>
        {
            var first = _plateShortageNoticed.Add((need.Device, need.Place));
            var emptyShort = lack.StationsWithoutEmptyPlate.Where(station => _emptyShortNoticed.Add((station, need.PlateType))).ToArray();
            return (first, emptyShort);
        }, cancellationToken).ConfigureAwait(false);

        if (!first)
        {
            return;
        }

        foreach (var variety in lack.Varieties)
        {
            await RequestReplenishmentAsync(variety.Variety, variety.Count, cancellationToken).ConfigureAwait(false);
        }

        foreach (var station in emptyShort)
        {
            await upstream.NotifyEmptyPlatesShortAsync(station, need.PlateType, cancellationToken).ConfigureAwait(false);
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
    public async Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationId station, IReadOnlyList<PlateNeed> needs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(needs);
        var orders = await LockedAsync(() =>
        {
            Station(station);
            var now = timeProvider.GetUtcNow();
            var made = new List<PlateOrder>();
            foreach (var need in needs)
            {
                if (!Station(station).Handles(need.Kind) || _plateRefused.Contains(station) || !CanMake(station, need)
                    || _plateRequests.Open(need, station, now) is not PlateRequestChange.Saved { Record: var record } opened)
                {
                    continue;
                }

                Apply(opened);
                _plateShortageNoticed.Remove((need.Device, need.Place));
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
            try
            {
                await stations.RequestPlatesAsync(station, [.. group], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // 頼んだものとして扱う（記録は残したまま。応答がなければ、決まった時間で画面に知らせる）
            }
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
                _plateRefused.Add(refused.Station); // 作れないと応答したステーションには、在庫か空のプレートが増えるまで頼まない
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
                return (false, false, (StationId?)null);
            }

            Apply(change);
            var matches = PlateRequestBook.ContentsMatch(done, made.Select(id => _consumables.TryGetValue(id, out var c) ? c.Variety : null));
            return (true, !matches, (StationId?)done.Station);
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
        _plateRequests.WithDelivery().Where(r => !MatchesSetting(r)).ToArray());

    /// <summary>そのプレートを届ける搬送を頼んだ。</summary>
    public void NotePlateDeliveryRequested(PlateRequestId request, TransportId transport) => Locked(() => Apply(_plateRequests.SetDelivery(request, PlateDelivery.By(transport))));

    /// <summary>そのプレートを届ける搬送が、積む前に取りやめになった（また頼む）。</summary>
    public void NotePlateDeliveryCanceled(PlateRequestId request) => Locked(() => Apply(_plateRequests.SetDelivery(request, PlateDelivery.NotRequested)));

    /// <summary>頼んだプレートを取りやめる（ステーションにも取りやめを頼む）。その置き場所は、また要るところになる。</summary>
    public async Task CancelPlateRequestAsync(PlateRequestId request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var canceled = await LockedAsync(() =>
        {
            var change = _plateRequests.Close(request);
            Apply(change);
            return change is PlateRequestChange.Removed removed ? removed.Record : null;
        }, cancellationToken).ConfigureAwait(false);

        if (canceled is not null)
        {
            await CancelPlatesAsync([canceled], cancellationToken).ConfigureAwait(false);
            await PublishStockChangedAsync($"plate:{request}", cancellationToken).ConfigureAwait(false);
        }
    }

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
    private bool MatchesSetting(PlateRequestRecord request) =>
        _settings.TryGetValue(request.Device, out var setting)
        && setting.Places.TryGetValue(request.Place, out var place)
        && place.Counts.Where(c => c.Value > 0).OrderBy(c => c.Key.Value, StringComparer.Ordinal).Select(c => new PlaceCount(c.Key, c.Value)).SequenceEqual(request.Contents);

    /// <summary>そのステーションで、そのプレートを作れるか（ロックの中で呼ぶ）。</summary>
    private bool CanMake(StationId station, PlateNeed need)
    {
        if (FreeEmptyPlates(station, need.PlateType) < 1)
        {
            return false;
        }

        if (need.Designated.Any(id => _consumables[id].Location != new AtStation(station)))
        {
            return false;
        }

        return need.Contents.All(c =>
        {
            var designated = need.Designated.Count(id => _consumables[id].Variety == c.Variety);
            return FreeStock(station, c.Variety).Length - Pending(station, c.Variety) >= c.Count - designated;
        });
    }

    /// <summary>そのステーションの、届けられる（予約も指名もしていない、プレートに載せていない）その品種の新品。</summary>
    private ConsumableView[] FreeStock(StationId station, VarietyId variety) =>
        [.. _consumables.Values.Where(c => c.Variety == variety && c.Location == new AtStation(station) && IsDeliverable(c)
            && !_deliveries.ContainsKey(c.Id) && !_designations.ContainsKey(c.Id) && !IsOnMadePlate(c.Id))];

    /// <summary>そのステーションに頼んでいて、まだできていないプレートに載せるその品種の数（指名したものを除く）。</summary>
    private int Pending(StationId station, VarietyId variety) =>
        _plateRequests.PendingCount(station, variety, id => _consumables.TryGetValue(id, out var c) ? c.Variety : null);

    /// <summary>そのステーションの空のプレートのうち、頼んでいてまだできていないプレートに使うぶんを除いた枚数。</summary>
    private int FreeEmptyPlates(StationId station, PlateTypeId plateType) =>
        _emptyPlates.GetValueOrDefault((station, plateType)) - _plateRequests.PlatesInMaking(station, plateType);

    /// <summary>できたプレートに載っている消耗品か。</summary>
    private bool IsOnMadePlate(ConsumableId id) => _plateRequests.IsOnMadePlate(id);

    /// <summary>そのステーションにある、載せる品種のうち一番古いものの入庫した順。</summary>
    private long OldestArrivalAt(StationId station, PlateNeed need) =>
        need.Contents.SelectMany(c => FreeStock(station, c.Variety)).Select(c => ArrivalOrder(c.Id)).DefaultIfEmpty(long.MaxValue).Min();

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
    /// 置き場所の設定が変わったところの、まだ届けていない頼みを取りやめ（ロックの中で呼ぶ）、プレートが要るようになった時刻を設定した時刻にする。
    /// </summary>
    /// <returns>ステーションに取りやめを頼む頼み（ロックの外で頼む）。</returns>
    private List<PlateRequestRecord> ApplyPlaceSettingChanges(DeviceId device, DeviceStockerSetting before, DeviceStockerSetting after)
    {
        var now = timeProvider.GetUtcNow();
        var canceled = new List<PlateRequestRecord>();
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
                _placeSince.Remove((device, place));
            }
            else
            {
                _placeSince[(device, place)] = now;
            }

            // 搬送を頼んだものは、搬送計画が、AGV を割り当てる前なら取りやめ、割り当てたあとならそのまま届ける
            foreach (var request in _plateRequests.UndeliveredFor(device, place))
            {
                Apply(_plateRequests.Close(request.Id));
                canceled.Add(request);
            }
        }

        return canceled;
    }

    /// <summary>ステーションに取りやめを頼む（ロックの外で呼ぶ）。</summary>
    private async Task CancelPlatesAsync(IReadOnlyList<PlateRequestRecord> canceled, CancellationToken cancellationToken)
    {
        foreach (var request in canceled)
        {
            await stations.CancelPlateAsync(request.Station, request.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// プレートの搬送の受け渡しの許可を出す（ロックの中で呼ぶ）。ステーションで積むときは、できる前でも許可を出す。
    /// 装置で降ろすときは、置き場所の番号と、その搬送で積んだ消耗品の ID を入れる。
    /// </summary>
    private async Task GrantPlateTransferAsync(TransferPermissionRequested requested, PlateRequestId plate, CancellationToken cancellationToken)
    {
        var request = _plateRequests.Find(plate)
            ?? throw new InvalidOperationException($"プレート {plate} は頼んでいません（取りやめたあとか、届けたあと）。");

        var (device, station) = Endpoints.Parse(requested.Endpoint);
        switch ((requested.Side, device, station))
        {
            case (TransferSide.Load, null, { } from):
                _pending[requested.Transport] = new PendingTransfer(null, from, TransferSide.Load, request.Made, []) { Plate = plate };
                await stations.GrantPlateTransferAsync(from, requested.Transport, TransferSide.Load, plate, cancellationToken).ConfigureAwait(false);
                break;
            case (TransferSide.Unload, { } to, null):
                var cargo = _consumables.Values
                    .Where(c => c.Location == new OnAgv(requested.Transport))
                    .Select(c => c.Id)
                    .OrderBy(id => request.Made.ToList().IndexOf(id) is var i && i >= 0 ? i : int.MaxValue)
                    .ThenBy(id => id.Value, StringComparer.Ordinal)
                    .ToArray();
                _pending[requested.Transport] = new PendingTransfer(to, null, TransferSide.Unload, cargo, []) { Plate = plate, Place = request.Place };
                await devices.GrantPlateTransferAsync(to, requested.Transport, TransferSide.Unload, request.Place, cargo, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"プレートの搬送で、思わない受け渡しです（{requested.Endpoint}、{requested.Side}）。");
        }
    }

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

        _persistence.SavePlacedPlate(request.Device, request.Place, request.PlateType);
        _placedPlates[(request.Device, request.Place)] = request.PlateType;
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
    private bool IsPlaceOccupied(DeviceId device, int place) =>
        _placedPlates.ContainsKey((device, place)) || _plateRequests.HasFor(device, place);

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
}
