using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.ToolPlanning.Domain;
using static System.FormattableString;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// プレートの搬送の計画（docs/domain/consumables.md「プレート」「配車」）。様子を消耗品の管理と配車に聞き、決めるのは <see cref="PlatePlanner"/> に任せ、
/// 決まったことを消耗品の管理に伝える。届ける・回収する搬送は、頼みを作って返す（頼むのは、判断の終わりにまとめて）。
/// </summary>
/// <remarks>どれも、<see cref="ToolPlanningService"/> のロックの中で呼ぶ。</remarks>
internal sealed class PlateTransportPlanning(
    TripBook trips,
    TransportRequests requests,
    IConsumablesLayout layout,
    IPlateTransports plates,
    IDispatchingService dispatching)
{
    /// <summary>
    /// 置き場所の設定が変わったプレートの搬送は、AGV を割り当てる前なら取りやめる（このあと、届け先を決め直す）。割り当てたあとならそのまま届ける。
    /// ステーションへの頼みは、取り消さない。
    /// </summary>
    public async Task CancelStaleDeliveriesAsync(CancellationToken cancellationToken)
    {
        foreach (var stale in plates.StalePlateDeliveries())
        {
            if (stale.Delivery is PlateDeliveryRequested { Transport: var transport }
                && await requests.CancelBeforeAssignmentAsync(transport, cancellationToken).ConfigureAwait(false))
            {
                trips.ForgetPlateTrip(transport);
                plates.NotePlateDeliveryCanceled(stale.Id);
            }
        }

        // 届け先の置き場所に、もうプレートがある（装置から、記録にないプレートの指示が来た）。届けるのを止める。
        // AGV を割り当てたあとでも取りやめる（積んでいれば、積んだまま止まったプレートとして、ほかの置き場所へ届けるか、ステーションへ返す）
        foreach (var blocked in plates.BlockedPlateDeliveries())
        {
            if (blocked.Delivery is not PlateDeliveryRequested { Transport: var transport } || !trips.PlateTrips.Any(t => t.Transport == transport))
            {
                continue; // もう取りやめた（積んだまま止まっている、など）
            }

            if (await requests.CancelBeforeAssignmentAsync(transport, cancellationToken).ConfigureAwait(false))
            {
                trips.ForgetPlateTrip(transport);
                plates.NotePlateDeliveryCanceled(blocked.Id);
            }
            else
            {
                await requests.CancelAtAnyStageAsync(transport, cancellationToken).ConfigureAwait(false); // 取りやめの知らせを受けて、後始末をする
            }
        }
    }

    /// <summary>
    /// 人が記録を変える前に、プレートを回収する搬送を、割り当て前なら取りやめる（このあとの判断で、また頼む）。
    /// </summary>
    /// <param name="recovery">取りやめる搬送。なければ null。</param>
    /// <returns>搬送がないか、取りやめたら true。割り当て済みなら false。</returns>
    public async Task<bool> CancelRecoveryAsync((TransportId Transport, PlateRecoveryTrip Trip)? recovery, CancellationToken cancellationToken)
    {
        if (recovery is not { } found)
        {
            return true;
        }

        if (!await requests.CancelBeforeAssignmentAsync(found.Transport, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        trips.ForgetPlateRecovery(found.Transport);
        plates.NotePlateRecoveryCanceled(found.Trip.Device, found.Trip.Place);
        return true;
    }

    /// <summary>
    /// 頼んだあとで置き場所の設定が変わったプレートのうち、できたものの届け先を決め直す（新しいプレートを頼む前に行う）。
    /// 載っているものと同じ設定で空いている置き場所のうち、行けるところを、プレートを頼む順で選んで届け先にする。
    /// なければ、ステーションに置いたまま頼みを終える（もとの置き場所は、新しい設定でまた頼む）。ステーションへの頼みは、取り消さない。
    /// </summary>
    public async Task SettleChangedAsync(PlateCarrier plateCarrier, DistanceCache distances, CancellationToken cancellationToken)
    {
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            return;
        }

        foreach (var plate in plates.PlatesToDeliver().Where(p => p.Stage == PlateRequestStage.Made && !plates.CanDeliverToRequestedPlace(p.Id)))
        {
            var source = layout.StationEndpoint(plate.Station);
            var destinations = plates.PlateDestinationsFor(plate.Id);
            var reachable = await ReachableDevicesAsync(DistanceStart.FromPanel(source.Panel, carrier), destinations, distances, cancellationToken).ConfigureAwait(false);
            var chosen = PlatePlanner.ChooseDestination(destinations, reachable.Contains);
            if (chosen is null)
            {
                plates.ReleaseMadePlate(plate.Id);
            }
            else
            {
                plates.RedirectPlate(plate.Id, chosen.Device, chosen.Place);
            }
        }
    }

    /// <summary>
    /// プレートの要る置き場所のプレートを、優先度の順（同じなら必要時刻の順）に、作れるステーションのうち選び方で選んだところへ頼む（同じ装置のぶんはまとめて）。
    /// どこでも作れなければ、1回知らせる。プレートを運ぶキャリアの種類を決めていなければ、頼まない。
    /// 「確かめてください」の置き場所は、人が解くまで頼まず、待っていることを知らせる（2026-12-11 に決定）。
    /// </summary>
    public async Task RequestMakingAsync(PlateCarrier plateCarrier, DistanceCache distances, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        foreach (var (device, place) in plates.PlatePlacesAwaitingCheck())
        {
            await plates.NotifyPlateWaitingAsync(device, place, PlateWaitReason.PlaceNeedsCheck, cancellationToken).ConfigureAwait(false);
        }

        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in plates.PlateNeeds())
            {
                await plates.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var rule = layout.StationSelection;
        var plan = new List<(StationSerialNumber Station, PlateNeed Need)>();
        var reasons = new Dictionary<(StationSerialNumber Station, DeviceSerialNumber Device, int Place), string>();
        foreach (var need in PlateSequence.Sort(plates.PlateNeeds()))
        {
            var candidates = plates.PlateStationCandidates(need);
            if (candidates.Count == 0)
            {
                await plates.NotifyPlateShortageAsync(need, plates.PlateLackOf(need), outbox, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var needPanel = layout.DeviceEndpoint(need.Device).Panel;
            DistanceRequest DistanceFrom(PlateStationCandidate candidate) => new(DistanceStart.FromPanel(layout.StationEndpoint(candidate.Station).Panel, carrier), needPanel);
            await distances.PrefetchAsync(candidates.Select(DistanceFrom), cancellationToken).ConfigureAwait(false);
            if (PlatePlanner.ChooseMakingStation(rule, [.. candidates.Select(c => (c, distances.Of(DistanceFrom(c))))]) is { } chosen)
            {
                plan.Add((chosen.Station, need));
                reasons[(chosen.Station, need.Device, need.Place)] = chosen.Reason;
            }
        }

        foreach (var group in plan.GroupBy(p => (p.Station, p.Need.Device)))
        {
            foreach (var request in await plates.RequestPlatesAsync(group.Key.Station, [.. group.Select(p => p.Need)], outbox, cancellationToken).ConfigureAwait(false))
            {
                // 頼めたものだけ、選んだわけを残す（頼んでから作れなくなったものは、頼んでいない）
                if (plates.TryGetPlateRequest(request, out var record) && reasons.TryGetValue((group.Key.Station, record.Device, record.Place), out var reason))
                {
                    await requests.DecidedAsync(
                        CorrelationIds.Of("plate", request),
                        Invariant($"プレート {request}：{record.Device} の置き場所{record.Place} のプレートを {group.Key.Station} に頼む"),
                        reason,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>作れると応答があったか、できたプレートは、置き場所の優先度と必要時刻で、届ける搬送の頼みを作る（頼むのは、判断の終わりにまとめて）。</summary>
    public async Task<IReadOnlyList<PlannedRequest>> PlanDeliveriesAsync(PlateCarrier plateCarrier, CancellationToken cancellationToken)
    {
        var planned = new List<PlannedRequest>();
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in plates.PlatesToDeliver())
            {
                await plates.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return planned;
        }

        foreach (var plate in plates.PlatesToDeliver())
        {
            if (!plates.CanDeliverToRequestedPlace(plate.Id))
            {
                continue; // 頼んだあとで、置き場所の設定が変わった。できるまで待つ（できたら、SettleChangedAsync が届け先を決め直す）
            }

            var source = layout.StationEndpoint(plate.Station);
            var destination = layout.DeviceEndpoint(plate.Device);
            planned.Add(new PlannedRequest(
                new TransportOrder(
                    ConsumablesTransports.Requester,
                    [PlateCargo.Of(plate.Id)],
                    source.Panel,
                    source.Endpoint,
                    destination.Panel,
                    destination.Endpoint,
                    carrier,
                    TransportPriorities.Of(plate.Priority),
                    plate.NeededBy),
                id =>
                {
                    trips.NotePlateRequested(id, plate.Id);
                    plates.NotePlateDeliveryRequested(plate.Id, id);
                }));
        }

        return planned;
    }

    /// <summary>
    /// 回収すると決めたプレート（すべて廃棄になった、装置の指示があった）を、装置から、出したステーションへ運ぶ搬送の頼みを作る（頼むのは、判断の終わりにまとめて）。
    /// 出したステーションがわからないか行けなければ、その種類を扱うステーションのうち装置から一番近いところへ。どこにも行けなければ、頼まずに待つ。
    /// 優先度は置き場所の装置ごとの優先度、必要時刻は回収すると決めた時刻。プレートを運ぶキャリアの種類を決めていなければ、頼まない。
    /// </summary>
    public async Task<IReadOnlyList<PlannedRequest>> PlanRecoveriesAsync(PlateCarrier plateCarrier, DistanceCache distances, CancellationToken cancellationToken)
    {
        var planned = new List<PlannedRequest>();
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in plates.PlatesToRecover())
            {
                await plates.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return planned;
        }

        // 加工部に取り込んでいるものが戻るまで、回収は頼まない。待っていることは知らせる
        foreach (var (device, place) in plates.PlateRecoveriesWaitingForProcessing())
        {
            await plates.NotifyPlateWaitingAsync(device, place, PlateWaitReason.ItemsInProcessing, cancellationToken).ConfigureAwait(false);
        }

        foreach (var recovery in plates.PlatesToRecover())
        {
            var source = layout.DeviceEndpoint(recovery.Device);
            var from = DistanceStart.FromPanel(source.Panel, carrier);
            await distances.PrefetchAsync(from, recovery.Handling.Select(c => layout.StationEndpoint(c).Panel), cancellationToken).ConfigureAwait(false);
            StationChoice returnTo;
            switch (PlatePlanner.DecideRecovery(recovery, candidate => distances.Of(from, layout.StationEndpoint(candidate).Panel)))
            {
                case PlateRecoveryDecision.ReturnTo { Choice: var choice }:
                    returnTo = choice;
                    break;
                case PlateRecoveryDecision.Wait { Reason: var reason }:
                    // 行けるようになったら、次の判断で頼む。待っていることは知らせる
                    await plates.NotifyPlateWaitingAsync(recovery.Device, recovery.Place, reason, cancellationToken).ConfigureAwait(false);
                    continue;
                case var other:
                    throw new InvalidOperationException($"知らない回収の行き先です（{other}）。");
            }

            var station = returnTo.Station;
            var destination = layout.StationEndpoint(station);
            planned.Add(new PlannedRequest(
                new TransportOrder(
                    ConsumablesTransports.Requester,
                    [PlacedPlateCargo.Of(recovery.Device, recovery.Place)],
                    source.Panel,
                    source.Endpoint,
                    destination.Panel,
                    destination.Endpoint,
                    carrier,
                    TransportPriorities.Of(recovery.Priority),
                    recovery.DecidedAt),
                id =>
                {
                    trips.NoteRequested(id, new PlateRecoveryTrip(recovery.Device, recovery.Place, recovery.PlateType, recovery.Cargo));
                    plates.NotePlateRecoveryRequested(recovery.Device, recovery.Place, id);
                })
            {
                Decision = new RequestDecision(Invariant($"{recovery.Device} の置き場所{recovery.Place} のプレート（{recovery.PlateType}）を {station} へ回収する"), returnTo.Reason),
            });
        }

        return planned;
    }

    /// <summary>
    /// プレートを積んだまま止まっている AGV の行き先を決める（プレートは丸ごと交換なので、一部だけ届けることはしない）。
    /// 載っている現物と同じ設定で空いている置き場所のうち、行けるところを、プレートを頼む順で1つ選んで届ける。
    /// なければ、出したステーションへ返す。ステーションにも行けなければ、積んだまま待つ。プレートを運ぶキャリアの種類を決めていなければ、何もしない。
    /// </summary>
    public async Task PlanHeldAsync(PlateCarrier plateCarrier, TransportId loadedBy, PlateRequestRecord plate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            await plates.NotifyPlateWaitingAsync(plate.Device, plate.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            return;
        }

        var distances = new DistanceCache(dispatching);
        var from = DistanceStart.FromAgvHolding(loadedBy);
        string[] cargo = [PlateCargo.Of(plate.Id)];
        var destinations = plates.PlateDestinationsFor(plate.Id);
        var reachable = await ReachableDevicesAsync(from, destinations, distances, cancellationToken).ConfigureAwait(false);
        var station = layout.StationEndpoint(plate.Station);
        await distances.PrefetchAsync(from, [station.Panel], cancellationToken).ConfigureAwait(false);
        switch (PlatePlanner.DecideHeld(destinations, reachable.Contains, stationReachable: distances.Of(from, station.Panel) is not null))
        {
            case HeldPlateDecision.DeliverTo { Destination: var destination }:
                plates.RedirectPlate(plate.Id, destination.Device, destination.Place);
                await WaitIfRefusedAsync(await requests.RequestCarriedAsync(
                    new CarriedTrip(loadedBy, plate.Made, new CarriedDestination.Deliver(destination.Device, CargoRemains: false)),
                    layout.DeviceEndpoint(destination.Device),
                    destination.NeededBy,
                    cancellationToken,
                    cargo).ConfigureAwait(false)).ConfigureAwait(false);
                return;
            case HeldPlateDecision.ReturnToStation:
                await WaitIfRefusedAsync(await requests.RequestCarriedAsync(new CarriedTrip(loadedBy, plate.Made, CarriedDestination.Return), station, now, cancellationToken, cargo).ConfigureAwait(false)).ConfigureAwait(false);
                return;
            case HeldPlateDecision.Wait { Reason: var reason }:
                // 行けるようになるまで、積んだまま待つ。待っていることは知らせる
                await plates.NotifyPlateWaitingAsync(plate.Device, plate.Place, reason, cancellationToken).ConfigureAwait(false);
                return;
            case var other:
                throw new InvalidOperationException($"知らない積んだままのプレートの行き先です（{other}）。");
        }

        // どこで止まるかわからないと、配車が断った。積んだまま待つ（わかったら、次の判断で頼む）。待っていることは知らせる
        async Task WaitIfRefusedAsync(AgvTransportRequestResult result)
        {
            if (result is not AgvTransportRequestResult.Requested)
            {
                await plates.NotifyPlateWaitingAsync(plate.Device, plate.Place, PlateWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>届け先にできる置き場所のうち、そこから行ける装置（届け先を選ぶのは <see cref="PlatePlanner"/>）。</summary>
    private async Task<IReadOnlySet<DeviceSerialNumber>> ReachableDevicesAsync(
        DistanceStart from, IReadOnlyList<PlateDestination> destinations, DistanceCache distances, CancellationToken cancellationToken)
    {
        await distances.PrefetchAsync(from, destinations.Select(d => layout.DeviceEndpoint(d.Device).Panel), cancellationToken).ConfigureAwait(false);
        return destinations.Select(d => d.Device).Where(device => distances.Of(from, layout.DeviceEndpoint(device).Panel) is not null).ToHashSet();
    }
}
