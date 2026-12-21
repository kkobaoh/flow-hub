using System.Globalization;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Domain;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// 消耗品の搬送計画の窓口。在庫が変わるたびに不足と回収の判断をやり直し、搬送の要求を配車に出す。
/// </summary>
/// <remarks>
/// やり直すときは、割り当て前の要求をいったん取りやめ、予約を解いてから判断し直して、要求を出し直す。
/// 不足を見つけた時刻と回収が必要だと判断した時刻は、続いているあいだ保つので、出し直しても必要時刻は変わらない。
/// </remarks>
public sealed class ToolPlanningService(
    IConsumablesPlanning consumables,
    IDispatchingService dispatching,
    IEventPublisher publisher,
    TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 出した搬送の要求の写し（画面が読む。ロックを外すたびに置き直す）。判断は配車の答えを待つあいだもロックを持つので、
    /// 画面はロックで待たずに写しを読む（R17。もと #94）。
    /// </summary>
    private TripsView _tripsView = new([], []);

    /// <summary>出した搬送の要求の写し（要求と、プレートを届ける搬送）。</summary>
    private sealed record TripsView(IReadOnlyList<TripSummary> Trips, IReadOnlyList<(TransportId Transport, PlateRequestId Plate)> Plates);

    /// <summary>不足と回収が始まった時刻の覚え（必要時刻のもと）。</summary>
    private readonly NeedClock _clock = new();

    /// <summary>出した搬送の要求の台帳（まだ完了していない要求と、ものを積んだまま止まっている搬送）。</summary>
    private readonly TripBook _trips = new();

    /// <summary>ステーションに出す消耗品を頼んでいる途中の、届ける往復（返るまで、同じ不足に二重に頼まない）。</summary>
    private readonly List<PendingPick> _pendingPicks = [];

    /// <summary>ステーションに出す消耗品を頼む、届ける往復。</summary>
    private sealed record PendingPick(Trip Trip);

    /// <summary>ロックの中でためた、ロックを外してからすること。</summary>
    private sealed class PlanningWork
    {
        /// <summary>外部への通信。</summary>
        public OutboundCalls Outbox { get; } = new();

        /// <summary>ステーションに出す消耗品を頼む、届ける往復。</summary>
        public List<PendingPick> Picks { get; } = [];
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>出した搬送の要求の写しを置き直してから、ロックを外す（ロックの中で呼ぶ）。</summary>
    private void ReleaseGate()
    {
        Volatile.Write(ref _tripsView, new TripsView(_trips.Summaries(), _trips.PlateTrips));
        _gate.Release();
    }

    /// <summary>
    /// 出した搬送の要求のうち、まだ完了も取りやめもしていないものの中身（搬送の番号ごと。画面の搬送の一覧に出す）。
    /// </summary>
    /// <remarks>
    /// ロックで待たず、最後にロックを外したときの要求の写しを使う（判断の途中の様子は見せない）。品種は、そのあとで消耗品の管理に聞く。
    /// </remarks>
    public IReadOnlyDictionary<TransportId, TransportDescription> DescribeTransports()
    {
        var (trips, plates) = Volatile.Read(ref _tripsView);

        // もう記録にない消耗品も、品種のわからないものとして数える
        var descriptions = trips.ToDictionary(
            t => t.Transport,
            t => new TransportDescription(t.Purpose, t.Method, CargoCounts.ByVariety(t.Cargo.Select(consumables.VarietyOrUnknown)), [.. t.Cargo]) { Plate = t.Plate });
        foreach (var (id, request) in plates)
        {
            if (consumables.TryGetPlateRequest(request, out var plate))
            {
                descriptions[id] = CargoCounts.OfPlate(plate, consumables.VarietyOrUnknown);
            }
        }

        return descriptions;
    }

    /// <summary>
    /// 不足と回収の判断をやり直し、搬送の要求を出し直す。システムの運転状態が停止の間は、何もしない（スタートしたら判断する）。
    /// </summary>
    public async Task ReplanAsync(CancellationToken cancellationToken) =>
        await LockedAsync(work => ReplanCoreAsync(work, cancellationToken), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 上位システムから、ステーションの消耗品の出庫を指示された。
    /// 届ける要求に入っていれば、割り当て前ならその要求を取りやめて予約を解き、出庫を頼んでから、残りを出し直す。
    /// 割り当て済みなら受け付けない。
    /// </summary>
    /// <returns>頼んだか。割り当て済みの要求に入っているか、ステーションにない消耗品なら、頼まずに断る。</returns>
    public Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        LockedAsync(async work =>
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return ShipmentResult.InAssignedTransport;
            }

            var result = await consumables.RequestShipmentAsync(id, by, work.Outbox, cancellationToken).ConfigureAwait(false);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            return result;
        }, cancellationToken);

    /// <summary>
    /// ユーザーが、消耗品の記録を手入力で直した。届ける・回収する要求に入っていれば、割り当て前ならその要求を取りやめてから直し、判断をやり直す。
    /// </summary>
    /// <returns>直したか。割り当て済みの要求に入っていれば、直さずに断る。</returns>
    public Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken) =>
        ChangeRecordAsync(id, () => consumables.EditManuallyAsync(id, variety, condition, location, by, cancellationToken), cancellationToken);

    /// <summary>
    /// ユーザーが、消耗品の記録を手入力で消した。届ける・回収する要求に入っていれば、割り当て前ならその要求を取りやめてから消し、判断をやり直す。
    /// </summary>
    /// <returns>消したか。割り当て済みの要求に入っていれば、消さずに断る。</returns>
    public Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        ChangeRecordAsync(id, () => consumables.DeleteManuallyAsync(id, by, cancellationToken), cancellationToken);

    private Task<ManualEntryResult> ChangeRecordAsync(ConsumableId id, Func<Task<ManualEntryResult>> change, CancellationToken cancellationToken) =>
        LockedAsync(async work =>
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return ManualEntryResult.InAssignedTransport;
            }

            // 断られても、取りやめた要求は判断のやり直しで出し直す
            var result = await change().ConfigureAwait(false);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            return result;
        }, cancellationToken);

    /// <summary>
    /// ユーザーが、装置へ届ける消耗品を指名した。指名を記録して、判断をやり直す。
    /// </summary>
    /// <returns>指名したか。指名できない消耗品なら、何も変えずに断る。</returns>
    public Task<DesignationResult> DesignateAsync(DeviceSerialNumber device, ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        LockedAsync(async work =>
        {
            var result = consumables.Designate(device, id, by);
            if (result == DesignationResult.Designated)
            {
                await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            }

            return result;
        }, cancellationToken);

    /// <summary>
    /// ユーザーが、指名を取り消した。届ける要求に入っていれば、割り当て前ならその要求を取りやめてから取り消し、判断をやり直す。
    /// </summary>
    /// <returns>取り消したか。割り当て済みの要求に入っていれば、取り消さずに断る。</returns>
    public Task<DesignationCancelResult> CancelDesignationAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        LockedAsync(async work =>
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return DesignationCancelResult.InAssignedTransport;
            }

            consumables.CancelDesignation(id, by);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            return DesignationCancelResult.Canceled;
        }, cancellationToken);

    /// <summary>
    /// 消耗品が入っている要求を、割り当て前なら取りやめて予約を解く。
    /// </summary>
    /// <returns>入っている要求がないか、取りやめたら true。割り当て済みなら false。</returns>
    private async Task<bool> CancelRequestContainingAsync(ConsumableId id, CancellationToken cancellationToken)
    {
        if (_trips.RequestContaining(id) is not { } request)
        {
            return true;
        }

        if (!await CancelBeforeAssignmentAsync(request.Transport, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        consumables.ReleaseReservations(request.Trip.Cargo);
        _trips.ForgetRequest(request.Transport);
        return true;
    }

    /// <summary>
    /// 判断をやり直す（ロックの中で呼ぶ）。システムの運転状態が停止の間は、何もしない（どこから呼ばれても、ロックの中で確かめる）。
    /// </summary>
    /// <param name="work">ロックを外してからすること（外部への通信と、ステーションに出す消耗品を頼む往復）をためる先。</param>
    private async Task ReplanCoreAsync(PlanningWork work, CancellationToken cancellationToken)
    {
        if (!dispatching.IsRunning)
        {
            return;
        }

        await CancelWaitingAsync(cancellationToken).ConfigureAwait(false);
        await CancelUnneededAsync(cancellationToken).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();

        // プレートを運ぶキャリアの種類は、判断の最初に1回だけ読む（判断の途中で変わっても、この回は同じものを使う。R1。もと #90）
        var plateCarrier = consumables.PlateCarrier;

        // AGV が積んだまま止まっているものを、ステーションの在庫より先に使う
        await PlanCarriedAsync(plateCarrier, now, cancellationToken).ConfigureAwait(false);

        // 判断に要る装置ごとの様子は、1回で写す（装置ごとに消耗品の管理のロックを取り直さないため。R1。もと #89）
        var snapshot = consumables.ReadPlanningSnapshot();
        var distances = new DistanceCache(dispatching);
        var shortages = new List<Shortage>();
        var recoveries = new List<Recovery>();
        var recovering = new List<ConsumableId>();
        var unreturnable = new List<ConsumableId>();
        var noStation = new List<ConsumableId>();
        var freeSlots = new Dictionary<DeviceSerialNumber, int>();
        var jams = new List<StockerJam>();

        // 回収したものを返す先の候補までの距離は、まとめて1回で聞く
        await distances.PrefetchAsync(
            snapshot.Devices.SelectMany(view => view.Needs.Recoveries
                .Where(item => CarriedByAgv(item.Kind, snapshot))
                .SelectMany(item => StationsHandlingAll([item.Kind], snapshot).Select(station => new DistanceRequest(
                    DistanceStart.FromPanel(view.Endpoint.Panel, LoadOf(item.Kind, snapshot).Carriage.Carrier),
                    snapshot.StationEndpoint(station).Panel)))),
            cancellationToken).ConfigureAwait(false);
        foreach (var view in snapshot.Devices)
        {
            var (device, needs) = (view.Device, view.Needs);
            if (needs.StockerJammed)
            {
                jams.Add(new StockerJam(device, [.. needs.Shortages.Where(s => s.Value > 0).OrderBy(s => s.Key.Value, StringComparer.Ordinal).Select(s => new LackingVariety(s.Key, s.Value))]));
            }

            freeSlots[device] = needs.FreeSlots - _pendingPicks.Where(p => p.Trip.Device == device).Sum(p => p.Trip.Cargo.Count);
            shortages.AddRange(ShortagesOf(view, snapshot, now));
            foreach (var item in needs.Recoveries.Where(item => CarriedByAgv(item.Kind, snapshot)))
            {
                recovering.Add(item.Consumable);
                var load = LoadOf(item.Kind, snapshot);
                var handling = StationsHandlingAll([item.Kind], snapshot);
                if (handling.Count == 0)
                {
                    noStation.Add(item.Consumable); // その種類を扱うステーションがないので、回収を頼まずに待つ（2026-12-10 に推奨で決定）
                    continue;
                }

                var station = await ReturnStationAsync(item.Consumable, handling, DistanceStart.FromPanel(view.Endpoint.Panel, load.Carriage.Carrier), snapshot, distances, cancellationToken).ConfigureAwait(false);
                if (station is null)
                {
                    unreturnable.Add(item.Consumable); // 返す先に行けないので、回収を頼まずに待つ
                }
                else
                {
                    recoveries.Add(new Recovery(device, item, _clock.RecoverySince(item.Consumable, now), load, station)
                    {
                        Priority = TransportPriorities.OfRecovery(item, view.PriorityOf),
                    });
                }
            }
        }

        _clock.KeepRecoveries(recovering);
        await consumables.NotifyStockerJamsAsync(jams, cancellationToken).ConfigureAwait(false);
        if (unreturnable.Count > 0)
        {
            await consumables.NotifyTransportWaitingAsync(unreturnable, TransportWaitReason.ReturnStationUnreachable, cancellationToken).ConfigureAwait(false);
        }
        if (noStation.Count > 0)
        {
            await consumables.NotifyTransportWaitingAsync(noStation, TransportWaitReason.NoStationForKind, cancellationToken).ConfigureAwait(false);
        }

        // 届ける元の候補：その種類を扱うステーションから、不足している装置までの経路の距離
        var supply = new Dictionary<(StationSerialNumber Station, DeviceSerialNumber Device, ConsumableKind Kind), int?>();
        var deviceEndpoints = snapshot.Devices.ToDictionary(d => d.Device, d => d.Endpoint);
        await distances.PrefetchAsync(
            shortages.SelectMany(shortage => snapshot.StationsHandling(shortage.Load.Kind).Select(station => new DistanceRequest(
                DistanceStart.FromPanel(snapshot.StationEndpoint(station).Panel, shortage.Load.Carriage.Carrier),
                deviceEndpoints[shortage.Device].Panel))),
            cancellationToken).ConfigureAwait(false);
        foreach (var shortage in shortages)
        {
            foreach (var station in snapshot.StationsHandling(shortage.Load.Kind))
            {
                supply[(station, shortage.Device, shortage.Load.Kind)] = await distances.GetAsync(
                    DistanceStart.FromPanel(snapshot.StationEndpoint(station).Panel, shortage.Load.Carriage.Carrier),
                    deviceEndpoints[shortage.Device].Panel,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        // ステーションに出す消耗品を頼んでいる途中の往復のぶんは、ステーションの在庫からも、装置の空きからも引いて数える（同じ不足に二重に頼まないため）
        var picking = _pendingPicks.SelectMany(p => p.Trip.Cargo).ToHashSet();
        var deliveries = TripPlanner.PlanDeliveries(
            shortages,
            freeSlots,
            variety => [.. consumables.GetStationStock(variety).Where(s => !picking.Contains(s.Consumable))],
            (device, variety) => [.. consumables.GetDesignated(device, variety)
                .Where(id => !picking.Contains(id))
                .Select(id => (Id: id, Location: consumables.LocationOf(id)))
                .Where(c => c.Location is AtStation)
                .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))],
            consumables.StationSelection,
            (station, shortage) => supply.GetValueOrDefault((station, shortage.Device, shortage.Load.Kind)));

        // 回収（必要時刻の順）は、プレートの搬送と一緒に、判断の終わりにまとめて1回で頼む（配車は、頼まれるたびに全台の割り当てをやり直すため。R17。2026-12-21 にユーザーが決定）。
        // 届けるものは、ロックを外してからステーションに出す消耗品を頼み、返った ID で、返ったものから1件ずつ頼む（docs/domain/dispatching.md「搬送の優先度」）
        List<PlannedRequest> requests = [.. TripPlanner.PlanRecoveries(recoveries).OrderBy(t => t.NeededBy).Select(RequestOf)];

        // ステーションに頼む順は、届ける順と同じ（装置ごとの優先度、次に必要時刻。基本の原則6）
        foreach (var trip in deliveries.Trips.OrderBy(t => t.Priority, TransportPriorityOrder.Comparer).ThenBy(t => t.NeededBy))
        {
            var pick = new PendingPick(trip);
            _pendingPicks.Add(pick);
            work.Picks.Add(pick);
        }

        if (deliveries.UnreachableDesignated.Count > 0)
        {
            await consumables.NotifyTransportWaitingAsync(deliveries.UnreachableDesignated, TransportWaitReason.DesignatedStationUnreachable, cancellationToken).ConfigureAwait(false);
        }

        foreach (var (variety, quantity) in deliveries.Lacking)
        {
            await consumables.RequestReplenishmentAsync(variety, quantity, work.Outbox, cancellationToken).ConfigureAwait(false);
        }

        await CancelStalePlateDeliveriesAsync(cancellationToken).ConfigureAwait(false);
        await SettleChangedPlatesAsync(plateCarrier, distances, cancellationToken).ConfigureAwait(false);
        await RequestPlatesAsync(plateCarrier, distances, work.Outbox, cancellationToken).ConfigureAwait(false);
        requests.AddRange(await PlanPlateDeliveriesAsync(plateCarrier, cancellationToken).ConfigureAwait(false));
        requests.AddRange(await PlanPlateRecoveriesAsync(plateCarrier, distances, cancellationToken).ConfigureAwait(false));
        await RequestAsync(requests, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 回収すると決めたプレート（すべて廃棄になった、装置の指示があった）を、装置から、出したステーションへ運ぶ搬送の頼みを作る（頼むのは、判断の終わりにまとめて）。
    /// 出したステーションがわからないか行けなければ、その種類を扱うステーションのうち装置から一番近いところへ。どこにも行けなければ、頼まずに待つ。
    /// 優先度は置き場所の装置ごとの優先度、必要時刻は回収すると決めた時刻。プレートを運ぶキャリアの種類を決めていなければ、頼まない。
    /// </summary>
    private async Task<IReadOnlyList<PlannedRequest>> PlanPlateRecoveriesAsync(PlateCarrier plateCarrier, DistanceCache distances, CancellationToken cancellationToken)
    {
        var requests = new List<PlannedRequest>();
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in consumables.PlatesToRecover())
            {
                await consumables.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return requests;
        }

        // 加工部に取り込んでいるものが戻るまで、回収は頼まない。待っていることは知らせる
        foreach (var (device, place) in consumables.PlateRecoveriesWaitingForProcessing())
        {
            await consumables.NotifyPlateWaitingAsync(device, place, PlateWaitReason.ItemsInProcessing, cancellationToken).ConfigureAwait(false);
        }

        foreach (var recovery in consumables.PlatesToRecover())
        {
            var source = consumables.DeviceEndpoint(recovery.Device);
            var distance = new Dictionary<StationSerialNumber, int?>();
            await distances.PrefetchAsync(DistanceStart.FromPanel(source.Panel, carrier), recovery.Handling.Select(c => consumables.StationEndpoint(c).Panel), cancellationToken).ConfigureAwait(false);
            foreach (var candidate in recovery.Handling)
            {
                distance[candidate] = await distances.GetAsync(DistanceStart.FromPanel(source.Panel, carrier), consumables.StationEndpoint(candidate).Panel, cancellationToken).ConfigureAwait(false);
            }

            StationChoice returnTo;
            switch (PlatePlanner.DecideRecovery(recovery, candidate => distance.GetValueOrDefault(candidate)))
            {
                case PlateRecoveryDecision.ReturnTo { Choice: var choice }:
                    returnTo = choice;
                    break;
                case PlateRecoveryDecision.Wait { Reason: var reason }:
                    // 行けるようになったら、次の判断で頼む。待っていることは知らせる
                    await consumables.NotifyPlateWaitingAsync(recovery.Device, recovery.Place, reason, cancellationToken).ConfigureAwait(false);
                    continue;
                case var other:
                    throw new InvalidOperationException($"知らない回収の行き先です（{other}）。");
            }

            var station = returnTo.Station;
            var destination = consumables.StationEndpoint(station);
            requests.Add(new PlannedRequest(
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
                    _trips.NoteRequested(id, new PlateRecoveryTrip(recovery.Device, recovery.Place, recovery.PlateType, recovery.Cargo));
                    consumables.NotePlateRecoveryRequested(recovery.Device, recovery.Place, id);
                })
            {
                Decision = new RequestDecision(Text($"{recovery.Device} の置き場所{recovery.Place} のプレート（{recovery.PlateType}）を {station} へ回収する"), returnTo.Reason),
            });
        }

        return requests;
    }

    /// <summary>
    /// 割り当て前の搬送だけを取りやめる。取りやめたら true、もう割り当てていたら false（そのまま運ぶ）。
    /// 頼んだ搬送を配車が知らないのは、こちらの覚えの誤りなので例外にする。
    /// </summary>
    private async Task<bool> CancelBeforeAssignmentAsync(TransportId transport, CancellationToken cancellationToken) =>
        await dispatching.CancelAsync(transport, TransportCancelScope.BeforeAssignment, cancellationToken).ConfigureAwait(false) switch
        {
            TransportCancelResult.Canceled => true,
            TransportCancelResult.AlreadyAssigned => false,
            TransportCancelResult.UnknownTransport => throw new InvalidOperationException($"搬送 {transport} はありません。"),
            var other => throw new InvalidOperationException($"割り当て前だけの取りやめで、思わない結果です（{other}）。"),
        };

    /// <summary>
    /// 置き場所の設定が変わったプレートの搬送は、AGV を割り当てる前なら取りやめる（このあと、届け先を決め直す）。割り当てたあとならそのまま届ける。
    /// ステーションへの頼みは、取り消さない。
    /// </summary>
    private async Task CancelStalePlateDeliveriesAsync(CancellationToken cancellationToken)
    {
        foreach (var stale in consumables.StalePlateDeliveries())
        {
            if (stale.Delivery is PlateDeliveryRequested { Transport: var transport }
                && await CancelBeforeAssignmentAsync(transport, cancellationToken).ConfigureAwait(false))
            {
                _trips.ForgetPlateTrip(transport);
                consumables.NotePlateDeliveryCanceled(stale.Id);
            }
        }

        // 届け先の置き場所に、もうプレートがある（装置から、記録にないプレートの指示が来た）。届けるのを止める。
        // AGV を割り当てたあとでも取りやめる（積んでいれば、積んだまま止まったプレートとして、ほかの置き場所へ届けるか、ステーションへ返す）
        foreach (var blocked in consumables.BlockedPlateDeliveries())
        {
            if (blocked.Delivery is not PlateDeliveryRequested { Transport: var transport } || !_trips.PlateTrips.Any(t => t.Transport == transport))
            {
                continue; // もう取りやめた（積んだまま止まっている、など）
            }

            if (await CancelBeforeAssignmentAsync(transport, cancellationToken).ConfigureAwait(false))
            {
                _trips.ForgetPlateTrip(transport);
                consumables.NotePlateDeliveryCanceled(blocked.Id);
            }
            else
            {
                await dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false); // 取りやめの知らせを受けて、後始末をする
            }
        }
    }

    /// <summary>
    /// 頼んだあとで置き場所の設定が変わったプレートのうち、できたものの届け先を決め直す（新しいプレートを頼む前に行う）。
    /// 載っているものと同じ設定で空いている置き場所のうち、行けるところを、プレートを頼む順で選んで届け先にする。
    /// なければ、ステーションに置いたまま頼みを終える（もとの置き場所は、新しい設定でまた頼む）。ステーションへの頼みは、取り消さない。
    /// </summary>
    private async Task SettleChangedPlatesAsync(PlateCarrier plateCarrier, DistanceCache distances, CancellationToken cancellationToken)
    {
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            return;
        }

        foreach (var plate in consumables.PlatesToDeliver().Where(p => p.Stage == PlateRequestStage.Made && !consumables.PlateMatchesSetting(p.Id)))
        {
            var source = consumables.StationEndpoint(plate.Station);
            var destinations = consumables.PlateDestinationsFor(plate.Id);
            var reachable = await ReachableDevicesAsync(DistanceStart.FromPanel(source.Panel, carrier), destinations, distances, cancellationToken).ConfigureAwait(false);
            var chosen = PlatePlanner.ChooseDestination(destinations, reachable.Contains);
            if (chosen is null)
            {
                consumables.ReleaseMadePlate(plate.Id);
            }
            else
            {
                consumables.RedirectPlate(plate.Id, chosen.Device, chosen.Place);
            }
        }
    }

    /// <summary>作れると応答があったか、できたプレートは、置き場所の優先度と必要時刻で、届ける搬送の頼みを作る（頼むのは、判断の終わりにまとめて）。</summary>
    private async Task<IReadOnlyList<PlannedRequest>> PlanPlateDeliveriesAsync(PlateCarrier plateCarrier, CancellationToken cancellationToken)
    {
        var requests = new List<PlannedRequest>();
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in consumables.PlatesToDeliver())
            {
                await consumables.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return requests;
        }

        foreach (var plate in consumables.PlatesToDeliver())
        {
            if (!consumables.PlateMatchesSetting(plate.Id))
            {
                continue; // 頼んだあとで、置き場所の設定が変わった。できるまで待つ（できたら、SettleChangedPlatesAsync が届け先を決め直す）
            }

            var source = consumables.StationEndpoint(plate.Station);
            var destination = consumables.DeviceEndpoint(plate.Device);
            requests.Add(new PlannedRequest(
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
                    _trips.NotePlateRequested(id, plate.Id);
                    consumables.NotePlateDeliveryRequested(plate.Id, id);
                }));
        }

        return requests;
    }

    /// <summary>
    /// プレートの要る置き場所のプレートを、優先度の順（同じなら必要時刻の順）に、作れるステーションのうち選び方で選んだところへ頼む（同じ装置のぶんはまとめて）。
    /// どこでも作れなければ、1回知らせる。プレートを運ぶキャリアの種類を決めていなければ、頼まない。
    /// 「確かめてください」の置き場所は、人が解くまで頼まず、待っていることを知らせる（2026-12-11 に決定）。
    /// </summary>
    private async Task RequestPlatesAsync(PlateCarrier plateCarrier, DistanceCache distances, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        foreach (var (device, place) in consumables.PlatePlacesAwaitingCheck())
        {
            await consumables.NotifyPlateWaitingAsync(device, place, PlateWaitReason.PlaceNeedsCheck, cancellationToken).ConfigureAwait(false);
        }

        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            foreach (var waiting in consumables.PlateNeeds())
            {
                await consumables.NotifyPlateWaitingAsync(waiting.Device, waiting.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        var rule = consumables.StationSelection;
        var plan = new List<(StationSerialNumber Station, PlateNeed Need)>();
        var reasons = new Dictionary<(StationSerialNumber Station, DeviceSerialNumber Device, int Place), string>();
        foreach (var need in PlateRequestOrder.Sort(consumables.PlateNeeds()))
        {
            var candidates = consumables.PlateStationCandidates(need);
            if (candidates.Count == 0)
            {
                await consumables.NotifyPlateShortageAsync(need, consumables.PlateLackOf(need), outbox, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var measured = new List<(PlateStationCandidate Candidate, int? Distance)>();
            var needPanel = consumables.DeviceEndpoint(need.Device).Panel;
            await distances.PrefetchAsync(
                candidates.Select(c => new DistanceRequest(DistanceStart.FromPanel(consumables.StationEndpoint(c.Station).Panel, carrier), needPanel)), cancellationToken).ConfigureAwait(false);
            foreach (var candidate in candidates)
            {
                measured.Add((candidate, await distances.GetAsync(
                    DistanceStart.FromPanel(consumables.StationEndpoint(candidate.Station).Panel, carrier), consumables.DeviceEndpoint(need.Device).Panel, cancellationToken).ConfigureAwait(false)));
            }

            if (PlatePlanner.ChooseMakingStation(rule, measured) is { } chosen)
            {
                plan.Add((chosen.Station, need));
                reasons[(chosen.Station, need.Device, need.Place)] = chosen.Reason;
            }
        }

        foreach (var group in plan.GroupBy(p => (p.Station, p.Need.Device)))
        {
            foreach (var request in await consumables.RequestPlatesAsync(group.Key.Station, [.. group.Select(p => p.Need)], outbox, cancellationToken).ConfigureAwait(false))
            {
                // 頼めたものだけ、選んだわけを残す（頼んでから作れなくなったものは、頼んでいない）
                if (consumables.TryGetPlateRequest(request, out var record) && reasons.TryGetValue((group.Key.Station, record.Device, record.Place), out var reason))
                {
                    await DecidedAsync(
                        CorrelationIds.Of("plate", request),
                        Text($"プレート {request}：{record.Device} の置き場所{record.Place} のプレートを {group.Key.Station} に頼む"),
                        reason,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>
    /// 配車から、割り当てたあとの搬送を取りやめたと知らされた。消耗品の搬送でなければ扱わない。
    /// 予約を解き、ものを積んだまま止まったなら、その AGV を覚えて、判断をやり直す（停止中はやり直さない）。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        if (canceled.Requester != ConsumablesTransports.Requester)
        {
            return;
        }

        await LockedAsync(async work =>
        {
            var cancellation = _trips.Cancel(canceled.Transport, canceled.Loaded);
            consumables.ReleaseReservations(cancellation.Released);

            if (canceled.CargoLost)
            {
                // 受け渡しの途中で中断した：判断し直す前に、その受け渡しのものを所在不明にしてもらう（消耗品の管理の購読と、どちらが先に届いても同じ結果にするため）。
                // システムからは、また届けにも回収にも行かない（docs/domain/consumables.md「ステーション」の、回収の途中で中断したとき。装置の指示か人の確認を待つ）
                await consumables.AbandonTransferAsync(canceled.Transport, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // プレートを積む前に取りやめたら、また頼む。積んだあとなら、積んだまま待つ（plan.md PL-3d）
                if (cancellation.PlateToRedeliver is { } plate)
                {
                    consumables.NotePlateDeliveryCanceled(plate);
                }

                // プレートを回収する搬送を、積む前に取りやめたら、また頼む。積んだあとなら、積んだものをステーションへ返す
                if (cancellation.PlateRecoveryToRetry is { } recovery)
                {
                    consumables.NotePlateRecoveryCanceled(recovery.Device, recovery.Place);
                }
            }

            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 配車から、割り当て前の搬送を取りやめたと知らされた（画面で取りやめた、など。AGV は、まだ積んでいない）。消耗品の搬送でなければ扱わない。
    /// 頼んだ搬送の覚えを消して予約を解き、判断をやり直す（割り当てたあとに、何も積まずに取りやめたときと同じ。停止中はやり直さない）。
    /// この窓口が取りやめを頼んで、もう覚えを消した搬送と、同じ知らせがもう一度届いたときは、何もしない。
    /// </summary>
    internal async Task OnTransportCanceledBeforeAssignmentAsync(TransportCanceledBeforeAssignment canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != ConsumablesTransports.Requester)
        {
            return;
        }

        await LockedAsync(async work =>
        {
            if (!_trips.Knows(canceled.Transport))
            {
                return;
            }

            var cancellation = _trips.Cancel(canceled.Transport, loaded: false);
            consumables.ReleaseReservations(cancellation.Released);

            // プレートを届ける搬送と、プレートを回収する搬送は、また頼む（積む前に取りやめたときと同じ）
            if (cancellation.PlateToRedeliver is { } plate)
            {
                consumables.NotePlateDeliveryCanceled(plate);
            }

            if (cancellation.PlateRecoveryToRetry is { } recovery)
            {
                consumables.NotePlateRecoveryCanceled(recovery.Device, recovery.Place);
            }

            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// ロックを取って処理し、ロックを外してから、処理の中でためた外部への通信を送る（ロックを持ったまま通信を待たないため）。
    /// 処理が途中で失敗しても、ためた通信は送る（消耗品の管理は、もう頼んだものとして状態を進めているため）。
    /// 届ける往復は、そのあとでステーションに出す消耗品を頼み、返るのを待って（決まった時間まで）、もう一度ロックを取ってから、
    /// 返った ID に予約を付けて搬送を頼む（docs/domain/dispatching.md「搬送の優先度」）。
    /// </summary>
    private async Task<T> LockedAsync<T>(Func<PlanningWork, Task<T>> work, CancellationToken cancellationToken)
    {
        var planning = new PlanningWork();
        T result;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                result = await work(planning).ConfigureAwait(false);
            }
            finally
            {
                ReleaseGate();
            }
        }
        catch
        {
            // 処理が途中で失敗しても、ためた通信は送り、頼んでいる途中の往復は忘れる（次の判断で、また頼む）
            await planning.Outbox.SendAsync(cancellationToken).ConfigureAwait(false);
            await ForgetPicksAsync(planning.Picks).ConfigureAwait(false);
            throw;
        }

        // 外部への通信と、ステーションに出す消耗品を頼むのは、どちらも待つことがあるので、並べて行う
        await Task.WhenAll(planning.Outbox.SendAsync(cancellationToken), CompletePicksAsync(planning.Picks, cancellationToken)).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc cref="LockedAsync{T}(Func{PlanningWork, Task{T}}, CancellationToken)"/>
    private async Task LockedAsync(Func<PlanningWork, Task> work, CancellationToken cancellationToken) =>
        await LockedAsync(async planning =>
        {
            await work(planning).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 届ける往復ごとに、順に、ステーションに出す消耗品を頼み（ロックの外で）、返ったらロックを取って、返った届けられる ID で搬送を頼む
    /// （先の往復に予約を付けてから、次の往復を頼む。同じものを2つの往復に入れないため）。届けられるものがなかった往復は、この回は頼まない（次の判断で、また頼む）。
    /// </summary>
    private async Task CompletePicksAsync(IReadOnlyList<PendingPick> picks, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var pick in picks)
            {
                var result = await consumables.PickAtStationAsync(pick.Trip.Station, pick.Trip.Device, pick.Trip.PickOrder, cancellationToken).ConfigureAwait(false);
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    _pendingPicks.Remove(pick);
                    await RequestPickedAsync(pick.Trip, result, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    ReleaseGate();
                }
            }
        }
        finally
        {
            // 途中で失敗しても、頼んでいる途中の往復は残さない（次の判断で、また頼む）
            await ForgetPicksAsync(picks).ConfigureAwait(false);
        }
    }

    /// <summary>頼んでいる途中の往復を忘れる。</summary>
    private async Task ForgetPicksAsync(IReadOnlyList<PendingPick> picks)
    {
        if (picks.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _pendingPicks.RemoveAll(picks.Contains);
        ReleaseGate();
    }

    /// <summary>
    /// ステーションが返した、届けられる消耗品で搬送を頼む（ロックの中で呼ぶ）。予約を付ける前に、消耗品の管理が確かめ直す
    /// （返ったあとに、ほかの往復が予約を付けたなどで届けられなくなった品種は、この回は届けず、知らせる。基本の原則5）。
    /// </summary>
    private async Task RequestPickedAsync(Trip planned, StationPickResult picked, CancellationToken cancellationToken)
    {
        if (picked.Picked.Count == 0)
        {
            return;
        }

        var reserved = await consumables.ReservePickedAsync(planned.Station, planned.Device, planned.PickOrder, picked.Picked, cancellationToken).ConfigureAwait(false);
        var result = new StationPickResult(reserved.Picked, [.. picked.Refused, .. reserved.Refused]);
        if (result.Picked.Count == 0)
        {
            return;
        }

        var designated = planned.Designated.Where(result.Picked.Contains).ToArray();
        var refused = result.Refused.Count == 0
            ? string.Empty
            : Text($"。{string.Join("、", result.Refused.Select(v => v.Value))} は、ステーションが届けられるものを返さなかったので、この回は届けない");
        var trip = planned with
        {
            Cargo = result.Picked,
            Designated = designated,
            Method = designated.Length > 0 ? TransportMethod.OneTimeKanban : TransportMethod.Kanban,
            Reason = Text($"{planned.Reason}。出す消耗品はステーションが選んだ{refused}"),
        };
        await RequestAsync([RequestOf(trip)], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 配車から、搬送が完了したと知らされた。消耗品の搬送でなければ扱わない。
    /// </summary>
    internal async Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken)
    {
        if (completed.Requester != ConsumablesTransports.Requester)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _trips.Complete(completed.Transport);
        }
        finally
        {
            ReleaseGate();
        }
    }

    /// <summary>
    /// 割り当て前の要求を取りやめ、予約を解く（ステーションが ID を返した届ける要求は除く）。割り当てたあとのものは、そのまま運ぶ（まるごと要らなくなったものは、別に取りやめる）。
    /// </summary>
    private async Task CancelWaitingAsync(CancellationToken cancellationToken)
    {
        // ステーションが ID を返した届ける要求は、出し直さない（同じ不足で、ステーションへ何度も頼まないため。基本の原則3）。
        // 要らなくなったときだけ、CancelUnneededAsync で取りやめる
        foreach (var (id, trip) in _trips.Requests.Where(r => r.Trip.Kind != TripKind.Delivery))
        {
            if (await CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                consumables.ReleaseReservations(trip.Cargo);
                _trips.ForgetRequest(id);
            }
        }

        foreach (var (id, carried) in _trips.CarriedTrips)
        {
            if (await CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                consumables.ReleaseReservations(carried.Cargo);
                _trips.ForgetCarriedTrip(id);
            }
        }
    }

    /// <summary>
    /// 割り当て済みの要求が、まるごと要らなくなっていたら取りやめる（取りやめの知らせを受けて、予約を解いて判断をやり直す）。
    /// 届ける要求は、運んでいるどの品種も、その装置で不足していないとき（その要求のぶんは数えずに判断する）。
    /// 回収する要求は、運んでいるどの消耗品も回収が要らなくなったとき。積み込んだあとの回収は、ステーションへ運んでいる途中なので取りやめない。
    /// </summary>
    private async Task CancelUnneededAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, trip) in _trips.Requests)
        {
            // 積み込んだあとの回収と、装置で降ろし終えた届ける要求は、取りやめない（UnneededRequests.Check）
            if (!IsUnneeded(trip.Kind, trip.Device, trip.Cargo, checkStage: true))
            {
                continue;
            }

            // 割り当て前（出し直さずに残した届ける要求）なら、取りやめの知らせは来ないので、ここで予約を解いて忘れる
            if (await CancelBeforeAssignmentAsync(id, cancellationToken).ConfigureAwait(false))
            {
                consumables.ReleaseReservations(trip.Cargo);
                _trips.ForgetRequest(id);
            }
            else
            {
                await dispatching.CancelAsync(id, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var (id, carried) in _trips.CarriedTrips)
        {
            if (carried.Destination is CarriedDestination.Deliver { Device: var device } && IsUnneeded(TripKind.Delivery, device, carried.Cargo, checkStage: false))
            {
                await dispatching.CancelAsync(id, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// その要求が、まるごと要らなくなったか（<see cref="UnneededRequests"/>）。判断に要る様子（その要求のぶんの予約を外した判断と、運ぶものの所在と品種）は、
    /// 消耗品の管理から1回で写す（予約を解いて付け直すあいだに、予約のない在庫がほかから見えないように）。
    /// </summary>
    /// <param name="checkStage">積み込んだあとの回収と、降ろし終えた届ける要求を、取りやめないものとするか（<see cref="UnneededRequests.Check"/>）。</param>
    private bool IsUnneeded(TripKind kind, DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo, bool checkStage)
    {
        var view = consumables.EvaluateWithoutRequest(device, cargo);
        RequestCargoState StateOf(ConsumableId id) => view.Cargo.First(c => c.Id == id);
        if (checkStage && UnneededRequests.Check(kind, cargo, id => StateOf(id).Location) != RequestCheck.Evaluate)
        {
            return false;
        }

        return !UnneededRequests.IsStillNeeded(kind, cargo, view.Needs, id => StateOf(id).Variety);
    }

    /// <summary>
    /// 積んだまま止まっている AGV のものの行き先を決める。届けられるものが装置で必要なら、不足の必要時刻が一番早い装置にだけ、
    /// 必要なものを届ける（残りがあれば、届けたあとに返す）。必要な装置がなければ、すぐにステーションへ返す。
    /// </summary>
    private async Task PlanCarriedAsync(PlateCarrier plateCarrier, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var loadedBy in _trips.Held)
        {
            if (_trips.HasCarriedTripFor(loadedBy))
            {
                continue; // 割り当て済みの要求がある
            }

            if (consumables.TryGetPlateLoadedBy(loadedBy, out var plate))
            {
                await PlanHeldPlateAsync(plateCarrier, loadedBy, plate, now, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var carried = consumables.GetCarried(loadedBy).Where(c => c.ReservedFor is NoDeviceTarget).ToArray();
            if (carried.Length == 0)
            {
                _trips.ReleaseHeld(loadedBy);
                continue;
            }

            // 前の AGV のぶんの予約で変わるので、AGV ごとに写す
            var snapshot = consumables.ReadPlanningSnapshot();
            var shortages = new List<Shortage>();
            var freeSlots = new Dictionary<DeviceSerialNumber, int>();
            foreach (var view in snapshot.Devices)
            {
                freeSlots[view.Device] = view.Needs.FreeSlots;
                shortages.AddRange(ShortagesOf(view, snapshot, now));
            }

            var decision = CarriedPlanner.Decide(carried, shortages, freeSlots);
            if (decision is CarriedDecision.ReturnAll)
            {
                // 返す先の候補は、積んでいるものの種類をすべて扱うステーション（種類のわからないものは、候補を狭めない）。
                // そのうち、積んでいるものをいちばん多く出したステーション。同じ数なら AGV から近いほう。出したステーションが候補になければ、AGV から一番近いところ。
                // 運ぶのは積んでいる AGV なので、距離はその AGV で測る（消耗品の種類がわからなくても、キャリアの種類を推し量らない）
                var kinds = consumables.KindsOf([.. carried.Select(c => c.Id)]).Distinct().ToArray();
                var handling = StationsHandlingAll(kinds, snapshot);
                if (kinds.Length > 0 && handling.Count == 0)
                {
                    // 積んでいる種類（1種類でも）をすべて扱うステーションがないので、積んだまま待つ（2026-12-10 に推奨で決定）
                    await consumables.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.NoStationForAllKinds, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var station = await CarriedReturnStationAsync(
                    [.. carried.Select(c => snapshot.OriginOf(c.Id))],
                    handling,
                    snapshot,
                    DistanceStart.FromAgvHolding(loadedBy),
                    new DistanceCache(dispatching),
                    cancellationToken).ConfigureAwait(false);
                if (station is null)
                {
                    // 行けるステーションがないので、積んだまま待つ
                    await consumables.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.ReturnStationUnreachable, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (await RequestCarriedAsync(new CarriedTrip(loadedBy, carried.Select(c => c.Id).ToArray(), CarriedDestination.Return), snapshot.StationEndpoint(station.Station), now, cancellationToken).ConfigureAwait(false)
                    is not AgvTransportRequestResult.Requested { Transport: var returned })
                {
                    // どこで止まるかわからないと、配車が断った。積んだまま待つ（わかったら、次の判断で頼む）
                    await consumables.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await DecidedAsync(
                    CorrelationIds.Of("transport", returned),
                    Text($"搬送 #{returned}：搬送 #{loadedBy} で積んだまま止まった {carried.Length}個を {station.Station} へ返す"),
                    station.Reason,
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (decision is not CarriedDecision.DeliverTo deliver)
            {
                throw new InvalidOperationException($"知らない行き先の決め方です（{decision}）。");
            }

            consumables.ReserveForDelivery(deliver.Device, deliver.Picks);
            var trip = new CarriedTrip(loadedBy, deliver.Picks, new CarriedDestination.Deliver(deliver.Device, deliver.CargoRemains));
            if (await RequestCarriedAsync(trip, snapshot.Devices.Single(d => d.Device == deliver.Device).Endpoint, deliver.NeededBy, cancellationToken).ConfigureAwait(false) is not AgvTransportRequestResult.Requested)
            {
                // どこで止まるかわからないと、配車が断った。届ける予約を戻して、積んだまま待つ（わかったら、次の判断で頼む）
                consumables.ReleaseReservations(deliver.Picks);
                await consumables.NotifyTransportWaitingAsync([.. carried.Select(c => c.Id)], TransportWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// プレートを積んだまま止まっている AGV の行き先を決める（プレートは丸ごと交換なので、一部だけ届けることはしない）。
    /// 載っている現物と同じ設定で空いている置き場所のうち、行けるところを、プレートを頼む順で1つ選んで届ける。
    /// なければ、出したステーションへ返す。ステーションにも行けなければ、積んだまま待つ。プレートを運ぶキャリアの種類を決めていなければ、何もしない。
    /// </summary>
    private async Task PlanHeldPlateAsync(PlateCarrier plateCarrier, TransportId loadedBy, PlateRequestRecord plate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (plateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            await consumables.NotifyPlateWaitingAsync(plate.Device, plate.Place, PlateWaitReason.CarrierNotSet, cancellationToken).ConfigureAwait(false);
            return;
        }

        var distances = new DistanceCache(dispatching);
        var from = DistanceStart.FromAgvHolding(loadedBy);
        string[] cargo = [PlateCargo.Of(plate.Id)];
        var destinations = consumables.PlateDestinationsFor(plate.Id);
        var reachable = await ReachableDevicesAsync(from, destinations, distances, cancellationToken).ConfigureAwait(false);
        var station = consumables.StationEndpoint(plate.Station);
        var stationReachable = await distances.GetAsync(from, station.Panel, cancellationToken).ConfigureAwait(false) is not null;
        switch (PlatePlanner.DecideHeld(destinations, reachable.Contains, stationReachable))
        {
            case HeldPlateDecision.DeliverTo { Destination: var destination }:
                consumables.RedirectPlate(plate.Id, destination.Device, destination.Place);
                await WaitIfRefusedAsync(await RequestCarriedAsync(
                    new CarriedTrip(loadedBy, plate.Made, new CarriedDestination.Deliver(destination.Device, CargoRemains: false)),
                    consumables.DeviceEndpoint(destination.Device),
                    destination.NeededBy,
                    cancellationToken,
                    cargo).ConfigureAwait(false)).ConfigureAwait(false);
                return;
            case HeldPlateDecision.ReturnToStation:
                await WaitIfRefusedAsync(await RequestCarriedAsync(new CarriedTrip(loadedBy, plate.Made, CarriedDestination.Return), station, now, cancellationToken, cargo).ConfigureAwait(false)).ConfigureAwait(false);
                return;
            case HeldPlateDecision.Wait { Reason: var reason }:
                // 行けるようになるまで、積んだまま待つ。待っていることは知らせる
                await consumables.NotifyPlateWaitingAsync(plate.Device, plate.Place, reason, cancellationToken).ConfigureAwait(false);
                return;
            case var other:
                throw new InvalidOperationException($"知らない積んだままのプレートの行き先です（{other}）。");
        }

        // どこで止まるかわからないと、配車が断った。積んだまま待つ（わかったら、次の判断で頼む）。待っていることは知らせる
        async Task WaitIfRefusedAsync(AgvTransportRequestResult result)
        {
            if (result is not AgvTransportRequestResult.Requested)
            {
                await consumables.NotifyPlateWaitingAsync(plate.Device, plate.Place, PlateWaitReason.HoldingAgvStopUnknown, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>届け先にできる置き場所のうち、そこから行ける装置（届け先を選ぶのは <see cref="PlatePlanner"/>）。</summary>
    private async Task<IReadOnlySet<DeviceSerialNumber>> ReachableDevicesAsync(
        DistanceStart from, IReadOnlyList<PlateDestination> destinations, DistanceCache distances, CancellationToken cancellationToken)
    {
        var reachable = new HashSet<DeviceSerialNumber>();
        await distances.PrefetchAsync(from, destinations.Select(d => consumables.DeviceEndpoint(d.Device).Panel), cancellationToken).ConfigureAwait(false);
        foreach (var device in destinations.Select(d => d.Device).Distinct())
        {
            if (await distances.GetAsync(from, consumables.DeviceEndpoint(device).Panel, cancellationToken).ConfigureAwait(false) is not null)
            {
                reachable.Add(device);
            }
        }

        return reachable;
    }

    /// <param name="cargoRefs">配車に渡す、運ぶものの参照。省略したら、消耗品の ID。プレートなら、プレートの参照。</param>
    /// <returns>配車が受け付けたか（受け付けたら、頼んだ往復として覚える）。断られたら、何も覚えない（呼ぶ側が、わけを知らせて待つ）。</returns>
    private async Task<AgvTransportRequestResult> RequestCarriedAsync(
        CarriedTrip trip, TransferEndpoint destination, DateTimeOffset neededBy, CancellationToken cancellationToken, IReadOnlyList<string>? cargoRefs = null)
    {
        var result = await dispatching.RequestTransportFromAgvAsync(
            new AgvTransportOrder(ConsumablesTransports.Requester, cargoRefs ?? trip.Cargo.Select(c => c.Value).ToArray(), trip.LoadedBy, destination.Panel, destination.Endpoint, TransportPriority.First, neededBy)
            {
                CargoRemains = trip.CargoRemains,
            },
            cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case AgvTransportRequestResult.Requested { Transport: var id }:
                _trips.NoteRequested(id, trip);
                break;
            case AgvTransportRequestResult.Refused:
                break;
            default:
                throw new InvalidOperationException($"知らない、AGV 自身を搬送元にした搬送の頼みの結果です（{result}）。");
        }

        return result;
    }

    private Shortage[] ShortagesOf(DevicePlanningView view, PlanningSnapshot snapshot, DateTimeOffset now)
    {
        var device = view.Device;
        _clock.KeepShortages(device, view.Needs.Shortages.Keys);

        // ステーションに出す消耗品を頼んでいる途中の往復のぶんは、もう手当てしたものとして引く
        return PendingPicks.Remaining(device, view.Needs.Shortages, _pendingPicks.Select(p => p.Trip))
            .Where(pair => CarriedByAgv(snapshot.KindOf(pair.Key), snapshot))
            .Select(pair => new Shortage(
                device,
                pair.Key,
                pair.Value,
                _clock.ShortageSince(device, pair.Key, now),
                LoadOf(snapshot.KindOf(pair.Key), snapshot)) { Priority = TransportPriorities.Of(view.PriorityOf(pair.Key)) })
            .ToArray();
    }

    /// <summary>専用 AGV 搬送の消耗品の種類か（プレート搬送は、プレートごと届ける）。</summary>
    private static bool CarriedByAgv(ConsumableKind kind, PlanningSnapshot snapshot) => Carriages.IsCarriedByAgv(snapshot.SettingsOf(kind));

    /// <summary>
    /// その消耗品の種類を運ぶキャリアの種類。プレート搬送なら、プレートを運ぶキャリアの種類（決めていなければ null）。
    /// </summary>
    private CarrierTypeId? CarrierOf(ConsumableKind kind) => consumables.SettingsOf(kind).Carriage switch
    {
        CarrierCarriage carriage => carriage.Carrier,
        PlateCarriage => consumables.PlateCarrier is PlateCarrierSet { Carrier: var plateCarrier } ? plateCarrier : null,
        var other => throw new InvalidOperationException($"知らない運ぶものの設定です（{other}）。"),
    };

    /// <summary>専用 AGV 搬送の消耗品の種類の、キャリアの設定。</summary>
    private static CarrierLoad LoadOf(ConsumableKind kind, PlanningSnapshot snapshot) => Carriages.LoadOf(snapshot.SettingsOf(kind));

    /// <summary>配車に出す頼み1件と、その前後にすること。</summary>
    /// <param name="Order">配車への頼み。</param>
    /// <param name="Note">受け付けられたら、番号と一緒に覚える。</param>
    private sealed record PlannedRequest(TransportOrder Order, Action<TransportId> Note)
    {
        /// <summary>頼む前に付ける予約（なければ null）。</summary>
        public Action? Reserve { get; init; }

        /// <summary>予約するもの（頼めなかったら、予約を戻す）。</summary>
        public IReadOnlyList<ConsumableId> Reserved { get; init; } = [];

        /// <summary>そう選んだわけ（残さないなら null）。</summary>
        public RequestDecision? Decision { get; init; }
    }

    /// <summary>頼んだものと、そう選んだわけ（ログに出す）。</summary>
    private sealed record RequestDecision(string What, string Reason);

    /// <summary>消耗品をキャリアで運ぶ往復の頼み。</summary>
    private PlannedRequest RequestOf(Trip trip)
    {
        var deviceEnd = consumables.DeviceEndpoint(trip.Device);
        var stationEnd = consumables.StationEndpoint(trip.Station);
        var delivery = trip.Kind == TripKind.Delivery;
        var (source, destination) = delivery ? (stationEnd, deviceEnd) : (deviceEnd, stationEnd);
        return new PlannedRequest(
            new TransportOrder(
                ConsumablesTransports.Requester,
                trip.Cargo.Select(c => c.Value).ToArray(),
                source.Panel,
                source.Endpoint,
                destination.Panel,
                destination.Endpoint,
                trip.Load.Carriage.Carrier,
                trip.Priority,
                trip.NeededBy),
            id => _trips.NoteRequested(id, trip))
        {
            Reserve = delivery ? () => consumables.ReserveForDelivery(trip.Device, trip.Cargo) : () => consumables.ReserveForRecovery(trip.Cargo),
            Reserved = trip.Cargo,
            Decision = new RequestDecision(Text($"{source.Endpoint} から {destination.Endpoint} へ {trip.Cargo.Count}個を{(delivery ? "届ける" : "回収する")}"), trip.Reason),
        };
    }

    /// <summary>
    /// 要求を、まとめて1回で出す。消耗品を予約してから、配車に頼む。配車は、全部を受け付けるか、どれも受け付けない。
    /// 配車に頼めなかったら（例外）、束の全部の予約を戻してから、例外をそのまま返す（ワークの搬送計画と同じ。次の判断で、また頼む）。
    /// </summary>
    private async Task RequestAsync(IReadOnlyList<PlannedRequest> requests, CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return;
        }

        IReadOnlyList<TransportId> ids;
        try
        {
            foreach (var request in requests)
            {
                request.Reserve?.Invoke();
            }

            ids = await dispatching.RequestTransportsAsync([.. requests.Select(r => r.Order)], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 予約を残せなかったか、配車が受け付けていない（受け付けたあとの割り当ての失敗は、配車が成功として返す）。
            // 予約を戻して（ステーションに出す ID を頼んだときに付けた予約も）、例外はそのまま返す（推奨で決定。2026-12-21）
            consumables.ReleaseReservations([.. requests.SelectMany(r => r.Reserved)]);
            throw;
        }

        // 知らせを出す前に、受け付けられた番号を全部覚える
        foreach (var (request, id) in requests.Zip(ids))
        {
            request.Note(id);
        }

        foreach (var (request, id) in requests.Zip(ids))
        {
            if (request.Decision is { } decision)
            {
                await DecidedAsync(CorrelationIds.Of("transport", id), Text($"搬送 #{id}：{decision.What}"), decision.Reason, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>頼んだものと、そう選んだわけを残す（ログに出すだけ）。</summary>
    private Task DecidedAsync(string correlationId, string decision, string reason, CancellationToken cancellationToken) =>
        publisher.PublishAsync(new PlanningDecided(EventMetadata.CreateRoot(correlationId, timeProvider), decision, reason), cancellationToken);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 返すものの消耗品の種類を、すべて扱うステーション（<see cref="StationChooser.HandlingAll"/>）。種類がわからなければ、どのステーションも候補にする。
    /// </summary>
    private static IReadOnlyList<StationSerialNumber> StationsHandlingAll(IReadOnlyCollection<ConsumableKind> kinds, PlanningSnapshot snapshot) =>
        StationChooser.HandlingAll(kinds, snapshot.Stations, snapshot.StationsHandling);

    /// <summary>
    /// 回収したものを返すステーション（<see cref="StationChooser.ReturnTo"/>）。候補は <paramref name="handling"/> のうちから選ぶ。
    /// </summary>
    private static async Task<StationChoice?> ReturnStationAsync(
        ConsumableId consumable, IReadOnlyList<StationSerialNumber> handling, DistanceStart from, PlanningSnapshot snapshot, DistanceCache distances, CancellationToken cancellationToken)
    {
        var distance = new Dictionary<StationSerialNumber, int?>();
        await distances.PrefetchAsync(from, handling.Select(station => snapshot.StationEndpoint(station).Panel), cancellationToken).ConfigureAwait(false);
        foreach (var station in handling)
        {
            distance[station] = await distances.GetAsync(from, snapshot.StationEndpoint(station).Panel, cancellationToken).ConfigureAwait(false);
        }

        return StationChooser.ReturnTo(snapshot.OriginOf(consumable), handling, station => distance.GetValueOrDefault(station));
    }

    /// <summary>積んだまま止まった AGV のものを返すステーションを選ぶ（<see cref="StationChooser.ReturnCarriedTo"/>）。</summary>
    private static async Task<StationChoice?> CarriedReturnStationAsync(
        IReadOnlyCollection<ConsumableOrigin> origins, IReadOnlyList<StationSerialNumber> handling, PlanningSnapshot snapshot, DistanceStart from, DistanceCache distances, CancellationToken cancellationToken)
    {
        var distance = new Dictionary<StationSerialNumber, int?>();
        await distances.PrefetchAsync(from, handling.Select(station => snapshot.StationEndpoint(station).Panel), cancellationToken).ConfigureAwait(false);
        foreach (var station in handling)
        {
            distance[station] = await distances.GetAsync(from, snapshot.StationEndpoint(station).Panel, cancellationToken).ConfigureAwait(false);
        }

        return StationChooser.ReturnCarriedTo(origins, handling, station => distance.GetValueOrDefault(station));
    }

    /// <summary>1回の判断のあいだ、同じ組の経路の距離を何度も配車に聞かない。まとめて聞けるものは、先に1回で聞く（R17。もと #94）。</summary>
    private sealed class DistanceCache(IDispatchingService dispatching)
    {
        private readonly Dictionary<(DistanceStart From, PanelId To), int?> _known = [];

        /// <summary>まだ聞いていない組を、まとめて1回で配車に聞いて覚える。</summary>
        public async Task PrefetchAsync(IEnumerable<DistanceRequest> queries, CancellationToken cancellationToken)
        {
            var missing = queries.DistinctBy(q => (q.From, q.To)).Where(q => !_known.ContainsKey((q.From, q.To))).ToArray();
            if (missing.Length == 0)
            {
                return;
            }

            var answers = await dispatching.EstimateDistancesAsync(missing, cancellationToken).ConfigureAwait(false);
            if (answers.Count != missing.Length)
            {
                throw new InvalidOperationException($"距離を {missing.Length}件頼んだのに、{answers.Count}件の答えが返りました。");
            }

            foreach (var (query, answer) in missing.Zip(answers))
            {
                _known[(query.From, query.To)] = MillimetersOf(answer);
            }
        }

        /// <summary>1つの始まりから、いくつものパネルへの距離を、まとめて聞いて覚える。</summary>
        public Task PrefetchAsync(DistanceStart from, IEnumerable<PanelId> destinations, CancellationToken cancellationToken) =>
            PrefetchAsync(destinations.Select(to => new DistanceRequest(from, to)), cancellationToken);

        private static int? MillimetersOf(TravelDistance distance) => distance switch
        {
            ReachableDistance reachable => reachable.Millimeters,
            UnreachableDistance => null,
            var other => throw new InvalidOperationException($"知らない距離の見積もりです（{other}）。"),
        };

        /// <returns>経路の距離（mm）。行けなければ null。</returns>
        public async Task<int?> GetAsync(DistanceStart from, PanelId to, CancellationToken cancellationToken)
        {
            if (!_known.TryGetValue((from, to), out var distance))
            {
                distance = MillimetersOf(await dispatching.EstimateDistanceAsync(from, to, cancellationToken).ConfigureAwait(false));
                _known[(from, to)] = distance;
            }

            return distance;
        }
    }
}
