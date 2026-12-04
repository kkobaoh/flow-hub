using FlowHub.Map.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Domain;
using FlowHub.ToolPlanning.Contracts;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// 消耗品の搬送計画の窓口。在庫が変わるたびに不足と回収の判断をやり直し、搬送の要求を配車に出す。
/// </summary>
/// <remarks>
/// やり直すときは、割り当て前の要求をいったん取りやめ、予約を解いてから判断し直して、要求を出し直す。
/// 不足を見つけた時刻と回収が必要だと判断した時刻は、続いているあいだ保つので、出し直しても必要時刻は変わらない。
/// </remarks>
public sealed class ToolPlanningService(
    ConsumablesService consumables,
    IDispatchingService dispatching,
    TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(DeviceId Device, VarietyId Variety), DateTimeOffset> _shortageSince = [];
    private readonly Dictionary<ConsumableId, DateTimeOffset> _recoverySince = [];

    /// <summary>出した要求のうち、まだ完了していないもの。</summary>
    private readonly Dictionary<TransportId, Trip> _requests = [];

    /// <summary>頼んだプレートを届ける搬送（搬送ごとの、頼んだプレートの番号）。</summary>
    private readonly Dictionary<TransportId, PlateRequestId> _plateTrips = [];

    /// <summary>積み込んだあとに取りやめて、ものを AGV に積んだまま止まっている搬送（AGV は配車が知っている）。</summary>
    private readonly HashSet<TransportId> _held = [];

    /// <summary>出した、AGV 自身を搬送元にした要求（届けるか返すか）のうち、まだ完了していないもの。</summary>
    private readonly Dictionary<TransportId, CarriedTrip> _carriedTrips = [];

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 出した搬送の要求のうち、まだ完了も取りやめもしていないものの中身（搬送の番号ごと。画面の搬送の一覧に出す）。
    /// </summary>
    /// <remarks>要求を写してからロックを外し、そのあとで消耗品の管理に品種を聞く（ロックの中からほかの集約を呼ばないため）。</remarks>
    public IReadOnlyDictionary<TransportId, TransportDescription> DescribeTransports()
    {
        _gate.Wait();
        (TransportId Id, TransportPurpose Purpose, TransportMethod Method, IReadOnlyList<ConsumableId> Cargo)[] trips;
        (TransportId Id, PlateRequestId Request)[] plates;
        try
        {
            trips =
            [
                .. _requests.Select(pair => (pair.Key, pair.Value.Kind == TripKind.Delivery ? TransportPurpose.Delivery : TransportPurpose.Recovery, pair.Value.Method, pair.Value.Cargo)),
                .. _carriedTrips.Select(pair => (pair.Key, pair.Value.Device is null ? TransportPurpose.ReturnFromAgv : TransportPurpose.DeliveryFromAgv, TransportMethod.OneTimeKanban, pair.Value.Cargo)),
            ];
            plates = [.. _plateTrips.Select(pair => (pair.Key, pair.Value))];
        }
        finally
        {
            _gate.Release();
        }

        var descriptions = trips.ToDictionary(t => t.Id, t => new TransportDescription(t.Purpose, t.Method, CountByVariety(t.Cargo), [.. t.Cargo]));
        foreach (var (id, request) in plates)
        {
            if (consumables.PlateRequest(request) is { } plate)
            {
                // できる前は、頼んだ中身で数える
                var cargo = plate.Stage == PlateRequestStage.Made
                    ? CountByVariety(plate.Made)
                    : [.. plate.Contents.Select(c => new CargoCount(ConsumableVariety.Of(c.Variety), c.Count))];
                var method = plate.Designated.Count > 0 ? TransportMethod.OneTimeKanban : TransportMethod.Kanban;
                descriptions[id] = new TransportDescription(TransportPurpose.Delivery, method, cargo, [.. plate.Made]);
            }
        }

        return descriptions;
    }

    /// <summary>品種ごとの数（品種の ID の順。わからないものは最後）。もう記録にない消耗品も、わからないものとして数える。</summary>
    private CargoCount[] CountByVariety(IReadOnlyList<ConsumableId> cargo) =>
        [.. cargo
            .Select(id => consumables.TryGetConsumable(id, out var view) ? view.Variety : null)
            .GroupBy(variety => variety)
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key?.Value, StringComparer.Ordinal)
            .Select(g => new CargoCount(g.Key is { } variety ? ConsumableVariety.Of(variety) : ConsumableVariety.Unknown, g.Count()))];

    /// <summary>
    /// 不足と回収の判断をやり直し、搬送の要求を出し直す。システムの運転状態が停止の間は、何もしない（スタートしたら判断する）。
    /// </summary>
    public async Task ReplanAsync(CancellationToken cancellationToken)
    {
        if (!dispatching.IsRunning)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 上位システムから、ステーションの消耗品の出庫を指示された。
    /// 届ける要求に入っていれば、割り当て前ならその要求を取りやめて予約を解き、出庫を頼んでから、残りを出し直す。
    /// 割り当て済みなら受け付けない。
    /// </summary>
    /// <returns>頼んだか。割り当て済みの要求に入っているか、ステーションにない消耗品なら、頼まずに断る。</returns>
    public async Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return ShipmentResult.InAssignedTransport;
            }

            var result = await consumables.RequestShipmentAsync(id, by, cancellationToken).ConfigureAwait(false);
            await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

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

    private async Task<ManualEntryResult> ChangeRecordAsync(ConsumableId id, Func<Task<ManualEntryResult>> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return ManualEntryResult.InAssignedTransport;
            }

            // 断られても、取りやめた要求は判断のやり直しで出し直す
            var result = await change().ConfigureAwait(false);
            await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// ユーザーが、装置へ届ける消耗品を指名した。指名を記録して、判断をやり直す。
    /// </summary>
    /// <returns>指名したか。指名できない消耗品なら、何も変えずに断る。</returns>
    public async Task<DesignationResult> DesignateAsync(DeviceId device, ConsumableId id, OperatorName by, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = consumables.Designate(device, id, by);
            if (result == DesignationResult.Designated)
            {
                await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// ユーザーが、指名を取り消した。届ける要求に入っていれば、割り当て前ならその要求を取りやめてから取り消し、判断をやり直す。
    /// </summary>
    /// <returns>取り消したか。割り当て済みの要求に入っていれば、取り消さずに断る。</returns>
    public async Task<DesignationCancelResult> CancelDesignationAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return DesignationCancelResult.InAssignedTransport;
            }

            consumables.CancelDesignation(id, by);
            await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
            return DesignationCancelResult.Canceled;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 消耗品が入っている要求を、割り当て前なら取りやめて予約を解く。
    /// </summary>
    /// <returns>入っている要求がないか、取りやめたら true。割り当て済みなら false。</returns>
    private async Task<bool> CancelRequestContainingAsync(ConsumableId id, CancellationToken cancellationToken)
    {
        if (_requests.FirstOrDefault(pair => pair.Value.Cargo.Contains(id)) is not { Value: not null } request)
        {
            return true;
        }

        if (!await dispatching.CancelTransportAsync(request.Key, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        consumables.ReleaseReservations(request.Value.Cargo);
        _requests.Remove(request.Key);
        return true;
    }

    private async Task ReplanCoreAsync(CancellationToken cancellationToken)
    {
        await CancelWaitingAsync(cancellationToken).ConfigureAwait(false);
        await CancelUnneededAsync(cancellationToken).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();

        // AGV が積んだまま止まっているものを、ステーションの在庫より先に使う
        await PlanCarriedAsync(now, cancellationToken).ConfigureAwait(false);

        var distances = new DistanceCache(dispatching);
        var shortages = new List<Shortage>();
        var recoveries = new List<Recovery>();
        var recovering = new List<ConsumableId>();
        var freeSlots = new Dictionary<DeviceId, int>();
        foreach (var device in consumables.Devices)
        {
            var needs = consumables.EvaluateDevice(device);
            freeSlots[device] = needs.FreeSlots;
            shortages.AddRange(ShortagesOf(device, needs, now));
            foreach (var item in needs.Recoveries.Where(item => CarriedByAgv(item.Kind)))
            {
                recovering.Add(item.Consumable);
                var load = LoadOf(item.Kind);
                var station = await ReturnStationAsync(item.Consumable, item.Kind, DistanceStart.FromPanel(consumables.DeviceEndpoint(device).Panel), load.Carriage.Carrier, distances, cancellationToken).ConfigureAwait(false);
                if (station is not null)
                {
                    recoveries.Add(new Recovery(device, item, Since(_recoverySince, item.Consumable, now), load, station) { Priority = RecoveryPriority(device, item) });
                }
            }
        }

        Forget(_recoverySince, recovering);

        // 届ける元の候補：その種類を扱うステーションから、不足している装置までの経路の距離
        var supply = new Dictionary<(StationId Station, DeviceId Device, ConsumableKind Kind), int?>();
        foreach (var shortage in shortages)
        {
            foreach (var station in consumables.StationsHandling(shortage.Load.Kind))
            {
                supply[(station, shortage.Device, shortage.Load.Kind)] = await distances.GetAsync(
                    DistanceStart.FromPanel(consumables.StationEndpoint(station).Panel),
                    consumables.DeviceEndpoint(shortage.Device).Panel,
                    shortage.Load.Carriage.Carrier,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var deliveries = TripPlanner.PlanDeliveries(
            shortages,
            freeSlots,
            consumables.GetStationStock,
            (device, variety) => [.. consumables.GetDesignated(device, variety)
                .Select(id => (Id: id, consumables.GetConsumable(id).Location))
                .Where(c => c.Location is AtStation)
                .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))],
            consumables.StationSelection,
            (station, shortage) => supply.GetValueOrDefault((station, shortage.Device, shortage.Load.Kind)));

        // 必要時刻の順。同じなら届けるほうを先に頼む
        var trips = deliveries.Trips
            .Concat(TripPlanner.PlanRecoveries(recoveries))
            .OrderBy(t => t.NeededBy)
            .ThenBy(t => t.Kind)
            .ToArray();
        await RequestAsync(trips, cancellationToken).ConfigureAwait(false);

        foreach (var (variety, quantity) in deliveries.Lacking)
        {
            await consumables.RequestReplenishmentAsync(variety, quantity, cancellationToken).ConfigureAwait(false);
        }

        await CancelStalePlateDeliveriesAsync(cancellationToken).ConfigureAwait(false);
        await RequestPlatesAsync(distances, cancellationToken).ConfigureAwait(false);
        await RequestPlateDeliveriesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 置き場所の設定が変わったプレートの搬送は、AGV を割り当てる前なら取りやめてプレートも取りやめる（このあと頼み直す）。割り当てたあとならそのまま届ける。
    /// </summary>
    private async Task CancelStalePlateDeliveriesAsync(CancellationToken cancellationToken)
    {
        foreach (var stale in consumables.StalePlateDeliveries())
        {
            if (stale.Delivery is PlateDeliveryRequested { Transport: var transport }
                && await dispatching.CancelTransportAsync(transport, cancellationToken).ConfigureAwait(false))
            {
                _plateTrips.Remove(transport);
                await consumables.CancelPlateRequestAsync(stale.Id, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>作れると応答があったか、できたプレートは、置き場所の優先度と必要時刻で、届ける搬送を頼む。</summary>
    private async Task RequestPlateDeliveriesAsync(CancellationToken cancellationToken)
    {
        if (consumables.PlateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            return;
        }

        foreach (var plate in consumables.PlatesToDeliver())
        {
            var source = consumables.StationEndpoint(plate.Station);
            var destination = consumables.DeviceEndpoint(plate.Device);
            var id = await dispatching.RequestTransportAsync(
                new TransportOrder(
                    ConsumablesService.Requester,
                    [PlateCargo.Of(plate.Id)],
                    source.Panel,
                    source.Endpoint,
                    destination.Panel,
                    destination.Endpoint,
                    carrier,
                    ToTransport(plate.Priority),
                    plate.NeededBy),
                cancellationToken).ConfigureAwait(false);
            _plateTrips[id] = plate.Id;
            consumables.NotePlateDeliveryRequested(plate.Id, id);
        }
    }

    /// <summary>
    /// プレートの要る置き場所のプレートを、優先度の順（同じなら必要時刻の順）に、作れるステーションのうち選び方で選んだところへ頼む（同じ装置のぶんはまとめて）。
    /// どこでも作れなければ、1回知らせる。プレートを運ぶキャリアの種類を決めていなければ、頼まない。
    /// </summary>
    private async Task RequestPlatesAsync(DistanceCache distances, CancellationToken cancellationToken)
    {
        if (consumables.PlateCarrier is not PlateCarrierSet { Carrier: var carrier })
        {
            return;
        }

        var rule = consumables.StationSelection;
        var plan = new List<(StationId Station, PlateNeed Need)>();
        var needs = consumables.PlateNeeds()
            .OrderBy(n => ToTransport(n.Priority), TransportPriorityOrder.Comparer)
            .ThenBy(n => n.NeededBy)
            .ThenBy(n => n.Device.Value, StringComparer.Ordinal)
            .ThenBy(n => n.Place);
        foreach (var need in needs)
        {
            var candidates = consumables.PlateStationCandidates(need);
            if (candidates.Count == 0)
            {
                await consumables.NotifyPlateShortageAsync(need, consumables.PlateLackOf(need), cancellationToken).ConfigureAwait(false);
                continue;
            }

            var reachable = new List<(PlateStationCandidate Candidate, int Distance)>();
            foreach (var candidate in candidates)
            {
                var distance = await distances.GetAsync(
                    DistanceStart.FromPanel(consumables.StationEndpoint(candidate.Station).Panel), consumables.DeviceEndpoint(need.Device).Panel, carrier, cancellationToken).ConfigureAwait(false);
                if (distance is { } mm)
                {
                    reachable.Add((candidate, mm));
                }
            }

            if (StationChooser.PlateStation(rule, [.. reachable.Select(r => (r.Candidate.Station, r.Distance, r.Candidate.OldestArrival))]) is { } chosen)
            {
                plan.Add((chosen, need));
            }
        }

        foreach (var group in plan.GroupBy(p => (p.Station, p.Need.Device)))
        {
            await consumables.RequestPlatesAsync(group.Key.Station, [.. group.Select(p => p.Need)], cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 配車から、割り当てたあとの搬送を取りやめたと知らされた。消耗品の搬送でなければ扱わない。
    /// 予約を解き、ものを積んだまま止まったなら、その AGV を覚えて、判断をやり直す（停止中はやり直さない）。
    /// </summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        if (canceled.Requester != ConsumablesService.Requester)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_requests.Remove(canceled.Transport, out var trip))
            {
                consumables.ReleaseReservations(trip.Cargo);
            }

            // プレートを積む前に取りやめたら、また頼む。積んだあとなら、積んだまま待つ（plan.md PL-3d）
            if (_plateTrips.Remove(canceled.Transport, out var plate) && !canceled.Loaded)
            {
                consumables.NotePlateDeliveryCanceled(plate);
            }

            var loadedBy = canceled.Transport;
            if (_carriedTrips.Remove(canceled.Transport, out var carried))
            {
                consumables.ReleaseReservations(carried.Cargo);
                loadedBy = carried.LoadedBy; // AGV 自身を搬送元にした要求なら、ものは最初に積んだ搬送のまま
            }

            if (canceled.Loaded)
            {
                _held.Add(loadedBy);
            }

            if (dispatching.IsRunning)
            {
                await ReplanCoreAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 配車から、搬送が完了したと知らされた。消耗品の搬送でなければ扱わない。
    /// </summary>
    internal async Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken)
    {
        if (completed.Requester != ConsumablesService.Requester)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _requests.Remove(completed.Transport);
            _plateTrips.Remove(completed.Transport);
            if (_carriedTrips.Remove(completed.Transport, out var carried) && !carried.CargoRemains)
            {
                _held.Remove(carried.LoadedBy); // 全部を届けたか、返した
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 割り当て前の要求を取りやめ、予約を解く。割り当てたあとのものは、そのまま運ぶ（まるごと要らなくなったものは、別に取りやめる）。
    /// </summary>
    private async Task CancelWaitingAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, trip) in _requests.OrderBy(pair => pair.Key.Value).ToArray())
        {
            if (await dispatching.CancelTransportAsync(id, cancellationToken).ConfigureAwait(false))
            {
                consumables.ReleaseReservations(trip.Cargo);
                _requests.Remove(id);
            }
        }

        foreach (var (id, carried) in _carriedTrips.OrderBy(pair => pair.Key.Value).ToArray())
        {
            if (await dispatching.CancelTransportAsync(id, cancellationToken).ConfigureAwait(false))
            {
                consumables.ReleaseReservations(carried.Cargo);
                _carriedTrips.Remove(id);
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
        foreach (var (id, trip) in _requests.OrderBy(pair => pair.Key.Value).ToArray())
        {
            if (trip.Kind == TripKind.Recovery && trip.Cargo.Any(c => consumables.GetConsumable(c).Location is OnAgv))
            {
                continue;
            }

            if (!IsStillNeeded(trip.Kind, trip.Device, trip.Cargo))
            {
                await dispatching.CancelAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var (id, carried) in _carriedTrips.OrderBy(pair => pair.Key.Value).ToArray())
        {
            if (carried.Device is { } device && !IsStillNeeded(TripKind.Delivery, device, carried.Cargo))
            {
                await dispatching.CancelAsync(id, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>その要求のぶんの予約を外して判断し、要るものが1つでもあるか。予約は元に戻す。</summary>
    private bool IsStillNeeded(TripKind kind, DeviceId device, IReadOnlyList<ConsumableId> cargo)
    {
        consumables.ReleaseReservations(cargo);
        var needs = consumables.EvaluateDevice(device);
        if (kind == TripKind.Delivery)
        {
            consumables.ReserveForDelivery(device, cargo);
            return cargo.Any(c => consumables.GetConsumable(c).Variety is { } variety && needs.Shortages.ContainsKey(variety));
        }

        consumables.ReserveForRecovery(cargo);
        return cargo.Any(c => needs.Recoveries.Any(r => r.Consumable == c));
    }

    /// <summary>
    /// 積んだまま止まっている AGV のものの行き先を決める。届けられるものが装置で必要なら、不足の必要時刻が一番早い装置にだけ、
    /// 必要なものを届ける（残りがあれば、届けたあとに返す）。必要な装置がなければ、すぐにステーションへ返す。
    /// </summary>
    private async Task PlanCarriedAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var loadedBy in _held.OrderBy(id => id.Value).ToArray())
        {
            if (_carriedTrips.Values.Any(trip => trip.LoadedBy == loadedBy))
            {
                continue; // 割り当て済みの要求がある
            }

            var carried = consumables.GetCarried(loadedBy).Where(c => c.ReservedFor is NoDeviceTarget).ToArray();
            if (carried.Length == 0)
            {
                _held.Remove(loadedBy);
                continue;
            }

            var shortages = new List<Shortage>();
            var freeSlots = new Dictionary<DeviceId, int>();
            foreach (var device in consumables.Devices)
            {
                var needs = consumables.EvaluateDevice(device);
                freeSlots[device] = needs.FreeSlots;
                shortages.AddRange(ShortagesOf(device, needs, now));
            }

            var deliverable = carried.Where(c => c.Deliverable).ToArray();
            var target = shortages
                .Where(s => freeSlots[s.Device] > 0 && deliverable.Any(c => c.Variety == ConsumableVariety.Of(s.Variety)))
                .OrderBy(s => s.Priority, TransportPriorityOrder.Comparer)
                .ThenBy(s => s.Since)
                .ThenBy(s => s.Variety.Value, StringComparer.Ordinal)
                .ThenBy(s => s.Device.Value, StringComparer.Ordinal)
                .FirstOrDefault();

            if (target is null)
            {
                // 返す先は、出したステーション。わからなければ、その種類を扱うステーションのうち、AGV から一番近いところ
                var kind = carried.Select(c => consumables.GetConsumable(c.Id).Kind).OfType<ConsumableKind>().FirstOrDefault();
                var carrier = kind is not null ? LoadOf(kind).Carriage.Carrier : (consumables.CarrierTypes is [var first, ..] ? first : null);
                if (carrier is null)
                {
                    continue; // 運ぶキャリアがわからないので、返す先を決められない（積んだまま待つ）
                }

                var station = await ReturnStationAsync(
                    carried.Select(c => c.Id).FirstOrDefault(id => consumables.OriginOf(id) is KnownOrigin) ?? carried[0].Id,
                    kind,
                    DistanceStart.FromAgvHolding(loadedBy),
                    carrier,
                    new DistanceCache(dispatching),
                    cancellationToken).ConfigureAwait(false);
                if (station is null)
                {
                    continue; // 行けるステーションがないので、積んだまま待つ
                }

                await RequestCarriedAsync(new CarriedTrip(loadedBy, carried.Select(c => c.Id).ToArray(), Device: null, CargoRemains: false), consumables.StationEndpoint(station), now, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // その装置で不足している品種を、空きの数まで選ぶ
            var picks = new List<ConsumableId>();
            var since = target.Since;
            foreach (var shortage in shortages.Where(s => s.Device == target.Device).OrderBy(s => s.Priority, TransportPriorityOrder.Comparer).ThenBy(s => s.Since).ThenBy(s => s.Variety.Value, StringComparer.Ordinal))
            {
                var take = deliverable
                    .Where(c => c.Variety == ConsumableVariety.Of(shortage.Variety) && !picks.Contains(c.Id))
                    .Take(Math.Min(shortage.Count, freeSlots[target.Device] - picks.Count))
                    .Select(c => c.Id)
                    .ToArray();
                if (take.Length > 0)
                {
                    picks.AddRange(take);
                    since = since < shortage.Since ? since : shortage.Since;
                }
            }

            consumables.ReserveForDelivery(target.Device, picks);
            var trip = new CarriedTrip(loadedBy, picks, target.Device, CargoRemains: picks.Count < carried.Length);
            await RequestCarriedAsync(trip, consumables.DeviceEndpoint(target.Device), since, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RequestCarriedAsync(CarriedTrip trip, TransferEndpoint destination, DateTimeOffset neededBy, CancellationToken cancellationToken)
    {
        var id = await dispatching.RequestTransportFromAgvAsync(
            new AgvTransportOrder(ConsumablesService.Requester, trip.Cargo.Select(c => c.Value).ToArray(), trip.LoadedBy, destination.Panel, destination.Endpoint, TransportPriority.First, neededBy)
            {
                CargoRemains = trip.CargoRemains,
            },
            cancellationToken).ConfigureAwait(false);
        _carriedTrips[id] = trip;
    }

    /// <summary>
    /// AGV 自身を搬送元にした要求。届けるなら届け先の装置、返すなら null。
    /// </summary>
    /// <param name="LoadedBy">そのものを積んだ、取りやめた搬送（AGV を指す）。</param>
    /// <param name="CargoRemains">降ろしたあとも、まだ積んだままか（一部だけ届けるとき）。</param>
    private sealed record CarriedTrip(TransportId LoadedBy, IReadOnlyList<ConsumableId> Cargo, DeviceId? Device, bool CargoRemains);

    private Shortage[] ShortagesOf(DeviceId device, DeviceNeeds needs, DateTimeOffset now)
    {
        Forget(_shortageSince, needs.Shortages.Keys.Select(variety => (Device: device, Variety: variety)), key => key.Device == device);

        return needs.Shortages
            .Where(pair => CarriedByAgv(consumables.KindOf(pair.Key)))
            .Select(pair => new Shortage(
                device,
                pair.Key,
                pair.Value,
                Since(_shortageSince, (device, pair.Key), now),
                LoadOf(consumables.KindOf(pair.Key))) { Priority = ToTransport(consumables.PriorityOf(device, pair.Key)) })
            .ToArray();
    }

    /// <summary>
    /// 専用 AGV 搬送の消耗品の種類か。プレート搬送（カッター、砥石）の搬送は、まだ組み立てない（docs/plan.md PL-3）。
    /// </summary>
    private bool CarriedByAgv(ConsumableKind kind) => consumables.SettingsOf(kind).Carriage switch
    {
        CarrierCarriage => true,
        PlateCarriage => false,
        var other => throw new InvalidOperationException($"知らない運ぶものの設定です（{other}）。"),
    };

    /// <summary>専用 AGV 搬送の消耗品の種類の、キャリアの設定。</summary>
    private CarrierLoad LoadOf(ConsumableKind kind) => consumables.SettingsOf(kind).Carriage switch
    {
        CarrierCarriage carriage => new CarrierLoad(kind, carriage),
        var other => throw new InvalidOperationException($"{kind.Name} は専用 AGV 搬送ではありません（{other}）。"),
    };

    /// <summary>
    /// 回収の搬送の優先度（docs/domain.md「搬送の優先度」）。不整合（異常の復旧）は一番先、
    /// 設定にある品種はその装置ごとの優先度、設定にない品種や品種のわからないものは順位なし。
    /// </summary>
    private TransportPriority RecoveryPriority(DeviceId device, DeviceRecovery item) => (item.Reason, item.Variety) switch
    {
        (RecoveryReason.Mismatch, _) => TransportPriority.First,
        (_, KnownVariety known) => ToTransport(consumables.PriorityOf(device, known.Variety)),
        _ => TransportPriority.Unranked,
    };

    /// <summary>装置ごとの優先度を、配車に渡す搬送の優先度にする。</summary>
    private static TransportPriority ToTransport(DevicePriority priority) => priority switch
    {
        RankedDevicePriority ranked => TransportPriority.Rank(ranked.Rank),
        UnrankedDevicePriority => TransportPriority.Unranked,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>
    /// 要求を出す。消耗品を予約してから、配車に頼む。
    /// </summary>
    private async Task RequestAsync(IEnumerable<Trip> trips, CancellationToken cancellationToken)
    {
        var tripList = trips.ToArray();
        if (tripList.Length == 0)
        {
            return;
        }

        foreach (var trip in tripList)
        {
            var deviceEnd = consumables.DeviceEndpoint(trip.Device);
            var stationEnd = consumables.StationEndpoint(trip.Station);
            var (source, destination) = trip.Kind == TripKind.Delivery ? (stationEnd, deviceEnd) : (deviceEnd, stationEnd);

            if (trip.Kind == TripKind.Delivery)
            {
                consumables.ReserveForDelivery(trip.Device, trip.Cargo);
            }
            else
            {
                consumables.ReserveForRecovery(trip.Cargo);
            }

            var id = await dispatching.RequestTransportAsync(
                new TransportOrder(
                    ConsumablesService.Requester,
                    trip.Cargo.Select(c => c.Value).ToArray(),
                    source.Panel,
                    source.Endpoint,
                    destination.Panel,
                    destination.Endpoint,
                    trip.Load.Carriage.Carrier,
                    trip.Priority,
                    trip.NeededBy),
                cancellationToken).ConfigureAwait(false);
            _requests[id] = trip;
        }
    }

    /// <summary>
    /// 回収したものを返すステーション（<see cref="StationChooser.ReturnTo"/>）。消耗品の種類がわからなければ、どのステーションも候補にする。
    /// </summary>
    private async Task<StationId?> ReturnStationAsync(
        ConsumableId consumable, ConsumableKind? kind, DistanceStart from, CarrierTypeId carrier, DistanceCache distances, CancellationToken cancellationToken)
    {
        var handling = kind is not null ? consumables.StationsHandling(kind) : consumables.Stations;
        var distance = new Dictionary<StationId, int?>();
        foreach (var station in handling)
        {
            distance[station] = await distances.GetAsync(from, consumables.StationEndpoint(station).Panel, carrier, cancellationToken).ConfigureAwait(false);
        }

        return StationChooser.ReturnTo(consumables.OriginOf(consumable), handling, station => distance.GetValueOrDefault(station));
    }

    /// <summary>1回の判断のあいだ、同じ組の経路の距離を何度も配車に聞かない。</summary>
    private sealed class DistanceCache(IDispatchingService dispatching)
    {
        private readonly Dictionary<(DistanceStart From, PanelId To, CarrierTypeId Carrier), int?> _known = [];

        /// <returns>経路の距離（mm）。行けなければ null。</returns>
        public async Task<int?> GetAsync(DistanceStart from, PanelId to, CarrierTypeId carrier, CancellationToken cancellationToken)
        {
            if (!_known.TryGetValue((from, to, carrier), out var distance))
            {
                distance = await dispatching.EstimateDistanceAsync(from, to, carrier, cancellationToken).ConfigureAwait(false) switch
                {
                    ReachableDistance reachable => reachable.Millimeters,
                    UnreachableDistance => null,
                    var other => throw new InvalidOperationException($"知らない距離の見積もりです（{other}）。"),
                };
                _known[(from, to, carrier)] = distance;
            }

            return distance;
        }
    }

    private static DateTimeOffset Since<TKey>(Dictionary<TKey, DateTimeOffset> since, TKey key, DateTimeOffset now)
        where TKey : notnull
    {
        since.TryAdd(key, now);
        return since[key];
    }

    /// <summary>
    /// 続いていないもの（今回の判断に出てこなかったもの）の時刻を忘れる。
    /// </summary>
    private static void Forget<TKey>(Dictionary<TKey, DateTimeOffset> since, IEnumerable<TKey> current, Func<TKey, bool>? scope = null)
        where TKey : notnull
    {
        var keep = current.ToHashSet();
        foreach (var key in since.Keys.Where(key => (scope?.Invoke(key) ?? true) && !keep.Contains(key)).ToArray())
        {
            since.Remove(key);
        }
    }
}
