using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// プレートに載ったまま置く装置の、プレートの要る置き場所、届け先、回収（docs/domain/consumables.md「プレート」「装置のストッカー」）。
/// どの置き場所のプレートを、どのステーションに、いつ頼むかは搬送計画が決め、ここは置き場所の記録と、プレートの受け渡しを受け持つ。
/// </summary>
/// <remarks>
/// ステーションへのプレートの頼みと、その記録の変わり方（<see cref="StationDesk.Apply"/>）、ステーションとの受け渡しの許可は、<see cref="StationDesk"/> を通す。
/// </remarks>
internal sealed class PlateLogistics(ConsumablesState state, ConsumablesOutbound outbound, StationDesk stationDesk, PlanningDesk planning, ITransferDesk transfers, IUpstreamGateway upstream)
{
    /// <summary>
    /// プレートの要る置き場所（設定の個数の合計が1個以上で、頼んでいる途中のプレートがない）。装置の ID と置き場所の番号の順。
    /// </summary>
    public IReadOnlyList<PlateNeed> PlateNeeds() => state.Locked(() =>
    {
        state.ForgetInvalidDesignations();
        return PlateNeedFinder.Find(state.Catalog, state.Ledger, state.PlateRequests, state.PlatePlaces, state.Time.GetUtcNow());
    });

