using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ステーションの役割。ステーションとのやり取りを、ここに集める（docs/domain/consumables.md「ステーション」）。
/// </summary>
/// <remarks>
/// <para>
/// ステーションの仕様は、まだ決まっていない（docs/open-issues.md の #1・#2）。決まったときに、ここだけを差し替えられるように、
/// ステーションの知らせ（ID の読み取りによる入庫、出庫、廃棄品の排出、空のプレートの枚数、プレートの応答とできた知らせ）、
/// ステーションへの頼み（出庫、出す消耗品の ID、プレート）、ステーションとの受け渡しの許可の中身、
/// ステーションに頼んだプレートの記録（応答待ちのタイマーを含む）を、このクラスに集めている。外へ出す通信のポートは <see cref="IStationGateway"/>。
/// </para>
/// <para>ステーションは ID しか読めないので、品種は前もって登録された ID と品種の対応から決める。</para>
/// <para>状態は <see cref="ConsumablesState"/> にあり、ほかの役割と同じロックの下で読み書きする。</para>
/// </remarks>
internal sealed class StationDesk(ConsumablesState state, ConsumablesOutbound outbound, IStationGateway stations, ITransferDesk transfers)
{
    /// <summary>
    /// ステーションとの受け渡しの許可を決めて、出す許可をためる（ロックの中で呼ぶ。通信は、ロックを外してから送る）。
    /// プレートの受け渡しなら、許可の中身はプレートの番号。消耗品なら、その ID。
    /// </summary>
    /// <param name="expected">その受け渡しで出し入れするはずの消耗品。</param>
    /// <param name="plate">プレートを届ける・返す搬送なら、頼んだプレート。</param>
    public void GrantTransfer(
        TransferPermissionRequested requested, StationSerialNumber station, TransferSide side, IReadOnlyList<ConsumableId> expected, PlateRequestId? plate, List<OutboundCall> outbox)
    {
        state.Pending[requested.Transport] = new PendingTransfer(new TransferEnd.Station(station), side, expected) { Plate = plate };
        TransferContents contents = plate is null ? new StationTransferContents(expected) : new StationPlateTransferContents(plate);
        outbox.Add(new OutboundCall(new StationPartner(station), ExternalCall.TransferPermission, ct => transfers.GrantAsync(ConsumablesTransports.Requester, TransferPartner.Station(station), requested.Transport, side, contents, ct)));
    }

    /// <summary>
    /// ステーションが、入ってきた消耗品の ID を読み取った。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>前もって品種の対応が登録されていれば、その品種の新品として入庫する。その品種の、補充を頼んでまだ入庫されていない数を減らす。</item>
    /// <item>未登録で対応もなければ、品種のわからない要確認の消耗品として登録する。</item>
    /// <item>廃棄したはずの ID なら、廃棄したときの品種と新品・中古品のまま、要確認にする。</item>
    /// <item>記録上所在不明なら、所在を確定させて要確認にする。</item>
    /// <item>記録上ほかの場所にあれば、通知を正としてステーションに置き、予約を解いて食い違いとして返す。</item>
    /// </list>
    /// </remarks>
    public async Task<NotificationReport> ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await state.LockedAsync(() =>
        {
            state.Station(station);
            var location = new AtStation(station);
            if (!state.Ledger.TryFind(id, out var consumable))
            {
                RegisterArrival(id, location);
                return new NotificationReport([]);
            }

            if (consumable.Location == location)
            {
                return new NotificationReport([]); // 同じ読み取りがもう一度届いた
            }

            var lost = consumable.Location is UnknownLocation;
            var check = consumable.NeedsCheck ? consumable.Check
                : lost ? NeedsCheckReason.FoundAfterLost
                : state.Unhandled(station, consumable.Kind) ? NeedsCheckReason.UnhandledKind
                : NeedsCheckReason.NotNeeded;
            state.Put(consumable with { Location = location, Check = check });
            state.NoteArrival(id, location);
            state.NoteStockArrived(station); // 在庫が増えたので、また頼める
            state.Ledger.ReleaseAll(id);
            return new NotificationReport(lost ? [] : [id]);
        }, cancellationToken).ConfigureAwait(false);

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        await outbound.PublishMismatchAsync(station, StationReportKind.Read, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 人がステーションで確かめて、要確認の消耗品の品種と、新品か中古品かを直した。要確認を外す。
    /// 未登録の ID として入庫した消耗品を新品と直したときは、品種の対応なしに届いた補充とみなし、入庫に数える。
    /// </summary>
    /// <returns>直したか。ステーションにある要確認の消耗品でなければ（ほかの人が直した、出庫したなど）、何も変えずに断る。</returns>
    public async Task<CorrectionResult> CorrectAtStationAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);
        var station = await state.LockedAsync(() =>
        {
            var kind = state.VarietyKind(variety);
            if (!state.Ledger.TryFind(id, out var consumable) || consumable.Location is not AtStation at || !consumable.NeedsCheck)
            {
                return (StationSerialNumber?)null;
            }

            state.Ledger.Put(consumable with
            {
                Variety = variety,
                Kind = kind,
                Condition = condition,
                Check = NeedsCheckReason.NotNeeded,
            });
            state.Record(id, [new CorrectedAtStation(by, variety, condition), .. HistoryChanges.CheckChanges(consumable.Check, NeedsCheckReason.NotNeeded)]);
            if (state.Replenishment.ForgetArrivedUnregistered(id) && condition == ConsumableCondition.New)
            {
                state.Replenishment.NoteReplenished(variety);
            }

            state.NoteStockArrived(at.Station); // 届けられる在庫が増えたので、また頼める
            return at.Station;
        }, cancellationToken).ConfigureAwait(false);