    /// <summary>
    /// どのステーションでも作れないことを知らせる（置き場所ごとに、足りなくなったときに1回）。足りない品種は補充を頼み、
    /// 空のプレートが足りないステーションは上位システムに知らせる。
    /// </summary>
    public Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, CancellationToken cancellationToken) =>
        ConsumablesOutbound.SendingAsync(outbox => NotifyPlateShortageAsync(need, lack, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="NotifyPlateShortageAsync(PlateNeed, PlateLack, CancellationToken)"/>
    /// <param name="outbox">頼む・知らせる通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task NotifyPlateShortageAsync(PlateNeed need, PlateLack lack, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(lack);
        ArgumentNullException.ThrowIfNull(outbox);
        var (first, emptyShort) = await state.LockedAsync(() =>
        {
            var first = state.PlatePlaces.NoteShortage(need.Device, need.Place);
            var emptyShort = lack.StationsWithoutEmptyPlate.Where(station => state.StationPlates.NoteShort(station, need.PlateType)).ToArray();
            return (first, emptyShort);
        }, cancellationToken).ConfigureAwait(false);

        if (!first)
        {
            return;
        }

        foreach (var variety in lack.Varieties)
        {
            await planning.RequestReplenishmentAsync(variety.Variety, variety.Count, outbox, cancellationToken).ConfigureAwait(false);
        }

        foreach (var station in emptyShort)
        {
            outbound.Defer(
                outbox,
                new OutboundCall(ExternalPartner.Upstream, ExternalCall.EmptyPlateShortage, ct => upstream.NotifyEmptyPlatesShortAsync(station, need.PlateType, ct)),
                $"plate:{need.Device}:{need.Place}");
        }

        await outbound.PublishAsync(
            new PlateShortageNoticed(EventMetadata.Start($"plate:{need.Device}:{need.Place}", state.Time), need.Device, need.Place, lack),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>装置の置き場所にあるプレートの種類。プレートがなければ false。</summary>
    public bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateTypeId? plateType)
    {
        plateType = state.Locked(() => state.PlatePlaces.PlacedType(device, place));
        return plateType is not null;
    }

    /// <summary>頼んだプレート（取りやめたか届けたあとなら null）。</summary>
    public PlateRequestRecord? PlateRequest(PlateRequestId request) => state.Locked(() => state.PlateRequests.Find(request));

    public bool TryGetPlateRequest(PlateRequestId request, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestRecord? record)
    {
        record = PlateRequest(request);
        return record is not null;
    }

    /// <summary>作れると応答があったか、できたプレートのうち、まだ搬送を頼んでいないもの（番号の順）。</summary>
    public IReadOnlyList<PlateRequestRecord> PlatesToDeliver() => state.Locked(state.PlateRequests.ToDeliver);

    /// <summary>搬送を頼んだのに、置き場所の設定が頼んだ中身と変わったもの（番号の順）。AGV を割り当てる前なら、取りやめて頼み直す。</summary>
    public IReadOnlyList<PlateRequestRecord> StalePlateDeliveries() => state.Locked(() =>
        state.PlateRequests.WithDelivery().Where(r => !state.MatchesSetting(r) && !IsPlateLoaded(r)).ToArray());

    /// <summary>その頼みのプレートを、AGV が積んでいるか（積んだあとは、搬送を取りやめ直さない。止まったら、届け先を探すか返す）。</summary>
    private bool IsPlateLoaded(PlateRequestRecord request) =>
        request.Delivery is PlateDeliveryRequested { Transport: var transport } && state.Ledger.Carried(transport).Count > 0;

    public bool TryGetPlateLoadedBy(TransportId loadedBy, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestRecord? record)
    {
        record = state.Locked(() => state.PlateRequests.DeliveredBy(loadedBy) is { } found && IsPlateLoaded(found) ? found : null);
        return record is not null;
    }

    /// <summary>積んだまま止まっているプレートの、届け先にできる置き場所（docs/domain/dispatching.md「搬送の流れ」）。</summary>
    public IReadOnlyList<PlateDestination> PlateDestinationsFor(PlateRequestId request) => state.Locked(() =>
        state.PlateRequests.Find(request) is { } record
            ? PlateNeedFinder.DestinationsFor(state.Catalog, state.PlateRequests, state.PlatePlaces, record, LoadedVarieties(record), state.Time.GetUtcNow())
            : []);

    /// <summary>プレートに載っている（載せる）品種。できたあとは現物、できる前は頼んだ中身。品種のわからない現物は null。</summary>
    private IEnumerable<VarietyId?> LoadedVarieties(PlateRequestRecord record) =>
        record.Stage == PlateRequestStage.Made
            ? record.Made.Select(id => state.Ledger.Find(id)?.Variety)
            : record.Contents.SelectMany(c => Enumerable.Repeat<VarietyId?>(c.Variety, c.Count));

    /// <summary>積んだまま止まっているプレートの届け先を、その置き場所に変える。</summary>
    public void RedirectPlate(PlateRequestId request, DeviceSerialNumber device, int place) => state.Locked(() =>
    {
        if (!state.Layout(device).HasPlace(place))
        {
            throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
        }

        if (state.PlatePlaces.IsPlaced(device, place))
        {
            throw new InvalidOperationException($"装置 {device} の置き場所 {place} には、プレートが置いてあります。");
        }

        if (state.PlatePlaces.NeedsCheck(device, place))
        {
            throw new InvalidOperationException($"装置 {device} の置き場所 {place} は、確かめてくださいの状態です。");
        }

        var priority = state.Catalog.Settings.TryGetValue(device, out var setting) && setting.Places.TryGetValue(place, out var placeSetting)
            ? placeSetting.Priority
            : DevicePriority.Unranked;
        stationDesk.Apply(state.PlateRequests.Redirect(request, device, place, priority, state.PlatePlaces.NeededSince(device, place, state.Time.GetUtcNow())));
    });

    /// <summary>そのプレートを届ける搬送を頼んだ。</summary>
    public void NotePlateDeliveryRequested(PlateRequestId request, TransportId transport) => state.Locked(() =>
    {
        stationDesk.Apply(state.PlateRequests.SetDelivery(request, PlateDelivery.By(transport)));
        if (state.PlateRequests.Find(request) is { } record)
        {
            state.PlatePlaces.ClearWaiting(record.Device, record.Place); // 搬送を頼めたので、もう待っていない
        }
    });

    /// <summary>そのプレートを届ける搬送が、積む前に取りやめになった（また頼む）。</summary>
    public void NotePlateDeliveryCanceled(PlateRequestId request) => state.Locked(() => stationDesk.Apply(state.PlateRequests.SetDelivery(request, PlateDelivery.NotRequested)));

    /// <summary>頼んだ中身が、今の置き場所の設定のとおりか（頼みがなければ false）。</summary>
    public bool PlateMatchesSetting(PlateRequestId request) =>
        state.Locked(() => state.PlateRequests.Find(request) is { } record && state.MatchesSetting(record) && !state.PlatePlaces.IsPlaced(record.Device, record.Place));

    /// <summary>搬送を頼んだプレートのうち、届け先の置き場所に、もうプレートがあるもの（docs/domain/consumables.md「プレート」）。</summary>
    public IReadOnlyList<PlateRequestRecord> BlockedPlateDeliveries() => state.Locked(() =>
        state.PlateRequests.WithDelivery().Where(r => state.PlatePlaces.IsPlaced(r.Device, r.Place)).ToArray());

    /// <summary>
    /// できたプレートを、ステーションに置いたまま頼みを終える（docs/domain/consumables.md「ステーション」。設定が変わって、届け先がなくなったとき）。
    /// ステーションへの頼みは取り消さない（外へ出した依頼は変えない）。まだできていない頼みや、搬送を頼んだ頼みは、終えない。
    /// </summary>
    public void ReleaseMadePlate(PlateRequestId request) => state.Locked(() =>
    {
        if (state.PlateRequests.Find(request) is { Stage: PlateRequestStage.Made, Delivery: PlateDeliveryNotRequested } record)
        {
            state.PlatePlaces.ClearWaiting(record.Device, record.Place);
            stationDesk.Apply(state.PlateRequests.Close(request));
        }
    });

    /// <summary>
    /// 置き場所の設定が変わったところの、プレートが要るようになった時刻を、設定した時刻にする（ロックの中で呼ぶ）。
    /// ステーションに頼んだプレートは、取り消さない（外へ出した依頼は変えない。できたあと、搬送計画が届け先を決め直す）。
    /// </summary>
    public void ApplyPlaceSettingChanges(DeviceSerialNumber device, DeviceStockerSetting before, DeviceStockerSetting after)
    {
        var now = state.Time.GetUtcNow();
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
                state.Persistence.DeletePlateNeededSince(device, place);
                state.PlatePlaces.NoteSettingRemoved(device, place);
            }
            else
            {
                state.Persistence.SavePlateNeededSince(device, place, now);
                state.PlatePlaces.NoteSettingChanged(device, place, now);
            }
        }
    }

    /// <summary>
    /// プレートの搬送の受け渡しの許可を出す（ロックの中で呼ぶ。通信は、ロックを外してから送る）。ステーションで積むときは、できる前でも許可を出す。
    /// 装置で降ろすときは、置き場所の番号と、その搬送で積んだ消耗品の ID を入れる。
    /// </summary>
    public void GrantPlateTransfer(TransferPermissionRequested requested, PlateRequestId plate, List<OutboundCall> outbox)
    {
        var request = state.PlateRequests.Find(plate)
            ?? throw new InvalidOperationException($"プレート {plate} は頼んでいません（取りやめたあとか、届けたあと）。");

        var (device, station) = Endpoints.Parse(requested.Endpoint);
        switch ((requested.Side, device, station))
        {
            case (TransferSide.Load, null, { } from):
                stationDesk.GrantTransfer(requested, from, TransferSide.Load, request.Made, plate, outbox);
                break;
            case (TransferSide.Unload, null, { } back):
                // 積んだまま止まったプレートを、出したステーションへ返す（載っているものは、ステーションの在庫に戻る）
                var returned = state.Ledger.Carried(LoadedBy(request, requested.Transport)).Select(c => c.Id).ToArray();
                stationDesk.GrantTransfer(requested, back, TransferSide.Unload, returned, plate, outbox);
                break;
            case (TransferSide.Unload, { } to, null):
                var cargo = state.Ledger.Carried(LoadedBy(request, requested.Transport))
                    .Select(c => c.Id)
                    .OrderBy(id => request.Made.ToList().IndexOf(id) is var i && i >= 0 ? i : int.MaxValue)
                    .ThenBy(id => id.Value, StringComparer.Ordinal)
                    .ToArray();
                state.Pending[requested.Transport] = new PendingTransfer(new TransferEnd.PlatePlace(to, request.Place), TransferSide.Unload, cargo) { Plate = plate };
                outbox.Add(new OutboundCall(new DevicePartner(to), ExternalCall.TransferPermission, ct => transfers.GrantAsync(ConsumablesTransports.Requester, TransferPartner.Device(to), requested.Transport, TransferSide.Unload, new DevicePlateTransferContents(request.Place, cargo), ct)));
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
    public void CompletePlateTransfer(PendingTransfer pending, IReadOnlyList<ConsumableId> transferred)
    {
        if (pending.Plate is not { } plate || state.PlateRequests.Find(plate) is not { } request)
        {
            return;
        }

        if (pending.Side == TransferSide.Load)
        {
            stationDesk.Apply(state.PlateRequests.Made(plate, transferred)); // できる前に積んだら、積んだ ID を中身とする（もうできていれば変えない）
            return;
        }

        if (pending.End is TransferEnd.Station { Id: var station })
        {
            state.PlatePlaces.ClearWaiting(request.Device, request.Place);

            // ステーションへ返した：頼みを終える。在庫が増えたので、そのステーションにまた頼める（空のプレートの枚数は、ステーションの知らせを待つ）
            state.NoteStockArrived(station);
            stationDesk.Apply(state.PlateRequests.Close(plate));
            return;
        }

        state.Persistence.SavePlacedPlate(request.Device, request.Place, request.PlateType);
        state.PlatePlaces.Place(request.Device, request.Place, request.PlateType);
        stationDesk.Apply(state.PlateRequests.Close(plate));
    }

    /// <summary>
    /// プレートの受け渡しの途中で中断した（ロックの中で呼ぶ）。プレートそのものも所在不明になるので、頼みを終え、届け先の置き場所を
    /// 「確かめてください」にする（人が確かめて解くまで、プレートを頼まない。2026-12-11 に決定）。
    /// </summary>
    public void AbandonPlateTransfer(PendingTransfer pending)
    {
        if (pending.Plate is { } plate && state.PlateRequests.Find(plate) is { } request)
        {
            stationDesk.Apply(state.PlateRequests.Close(plate));
            MarkPlaceToCheck(request.Device, request.Place);
        }
    }

    /// <summary>
    /// プレートが所在不明になった置き場所を「確かめてください」にし、残す（ロックの中で呼ぶ）。もう「確かめてください」なら、何もしない。
    /// </summary>
    public void MarkPlaceToCheck(DeviceSerialNumber device, int place)
    {
        if (state.PlatePlaces.MarkNeedsCheck(device, place))
        {
            state.Persistence.SavePlatePlaceToCheck(device, place);
            state.PlatePlaces.ClearWaiting(device, place);
        }
    }

    /// <summary>「確かめてください」なので、プレートを頼まずに待っている置き場所（装置の ID と置き場所の番号の順）。</summary>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlatePlacesAwaitingCheck() => state.Locked(() =>
        PlateNeedFinder.AwaitingCheck(state.Catalog, state.PlateRequests, state.PlatePlaces));

    /// <summary>
    /// 人が装置の画面で置き場所を確かめて、「確かめてください」を解く。解いたら、判断にかかわるので在庫が変わったことを知らせる（次の判断でプレートを頼める）。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">装置に、その置き場所がないとき。</exception>
    public async Task<PlaceCheckResult> ResolvePlaceCheckAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken)
    {
        var result = await state.LockedAsync(() =>
        {
            if (!state.Layout(device).HasPlace(place))
            {
                throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
            }

            if (!state.PlatePlaces.NeedsCheck(device, place))
            {
                return PlaceCheckResult.NotNeedingCheck;
            }

            state.Persistence.DeletePlatePlaceToCheck(device, place);
            state.PlatePlaces.ResolveCheck(device, place);
            return PlaceCheckResult.Resolved;
        }, cancellationToken).ConfigureAwait(false);

        if (result == PlaceCheckResult.Resolved)
        {
            await outbound.PublishStockChangedAsync($"plate:{device}:{place}", cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    // ---- プレートの回収（docs/domain/consumables.md「プレート」「装置のストッカー」） ----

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
        var (unrecorded, decided) = await state.LockedAsync(() =>
        {
            if (!state.Layout(device).HasPlace(place))
            {
                throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
            }

            var unrecorded = !state.PlatePlaces.IsPlaced(device, place);
            if (unrecorded && state.PlateTypeOfSetting(device, place) is { } plateType)
            {
                // 装置の知らせを正として、プレートがあるものとして記録を直す
                state.Persistence.SavePlacedPlate(device, place, plateType);
                state.PlatePlaces.Place(device, place, plateType);
            }

            return (unrecorded, DecidePlateRecovery(device, place, PlateRecoveryReason.DeviceInstruction));
        }, cancellationToken).ConfigureAwait(false);

        if (unrecorded)
        {
            await outbound.PublishAsync(
                new UnrecordedPlateReported(EventMetadata.Start($"plate:{device}:{place}", state.Time), device, place, Recorded: decided, UnrecordedPlateReport.RecoveryInstruction), cancellationToken).ConfigureAwait(false);
        }

        if (decided)
        {
            await outbound.PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// その置き場所のプレートの搬送を頼めずに、待っていることを知らせる（基本の原則5。置き場所とわけごとに、待ちはじめたときに1回）。
    /// </summary>
    public async Task NotifyPlateWaitingAsync(DeviceSerialNumber device, int place, PlateWaitReason reason, CancellationToken cancellationToken)
    {
        var first = await state.LockedAsync(() =>
        {
            state.Layout(device);
            return state.PlatePlaces.NoteWaiting(device, place, reason);
        }, cancellationToken).ConfigureAwait(false);

        if (first)
        {
            await outbound.PublishAsync(
                new PlateTransportWaiting(EventMetadata.Start($"plate:{device}:{place}", state.Time), device, place, reason), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>回収すると決めて、まだ搬送を頼んでいないプレート。加工部に取り込んでいるものがあるプレートは、戻るまで入れない。</summary>
    public IReadOnlyList<PlateRecovery> PlatesToRecover() => state.Locked(() =>
        state.PlatePlaces.RecoveriesToRequest().Where(r => !state.HasTakenFrom(r.Device, r.Place)).Select(r =>
        {
            var items = state.Ledger.Items.Where(c => c.Location == new OnPlate(r.Device, r.Place)).OrderBy(c => c.Id.Value, StringComparer.Ordinal).ToArray();
            var priority = state.Catalog.Settings.TryGetValue(r.Device, out var setting) && setting.Places.TryGetValue(r.Place, out var place)
                ? place.Priority
                : DevicePriority.Unranked;
            var origin = items.Select(c => state.Ledger.OriginOf(c.Id)).OfType<StationSerialNumber>().FirstOrDefault() is { } station
                ? ConsumableOrigin.From(station)
                : ConsumableOrigin.Unknown;

            // プレートは消耗品の種類ごとに専用。載っているものの種類から、扱うステーションを決める。
            // 載っているものの種類がわからなければ、そのプレートの種類を使う消耗品の種類を、すべて扱うステーションだけを候補にする
            // （どの種類が載っているか推測しない。推奨で決定。2026-12-10）。
            // 候補がなければ、推測で返す先を選ばない（候補なし。返す先が決まらないので、搬送は頼まれない）
            // 回収すると決めたプレートは、置いてあるあいだだけ決めておく（積んだら決めたことも消える）
            var plateType = state.PlatePlaces.PlacedType(r.Device, r.Place) ?? throw new InvalidOperationException($"装置 {r.Device} の置き場所 {r.Place} に、回収するプレートがありません。");
            ConsumableKind[] kinds = items.Select(c => c.Kind).OfType<ConsumableKind>().FirstOrDefault() is { } known
                ? [known]
                : [.. state.Catalog.Kinds.Values.Where(k => k.Carriage is PlateCarriage carriage && carriage.Plate == plateType).Select(k => k.Kind)];
            var handling = state.Catalog.Stations.Values
                .Where(s => kinds.Length > 0 && kinds.All(s.Handles))
                .Select(s => s.Id)
                .OrderBy(id => id.Value, StringComparer.Ordinal)
                .ToArray();
            return new PlateRecovery(r.Device, r.Place, plateType, priority, r.DecidedAt, r.Reason, origin, handling, [.. items.Select(c => c.Id)]);
        }).ToArray());

    /// <summary>そのプレートを回収する搬送を頼んだ。</summary>
    public void NotePlateRecoveryRequested(DeviceSerialNumber device, int place, TransportId transport) =>
        state.Locked(() => state.PlatePlaces.NoteRecoveryRequested(device, place, transport));

    /// <summary>そのプレートを回収する搬送が、積む前に取りやめになった（また頼む）。</summary>
    public void NotePlateRecoveryCanceled(DeviceSerialNumber device, int place) => state.Locked(() => state.PlatePlaces.NoteRecoveryCanceled(device, place));

    /// <summary>
    /// プレートの消耗品が、すべて廃棄になっていたら、回収すると決める（ロックの中で呼ぶ）。そのプレートから加工部に取り込んでいるものも、
    /// プレートの消耗品として数える。
    /// </summary>
    public void DecidePlateRecoveryIfAllDiscarded(OnPlate plate)
    {
        var items = state.Ledger.Items.Where(c => c.Location == plate || ConsumablesState.IsTakenFrom(c, plate)).ToArray();
        if (items.Length > 0 && items.All(c => state.Ledger.IsDiscardRequested(c.Id)))
        {
            DecidePlateRecovery(plate.Device, plate.Place, PlateRecoveryReason.AllDiscarded);
        }
    }

    /// <summary>
    /// 回収すると決めたが、加工部に取り込んでいる消耗品があるので、まだ回収を頼めないプレート（すべてプレートに戻るまで待つ）。
    /// </summary>
    public IReadOnlyList<(DeviceSerialNumber Device, int Place)> PlateRecoveriesWaitingForProcessing() => state.Locked(() =>
        (IReadOnlyList<(DeviceSerialNumber, int)>)[.. state.PlatePlaces.RecoveriesToRequest().Where(r => state.HasTakenFrom(r.Device, r.Place)).Select(r => (r.Device, r.Place))]);

    /// <summary>置き場所のプレートを回収すると決め、決めたら残す（ロックの中で呼ぶ）。</summary>
    /// <returns>決めたか（プレートがないか、もう決めていれば false）。</returns>
    private bool DecidePlateRecovery(DeviceSerialNumber device, int place, PlateRecoveryReason reason)
    {
        var now = state.Time.GetUtcNow();
        if (!state.PlatePlaces.DecideRecovery(device, place, now, reason))
        {
            return false;
        }

        state.Persistence.SavePlateRecovery(device, place, now, reason);
        return true;
    }

    /// <summary>
    /// 装置の置き場所から回収するプレートの、受け渡しの許可を出す（ロックの中で呼ぶ）。装置で積むときは、取り出す置き場所の番号を入れる。
    /// ステーションで降ろすときは、載っている消耗品の ID を入れる。
    /// </summary>
    public void GrantPlateRecoveryTransfer(TransferPermissionRequested requested, DeviceSerialNumber device, int place, List<OutboundCall> outbox)
    {
        var (endDevice, endStation) = Endpoints.Parse(requested.Endpoint);
        switch ((requested.Side, endDevice, endStation))
        {
            case (TransferSide.Load, { } from, null) when from == device && state.PlatePlaces.IsPlaced(device, place):
                var onPlate = state.Ledger.Items.Where(c => c.Location == new OnPlate(device, place)).Select(c => c.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray();
                state.Pending[requested.Transport] = new PendingTransfer(new TransferEnd.PlatePlace(from, place), TransferSide.Load, onPlate);
                outbox.Add(new OutboundCall(new DevicePartner(from), ExternalCall.TransferPermission, ct => transfers.GrantAsync(ConsumablesTransports.Requester, TransferPartner.Device(from), requested.Transport, TransferSide.Load, new DevicePlateTransferContents(place, onPlate), ct)));
                break;
            case (TransferSide.Unload, null, { } to):
                var carried = state.Ledger.Carried(requested.Transport).Select(c => c.Id).ToArray();
                stationDesk.GrantTransfer(requested, to, TransferSide.Unload, carried, plate: null, outbox);
                break;
            default:
                throw new InvalidOperationException($"プレートの回収で、思わない受け渡しです（{requested.Endpoint}、{requested.Side}、装置 {device} の置き場所 {place}）。");
        }
    }

    /// <summary>
    /// 回収するプレートの受け渡しが終わった（ロックの中で呼ぶ）。装置で積んだら、置き場所を空ける。
    /// ステーションで降ろしても、空のプレートの枚数は増やさない（枚数は、ステーションの知らせを正とする。基本の原則4）。
    /// </summary>
    public void CompletePlateRecoveryTransfer(PendingTransfer pending)
    {
        if (pending is { End: TransferEnd.PlatePlace { Device: var device, Place: var place }, Plate: null, Side: TransferSide.Load } && state.PlatePlaces.IsPlaced(device, place))
        {
            // 置き場所が空き、回収の決定も消える（DB では、プレートの行と一緒に消える）。プレートが要るようになった時刻は、空いた今
            var now = state.Time.GetUtcNow();
            state.Persistence.DeletePlacedPlate(device, place);
            state.Persistence.SavePlateNeededSince(device, place, now);
            state.PlatePlaces.Lift(device, place, now);
        }
    }

    /// <summary>
    /// 回収するプレートを、装置で積んでいる途中で中断した（ロックの中で呼ぶ）。プレートがどうなったかわからないので、置き場所はふさがったままにし、
    /// 回収すると決めたことは取り消す（システムからは回収に行かず、装置の指示か人の確認を待つ。基本の原則2）。
    /// </summary>
    public void AbandonPlateRecoveryTransfer(PendingTransfer pending)
    {
        if (pending is { End: TransferEnd.PlatePlace { Device: var device, Place: var place }, Plate: null, Side: TransferSide.Load })
        {
            state.Persistence.DeletePlateRecovery(device, place);
            state.PlatePlaces.ForgetRecovery(device, place);
        }
    }
}