        if (station is null)
        {
            return CorrectionResult.NotNeedingCheck;
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        return CorrectionResult.Corrected;
    }

    /// <summary>
    /// ステーションに、消耗品の出庫を頼む（上位システムの指示）。出るまで、届ける候補にしない。
    /// 届ける予約が付いているかどうかは、搬送の要求を持つ搬送計画が確かめてから呼ぶ。
    /// </summary>
    /// <returns>
    /// 頼んだか。ステーションにない消耗品（登録されていないものも）なら、頼まずに断る。
    /// もう出庫を頼んで、まだ出ていなければ、ステーションへは2回頼まずに断る（基本の原則3）。
    /// </returns>
    public Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        ConsumablesOutbound.SendingAsync(outbox => RequestShipmentAsync(id, by, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestShipmentAsync(ConsumableId, OperatorName, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(outbox);
        // 「出庫を頼んだ」と記録してから、ロックを外して頼む（通信に失敗しても、頼んだものとして扱う）
        var (result, station) = await state.LockedAsync(() =>
        {
            if (!state.Ledger.TryFind(id, out var consumable) || consumable.Location is not AtStation at)
            {
                return (ShipmentResult.NotAtStation, (StationSerialNumber?)null);
            }

            if (state.Ledger.IsShipping(id))
            {
                return (ShipmentResult.AlreadyRequested, null);
            }

            state.Ledger.RequestShipping(id, state.Time.GetUtcNow());
            state.Record(id, [new ShipmentRequested(by)]);
            return (ShipmentResult.Requested, at.Station);
        }, cancellationToken).ConfigureAwait(false);
        if (station is null)
        {
            return result;
        }

        outbound.Defer(outbox, new OutboundCall(new StationPartner(station), ExternalCall.Shipment, ct => stations.RequestShipmentAsync(station, id, ct)), CorrelationIds.Of("station", station));
        return result;
    }

    /// <summary>
    /// 画面から、出庫の頼みを取り消す（頼みが失われたとき。docs/domain/consumables.md「消耗品の在庫管理」）。また届けられるものになる。
    /// ステーションへは知らせない（取り消しの口がない）。取り消したあとに「出た」が届いたら、ふつうの出庫として扱う。
    /// </summary>
    /// <returns>取り消したか。出庫を頼んでいなければ（もう出た、記録にないものも）、何も変えずに断る。</returns>
    public async Task<ShipmentCancelResult> CancelShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(by);
        var canceled = await state.LockedAsync(() =>
        {
            if (!state.Ledger.CancelShipping(id))
            {
                return false;
            }

            state.Record(id, [new ShipmentCanceled(by)]);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!canceled)
        {
            return ShipmentCancelResult.NotRequested;
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("consumable", id), cancellationToken).ConfigureAwait(false);
        return ShipmentCancelResult.Canceled;
    }

    /// <summary>
    /// ステーションから消耗品が出た（人が任意に出したか、頼んだ出庫）。記録から消し、付いていた予約を解く。
    /// 記録上そのステーションになかったり、未登録だったりしたら、食い違いとして返す。
    /// </summary>
    public async Task<NotificationReport> ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await state.LockedAsync(() =>
        {
            state.Station(station);
            if (state.Drop(id) is not { } consumable)
            {
                return new NotificationReport([id]);
            }

            state.Ledger.ReleaseAll(id);
            state.Ledger.ForgetArrival(id);
            state.Replenishment.ForgetArrivedUnregistered(id);
            return new NotificationReport(consumable.Location == new AtStation(station) ? [] : [id]);
        }, cancellationToken).ConfigureAwait(false);

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        await outbound.PublishMismatchAsync(station, StationReportKind.Shipped, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// ステーションが、消耗品を廃棄品として排出した。在庫の記録から外して「廃棄した」記録を残し、付いていた予約を解く。
    /// 記録上そのステーションになかったり、未登録だったりしたら、食い違いとして返す。もう廃棄した ID なら、同じ知らせが重なったものとして何もしない。
    /// </summary>
    public async Task<NotificationReport> ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await state.LockedAsync(() =>
        {
            state.Station(station);
            if (state.Drop(id, new DiscardedFrom(station)) is not { } consumable)
            {
                return new NotificationReport(state.Discarded.TryFindDiscarded(id, out _) ? [] : [id]);
            }

            state.Ledger.ReleaseAll(id);
            state.Ledger.ForgetArrival(id);
            state.Replenishment.ForgetArrivedUnregistered(id);
            var discarded = new DiscardedConsumable(
                id, consumable.VarietyOrUnknown, consumable.Kind is { } kind ? StoredKind.Of(kind) : StoredKind.Unknown, consumable.Condition, station, state.Time.GetUtcNow());
            state.Save(_ => state.Discarded.SaveDiscarded(discarded));
            return new NotificationReport(consumable.Location == new AtStation(station) ? [] : [id]);
        }, cancellationToken).ConfigureAwait(false);

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        await outbound.PublishMismatchAsync(station, StationReportKind.Discarded, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 未登録の ID を入庫する。品種の対応があればその品種の新品、なければ品種のわからない要確認の消耗品にする。
    /// 廃棄したはずの ID なら、どちらでも要確認にし、対応がなければ、廃棄したときの品種と新品・中古品のままにする（補充の入庫には数えない）。
    /// </summary>
    private void RegisterArrival(ConsumableId id, AtStation location)
    {
        state.NoteStockArrived(location.Station); // 在庫が増えたので、また頼める
        var returned = state.Discarded.TryFindDiscarded(id, out var discarded);
        if (state.Replenishment.TakeExpected(id, out var variety))
        {
            state.Save(p => p.RemoveExpectedArrival(id));
            var kind = state.VarietyKind(variety);
            var check = returned ? NeedsCheckReason.ReturnedAfterDiscard
                : state.Unhandled(location.Station, kind) ? NeedsCheckReason.UnhandledKind
                : NeedsCheckReason.NotNeeded;
            state.Put(new ConsumableItem(id, variety, kind, ConsumableCondition.New, location, check));
        }
        else if (discarded is not null)
        {
            // 廃棄したあとで品種を消していれば、品種はわからないものとする（消した品種を、記録で指さない）
            var known = discarded.Variety is KnownVariety { Variety: var before } && state.Catalog.Varieties.ContainsKey(before) ? before : null;
            state.Put(new ConsumableItem(id, known, known is null ? null : state.VarietyKind(known), discarded.Condition, location, NeedsCheckReason.ReturnedAfterDiscard));
            state.NoteArrival(id, location);
            return; // 頼んだ補充ではないので、入庫には数えない
        }
        else
        {
            state.Put(new ConsumableItem(id, null, null, ConsumableCondition.New, location, NeedsCheckReason.UnregisteredId));
        }

        state.NoteArrival(id, location);
        if (state.Ledger[id].Variety is { } arrived)
        {
            state.Replenishment.NoteReplenished(arrived);
        }
        else
        {
            state.Replenishment.NoteArrivedUnregistered(id);
        }
    }

    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間。過ぎたら、その回は届けない（設定。既定は 30秒）。</summary>
    public TimeSpan PickTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// ステーションに、1往復ぶんの出す消耗品を頼み（ロックを持たずに）、返った ID を品種ごとに確かめる。
    /// 頼むときは、そのステーションにある、もうほかの往復に予約した（まだ積んでいない）ID を「除いてほしい ID」として添える（2026-12-05 に決定）。
    /// 決まった時間のうちに返ってこなければ、すべての品種をこの回は届けない。返った ID が記録上届けられないもの
    /// （そのステーションにない、要確認、予約済み、出庫を頼んだ、ほかの装置に指名した、できたプレートに載せた、品種が違う、数が合わない）なら、
    /// その品種はこの回は届けない。どちらも知らせる（ログは毎回、画面はステーションと品種ごとにうまくいくまで1回）。
    /// 予約は付けない（付けるのは <see cref="ReservePickedAsync"/>）。使わなかった ID は、ステーションに知らせない。
    /// </summary>
    /// <param name="device">届ける先の装置（その装置へ指名したものは、届けられる）。</param>
    public async Task<StationPickResult> PickAtStationAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);

        var excluded = state.Locked(() =>
        {
            state.Station(station);
            return (IReadOnlyList<ConsumableId>)[.. state.Ledger.Items
                .Where(c => c.Location == new AtStation(station) && state.Ledger.IsReservedForDelivery(c.Id))
                .Select(c => c.Id)
                .OrderBy(id => id.Value, StringComparer.Ordinal)];
        });
        var returned = await AskPickAsync(station, order with { Excluded = excluded }, cancellationToken).ConfigureAwait(false);
        var (result, firstTime) = state.Locked(() => CheckPick(station, device, order, returned, reserve: false));
        await PublishPickFailedAsync(station, result, returned, firstTime, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// ステーションが返した ID を、もう一度確かめて、届けられる品種のものに届ける予約を付ける（確かめるのと予約は、まとめて1回のロックの中で）。
    /// 返ったあとに、ほかの往復が予約を付けたなどで届けられなくなった品種は、この回は届けず、知らせる。
    /// </summary>
    /// <param name="picked">ステーションが返して、確かめた ID。</param>
    public async Task<StationPickResult> ReservePickedAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId> picked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(picked);

        var (result, firstTime) = state.Locked(() =>
        {
            // もう届けないと決めた品種（返ってこなかった、届けられなかった）は、確かめ直さない
            var asked = order with { Counts = [.. order.Counts.Where(c => picked.Any(id => state.Ledger.TryFind(id, out var item) && item.Variety == c.Variety))] };
            return CheckPick(station, device, asked, picked, reserve: true);
        });
        await PublishPickFailedAsync(station, result, picked, firstTime, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 返った ID を品種ごとに確かめる（ロックの中で呼ぶ）。届けられる品種は、また知らせられるようにし、reserve なら届ける予約を付ける。
    /// </summary>
    /// <param name="returned">返った ID（返ってこなければ null）。</param>
    /// <returns>確かめた結果と、届けない品種を画面で知らせるか（そのステーションと品種で、うまくいってから初めてか）。</returns>
    private (StationPickResult Result, bool FirstTime) CheckPick(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId>? returned, bool reserve)
    {
        state.Station(station);
        state.Layout(device);
        var picked = new List<ConsumableId>();
        var refused = new List<VarietyId>();
        foreach (var count in order.Counts)
        {
            var ids = returned is null
                ? []
                : returned.Distinct().Where(id => state.Ledger.TryFind(id, out var item) && item.Variety == count.Variety).ToArray();
            if (returned is not null && ids.Length == count.Count && ids.All(id => CanPick(id, station, device)))
            {
                picked.AddRange(ids);
                state.PickNoticed.RemoveWhere(n => n.Station == station && n.Variety == count.Variety); // うまくいったので、また知らせられる
                state.PickRetry.Succeeded(station, count.Variety); // 判断し直さなくてよい。また返さなかったら、1回判断し直す
            }
            else
            {
                refused.Add(count.Variety);
            }
        }

        if (reserve)
        {
            foreach (var id in picked)
            {
                state.Ledger.ReserveForDelivery(id, device);
            }
        }

        // 届けない品種は、決めた時間のあとに1回だけ判断し直す（docs/domain/system.md「外部とのやり取りと、再起動の決まり」）
        state.PickRetry.Refused(station, refused);

        var problem = returned is null ? StationPickProblem.NoAnswer : StationPickProblem.Undeliverable;
        var first = refused.Select(v => state.PickNoticed.Add((station, v, problem))).ToArray().Any(added => added);
        return (new StationPickResult(picked, refused), first);
    }

    /// <summary>届けない品種があれば知らせる（ロックの外で）。</summary>
    private async Task PublishPickFailedAsync(StationSerialNumber station, StationPickResult result, IReadOnlyList<ConsumableId>? returned, bool firstTime, CancellationToken cancellationToken)
    {
        if (result.Refused.Count == 0)
        {
            return;
        }

        await outbound.PublishAsync(
            new StationPickFailed(
                EventMetadata.CreateRoot(CorrelationIds.Of("station", station), state.Time),
                station,
                result.Refused,
                returned is null ? StationPickProblem.NoAnswer : StationPickProblem.Undeliverable,
                returned ?? [],
                firstTime),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ステーションに頼む（ロックの外で）。決まった時間で切る。返ってこなければ（つながらない、時間切れ）null。</summary>
    private async Task<IReadOnlyList<ConsumableId>?> AskPickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(PickTimeout, state.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await stations.PickAsync(station, order, linked.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 返ってこなかったものとして扱う（この回は届けない。知らせるのは呼び出し元）
            return null;
        }
    }

    /// <summary>そのステーションから、その装置へ届けられる消耗品か（ロックの中で呼ぶ）。</summary>
    private bool CanPick(ConsumableId id, StationSerialNumber station, DeviceSerialNumber device) =>
        state.Ledger.TryFind(id, out var item)
        && item.Location == new AtStation(station)
        && state.Ledger.IsDeliverable(item)
        && !state.Ledger.IsReservedForDelivery(id)
        && (!state.Ledger.IsDesignated(id) || state.Ledger.DesignatedTo(device).Any(d => d.Id == id))
        && !state.IsOnMadePlate(id);

    /// <summary>ステーションでプレートを作れるかの判断（台帳を読むだけ）。</summary>
    private PlateMaking PlateMaking => new(state.Ledger, state.PlateRequests, state.StationPlates);

    /// <summary>応答を待っているプレートの、応答待ちのタイマー。</summary>
    private readonly Dictionary<PlateRequestId, ITimer> _plateTimers = [];

    /// <summary>頼んでから、応答もできた知らせもないときに画面で知らせるまでの時間。</summary>
    public TimeSpan PlateAnswerTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// そのプレートを作れるステーション（その種類を扱い、作れないと応答しておらず、載せる品種と個数と、空のプレートがそろう）。ID の順。
    /// 頼んでいる途中のプレートのぶんの在庫と空のプレートは、取ってあるものとして数えない。指名したものがあれば、それがあるステーションだけ。
    /// </summary>
    public IReadOnlyList<PlateStationCandidate> PlateStationCandidates(PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return state.Locked(() =>
        {
            state.ForgetInvalidDesignations();
            var making = PlateMaking;
            return state.Catalog.Stations.Values
                .Where(s => s.Handles(need.Kind) && !state.StationPlates.IsRefused(s.Id) && making.CanMake(s.Id, need))
                .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
                .Select(s => new PlateStationCandidate(s.Id, making.OldestArrivalAt(s.Id, need)))
                .ToArray();
        });
    }

    /// <summary>そのプレートが、どのステーションでも作れないわけ。</summary>
    public PlateLack PlateLackOf(PlateNeed need)
    {
        ArgumentNullException.ThrowIfNull(need);
        return state.Locked(() =>
        {
            var handling = state.Catalog.StationsHandling(need.Kind);
            return PlateMaking.LackOf(need, handling);
        });
    }

    /// <summary>
    /// ステーションにプレートを頼む（同じ装置のぶんをまとめて）。頼んでから作れなくなったもの（ほかの頼みで在庫を取った、など）は頼まない。
    /// 頼む通信が失敗しても、届いたかわからないので、頼んだものとして扱う（応答がなければ、決まった時間で画面に知らせる）。
    /// </summary>
    /// <returns>頼んだプレートの番号。</returns>
    public Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, CancellationToken cancellationToken) =>
        ConsumablesOutbound.SendingAsync(outbox => RequestPlatesAsync(station, needs, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestPlatesAsync(StationSerialNumber, IReadOnlyList{PlateNeed}, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task<IReadOnlyList<PlateRequestId>> RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateNeed> needs, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(outbox);
        var orders = await state.LockedAsync(() =>
        {
            state.Station(station);
            var now = state.Time.GetUtcNow();
            var made = new List<PlateOrder>();
            foreach (var need in needs)
            {
                if (!state.Station(station).Handles(need.Kind) || state.StationPlates.IsRefused(station) || !PlateMaking.CanMake(station, need)
                    || state.PlateRequests.Open(need, station, now) is not PlateRequestChange.Saved { Record: var record } opened)
                {
                    continue;
                }

                Apply(opened);
                state.PlatePlaces.NoteRequested(need.Device, need.Place);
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
            outbound.Defer(outbox, new OutboundCall(new StationPartner(station), ExternalCall.PlateRequest, ct => stations.RequestPlatesAsync(station, batch, ct)), CorrelationIds.Of("station", station));
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        return [.. orders.Select(o => o.Id)];
    }

    /// <summary>
    /// ステーションが、頼んだプレートを作れるかを応答した。作れないなら頼みを消し、そのステーションには、在庫か空のプレートが増えるまで頼まない。
    /// 知らない番号や、もう応答した頼みへの応答は、何もしない（同じ知らせが2回届いたときや、取りやめたあと）。
    /// </summary>
    public async Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var changed = await state.LockedAsync(() =>
        {
            var change = state.PlateRequests.Answer(request, answer);
            Apply(change);
            if (change is PlateRequestChange.Removed { Record: var refused })
            {
                // 作れないと応答したステーションには、在庫か空のプレートが増えるまで頼まない
                if (state.StationPlates.NoteRefused(refused.Station))
                {
                    state.Save(p => p.SaveRefusedStation(refused.Station));
                }
            }

            return change is not PlateRequestChange.Unchanged;
        }, cancellationToken).ConfigureAwait(false);

        if (changed)
        {
            await outbound.PublishStockChangedAsync(CorrelationIds.Of("plate", request), cancellationToken).ConfigureAwait(false);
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
        var (changed, mismatch, station) = await state.LockedAsync(() =>
        {
            if (state.PlateRequests.Made(request, made) is not PlateRequestChange.Saved { Record: var done } change)
            {
                return (false, false, (StationSerialNumber?)null);
            }

            Apply(change);
            var matches = PlateRequestBook.ContentsMatch(done, made.Select(id => state.Ledger.TryFind(id, out var c) ? c.Variety : null));
            return (true, !matches, (StationSerialNumber?)done.Station);
        }, cancellationToken).ConfigureAwait(false);

        if (!changed)
        {
            return;
        }

        if (mismatch)
        {
            await outbound.PublishAsync(new PlateContentsMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("plate", request), state.Time), request, station!, made), cancellationToken).ConfigureAwait(false);
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("plate", request), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 台帳が決めた変わり方の後始末（ロックの中で呼ぶ）。保存してから台帳に反映し、応答を待たなくなった頼みのタイマーを止める。
    /// 頼みの変わり方は、すべてここを通す。
    /// </summary>
    public void Apply(PlateRequestChange change)
    {
        switch (change)
        {
            case PlateRequestChange.Unchanged:
                return;
            case PlateRequestChange.Saved { Record: var record }:
                state.Save(p => p.SavePlateRequest(record));
                state.PlateRequests.Commit(change);
                if (record.Stage != PlateRequestStage.Requested)
                {
                    StopAnswerTimer(record.Id);
                }

                return;
            case PlateRequestChange.Removed { Record: var record }:
                state.Save(p => p.DeletePlateRequest(record.Id));
                state.PlateRequests.Commit(change);
                StopAnswerTimer(record.Id);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "知らない変わり方です。");
        }
    }

    /// <summary>応答待ちのタイマーを始める。頼んだ時刻から数え、もう過ぎていればすぐ知らせる。</summary>
    private void StartAnswerTimer(PlateRequestRecord record)
    {
        var due = record.RequestedAt + PlateAnswerTimeout - state.Time.GetUtcNow();
        _plateTimers[record.Id] = state.Timers.Start($"プレートの応答待ちの確かめ（plate:{record.Id}）", due, () => OnPlateUnansweredAsync(record.Id));
    }

    private void StopAnswerTimer(PlateRequestId request)
    {
        if (_plateTimers.Remove(request, out var timer))
        {
            timer.Dispose();
        }
    }

    /// <summary>応答もできた知らせもないまま、決まった時間がたった。まだ応答を待っていれば、1回だけ画面で知らせる。</summary>
    /// <returns>知らせたか（後始末が要るか）。</returns>
    private async Task<bool> OnPlateUnansweredAsync(PlateRequestId request)
    {
        var record = await state.LockedAsync(() =>
        {
            StopAnswerTimer(request);
            var change = state.PlateRequests.NoteUnanswered(request);
            Apply(change);
            return change is PlateRequestChange.Saved saved ? saved.Record : null;
        }, CancellationToken.None).ConfigureAwait(false);

        if (record is null)
        {
            return false;
        }

        await outbound.PublishAsync(
            new PlateRequestUnanswered(EventMetadata.CreateRoot(CorrelationIds.Of("plate", request), state.Time), request, record.Station, record.Device, record.Place),
            CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    /// <summary>起動したときに、頼んだプレートを戻す（応答待ちのタイマーは、頼んだ時刻から数え続ける）。</summary>
    public void LoadPlateRequests(IReadOnlyList<PlateRequestRecord> requests)
    {
        foreach (var request in requests)
        {
            state.Station(request.Station);
            state.PlateRequests.Restore(request);
            if (request.Stage == PlateRequestStage.Requested && !request.UnansweredNoticed)
            {
                StartAnswerTimer(request);
            }
        }
    }

    /// <summary>ステーションの、そのプレートの種類の空のプレートの枚数（知らせがなければ 0）。</summary>
    public int EmptyPlates(StationSerialNumber station, PlateTypeId plateType) => state.Locked(() => state.StationPlates.Empty(station, plateType));

    /// <summary>
    /// ステーションが、空のプレートの枚数を知らせてきた（人が足したり抜いたりしたときも）。知らせを正とする。
    /// 知らせには、ステーションが番号を付ける。ステーションごとに最後に受け入れた番号以下の知らせは、古い（または重なった）ものとして捨てる。
    /// 振り直しの印は、いつでも受け入れる。
    /// </summary>
    /// <returns>受け入れたか。古い知らせなら、何も変えずに捨てたことを返す（ログに残すのは呼び出す側）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">枚数が負のとき。</exception>
    /// <exception cref="InvalidOperationException">ステーションかプレートの種類が登録されていないとき。</exception>
    public async Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(
        StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plateType);
        ArgumentNullException.ThrowIfNull(number);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var result = await state.LockedAsync(() =>
        {
            state.Station(station);
            if (!state.Catalog.PlateTypes.ContainsKey(plateType))
            {
                throw new InvalidOperationException($"プレートの種類 {plateType} は登録されていません。");
            }

            if (state.StationPlates.IsStale(station, number))
            {
                return EmptyPlatesReportResult.Stale;
            }

            state.Save(p => p.SaveEmptyPlates(station, plateType, count, number));
            if (state.StationPlates.ReportEmpty(station, plateType, count, number)) // 増えたら、また頼める
            {
                state.Save(p => p.DeleteRefusedStation(station));
            }

            return EmptyPlatesReportResult.Accepted;
        }, cancellationToken).ConfigureAwait(false);

        if (result == EmptyPlatesReportResult.Accepted)
        {
            await outbound.PublishStockChangedAsync(CorrelationIds.Of("station", station), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }
}
