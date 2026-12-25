using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Domain;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;
using static System.FormattableString;

namespace FlowHub.ToolPlanning.Application;

/// <summary>
/// 消耗品の搬送計画の窓口。在庫が変わるたびに不足と回収の判断をやり直し、搬送の要求を配車に出す。
/// </summary>
/// <remarks>
/// やり直すときは、割り当て前の要求をいったん取りやめ、予約を解いてから判断し直して、要求を出し直す。
/// 不足を見つけた時刻と回収が必要だと判断した時刻は、続いているあいだ保つので、出し直しても必要時刻は変わらない。
/// </remarks>
public sealed class ToolPlanningService : IDisposable
{
    private readonly IConsumablesLayout _layout;
    private readonly IConsumablesStock _stock;
    private readonly IConsumableRecordDesk _records;
    private readonly IPlateTransports _plates;
    private readonly IDispatchingService _dispatching;
    private readonly TimeProvider _timeProvider;

    /// <summary>決めた搬送を、配車に頼む・取りやめる。</summary>
    private readonly TransportRequests _requests;

    /// <summary>出した要求の取りやめ。</summary>
    private readonly RequestCleanup _cleanup;

    /// <summary>プレートの搬送の計画。</summary>
    private readonly PlateTransportPlanning _plateTransports;

    /// <summary>積んだまま止まっているものの搬送の計画。</summary>
    private readonly CarriedTransportPlanning _carried;

    /// <param name="layout">消耗品の管理の口：構成。</param>
    /// <param name="stock">消耗品の管理の口：不足と回収の判断、在庫、予約。</param>
    /// <param name="records">消耗品の管理の口：人の操作（指名、手入力、出庫）。</param>
    /// <param name="plates">消耗品の管理の口：プレート。</param>
    public ToolPlanningService(
        IConsumablesLayout layout,
        IConsumablesStock stock,
        IConsumableRecordDesk records,
        IPlateTransports plates,
        IDispatchingService dispatching,
        IEventPublisher publisher,
        TimeProvider timeProvider)
    {
        (_layout, _stock, _records, _plates, _dispatching, _timeProvider) = (layout, stock, records, plates, dispatching, timeProvider);
        _requests = new TransportRequests(_trips, layout, stock, dispatching, publisher, timeProvider);
        _cleanup = new RequestCleanup(_trips, _requests, stock);
        _plateTransports = new PlateTransportPlanning(_trips, _requests, layout, plates, dispatching);
        _carried = new CarriedTransportPlanning(_trips, _clock, _requests, _plateTransports, stock, plates, dispatching);
    }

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
        var (trips, plateTrips) = Volatile.Read(ref _tripsView);

        // もう記録にない消耗品も、品種のわからないものとして数える
        var descriptions = trips.ToDictionary(
            t => t.Transport,
            t => new TransportDescription(t.Purpose, t.Method, CargoCounts.ByVariety(t.Cargo.Select(_stock.VarietyOrUnknown)), [.. t.Cargo]) { Plate = t.Plate });
        foreach (var (id, request) in plateTrips)
        {
            if (_plates.TryGetPlateRequest(request, out var plate))
            {
                descriptions[id] = CargoCounts.OfPlate(plate, _stock.VarietyOrUnknown);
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
            if (!await _cleanup.CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return ShipmentResult.InAssignedTransport;
            }

            var result = await _records.RequestShipmentAsync(id, by, work.Outbox, cancellationToken).ConfigureAwait(false);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            return result;
        }, cancellationToken);

    /// <summary>
    /// ユーザーが、消耗品を手入力で登録した。プレートの置き場所に登録するとき、そのプレートを回収する搬送があれば、割り当て前なら取りやめてから登録し、判断をやり直す。
    /// </summary>
    /// <returns>登録したか。そのプレートの回収に AGV を割り当て済みなら、登録せずに断る。</returns>
    public Task<ManualEntryResult> RegisterManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken) =>
        ChangeRecordAsync(id, location, () => _records.RegisterManuallyAsync(id, variety, condition, location, by, cancellationToken), cancellationToken);

    /// <summary>
    /// ユーザーが、消耗品の記録を手入力で直した。届ける・回収する要求（載っているプレートの回収と、直した先のプレートの回収も）に入っていれば、
    /// 割り当て前ならその要求を取りやめてから直し、判断をやり直す。
    /// </summary>
    /// <returns>直したか。割り当て済みの要求に入っていれば、直さずに断る。</returns>
    public Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken) =>
        ChangeRecordAsync(id, location, () => _records.EditManuallyAsync(id, variety, condition, location, by, cancellationToken), cancellationToken);

    /// <summary>
    /// ユーザーが、消耗品の記録を手入力で消した。届ける・回収する要求に入っていれば、割り当て前ならその要求を取りやめてから消し、判断をやり直す。
    /// </summary>
    /// <returns>消したか。割り当て済みの要求に入っていれば、消さずに断る。</returns>
    public Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        ChangeRecordAsync(id, destination: null, () => _records.DeleteManuallyAsync(id, by, cancellationToken), cancellationToken);

    /// <param name="destination">入れる所在（消すときは null）。</param>
    private Task<ManualEntryResult> ChangeRecordAsync(ConsumableId id, ConsumableLocation? destination, Func<Task<ManualEntryResult>> change, CancellationToken cancellationToken) =>
        LockedAsync(async work =>
        {
            if (!await _cleanup.CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false)
                || !await _plateTransports.CancelRecoveryAsync(_trips.PlateRecoveryContaining(id), cancellationToken).ConfigureAwait(false))
            {
                return ManualEntryResult.InAssignedTransport;
            }

            if (destination is OnPlate { Device: var device, Place: var place }
                && !await _plateTransports.CancelRecoveryAsync(_trips.PlateRecoveryAt(device, place), cancellationToken).ConfigureAwait(false))
            {
                return ManualEntryResult.PlateInTransport;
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
            var result = _records.Designate(device, id, by);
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
            if (!await _cleanup.CancelRequestContainingAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return DesignationCancelResult.InAssignedTransport;
            }

            _records.CancelDesignation(id, by);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
            return DesignationCancelResult.Canceled;
        }, cancellationToken);

    /// <summary>
    /// 判断をやり直す（ロックの中で呼ぶ）。システムの運転状態が停止の間は、何もしない（どこから呼ばれても、ロックの中で確かめる）。
    /// </summary>
    /// <param name="work">ロックを外してからすること（外部への通信と、ステーションに出す消耗品を頼む往復）をためる先。</param>
    private async Task ReplanCoreAsync(PlanningWork work, CancellationToken cancellationToken)
    {
        if (!_dispatching.IsRunning)
        {
            return;
        }

        // 要らなくなった要求を取りやめ、割り当て前の要求は、判断し直してから出し直す
        await _cleanup.CancelWaitingAsync(cancellationToken).ConfigureAwait(false);
        await _cleanup.CancelUnneededAsync(cancellationToken).ConfigureAwait(false);

        // 時刻と、プレートを運ぶキャリアの種類は、判断の最初に1回だけ読む（判断の途中で変わっても、この回は同じものを使う。R1。もと #90）
        var now = _timeProvider.GetUtcNow();
        var plateCarrier = _plates.PlateCarrier;

        // AGV が積んだまま止まっているものを、ステーションの在庫より先に使う
        await _carried.PlanAsync(plateCarrier, [.. _pendingPicks.Select(p => p.Trip)], now, cancellationToken).ConfigureAwait(false);

        // 回収は、プレートの搬送と一緒に、判断の終わりにまとめて1回で頼む（配車は、頼まれるたびに全台の割り当てをやり直すため。R17。2026-12-21 にユーザーが決定）。
        // 届けるものは、ロックを外してからステーションに出す消耗品を頼み、返った ID で、返ったものから1件ずつ頼む（docs/domain/dispatching.md「搬送の優先度」）
        var distances = new DistanceCache(_dispatching);
        var requests = new List<PlannedRequest>();
        requests.AddRange(await PlanConsumablesAsync(work, distances, now, cancellationToken).ConfigureAwait(false));

        await _plateTransports.CancelStaleDeliveriesAsync(cancellationToken).ConfigureAwait(false);
        await _plateTransports.SettleChangedAsync(plateCarrier, distances, cancellationToken).ConfigureAwait(false);
        await _plateTransports.RequestMakingAsync(plateCarrier, distances, work.Outbox, cancellationToken).ConfigureAwait(false);
        requests.AddRange(await _plateTransports.PlanDeliveriesAsync(plateCarrier, cancellationToken).ConfigureAwait(false));
        requests.AddRange(await _plateTransports.PlanRecoveriesAsync(plateCarrier, distances, cancellationToken).ConfigureAwait(false));
        await _requests.RequestAsync(requests, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 専用 AGV で運ぶ消耗品の、不足と回収の判断：様子を1回で写し、要る距離をまとめて聞き、決めて（<see cref="ConsumableNeeds"/>、<see cref="TripPlanner"/>）、
    /// 待っていることの知らせと補充の頼みを出す。届ける往復は、ロックを外してからステーションに頼むものとしてためる。
    /// </summary>
    /// <returns>回収の搬送の頼み（必要時刻の順。頼むのは、判断の終わりにまとめて）。</returns>
    private async Task<IReadOnlyList<PlannedRequest>> PlanConsumablesAsync(PlanningWork work, DistanceCache distances, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // 写す：判断に要る装置ごとの様子は、1回で写す（装置ごとに消耗品の管理のロックを取り直さないため。R1。もと #89）
        var snapshot = _stock.ReadPlanningSnapshot();
        Trip[] picking = [.. _pendingPicks.Select(p => p.Trip)];
        await distances.PrefetchAsync(ConsumableNeeds.ReturnDistances(snapshot), cancellationToken).ConfigureAwait(false);

        // 決める：不足と回収
        var shortages = ConsumableNeeds.Shortages(snapshot, picking, _clock, now);
        var recovery = ConsumableNeeds.Recoveries(snapshot, distances.Of, ReadStationTraffic(picking), _clock, now);
        await _stock.NotifyStockerJamsAsync(ConsumableNeeds.StockerJams(snapshot), cancellationToken).ConfigureAwait(false);
        await NotifyWaitingAsync(recovery.Unreachable, TransportWaitReason.ReturnStationUnreachable, cancellationToken).ConfigureAwait(false);
        await NotifyWaitingAsync(recovery.NoStation, TransportWaitReason.NoStationForKind, cancellationToken).ConfigureAwait(false);

        // 決める：届ける往復。ステーションに出す消耗品を頼んでいる途中の往復のぶんは、ステーションの在庫からも、装置の空きからも引いて数える（同じ不足に二重に頼まないため）
        await distances.PrefetchAsync(ConsumableNeeds.SupplyDistances(shortages, snapshot), cancellationToken).ConfigureAwait(false);
        var picked = picking.SelectMany(trip => trip.Cargo).ToHashSet();
        var deliveries = TripPlanner.PlanDeliveries(
            shortages,
            ConsumableNeeds.FreeSlots(snapshot, picking),
            variety => [.. _stock.GetStationStock(variety).Where(s => !picked.Contains(s.Consumable))],
            (device, variety) => [.. _stock.GetDesignated(device, variety)
                .Where(id => !picked.Contains(id))
                .Select(id => (Id: id, Location: _stock.LocationOf(id)))
                .Where(c => c.Location is AtStation)
                .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))],
            _layout.StationSelection,
            (station, shortage) => ConsumableNeeds.SupplyDistance(station, shortage, snapshot, distances.Of));

        // 実行する：ステーションに頼む順は、届ける順と同じ（装置ごとの優先度、次に必要時刻。基本の原則6）
        foreach (var trip in deliveries.Trips.OrderBy(t => t.Priority, TransportPriorityOrder.Comparer).ThenBy(t => t.NeededBy))
        {
            var pick = new PendingPick(trip);
            _pendingPicks.Add(pick);
            work.Picks.Add(pick);
        }

        await NotifyWaitingAsync(deliveries.UnreachableDesignated, TransportWaitReason.DesignatedStationUnreachable, cancellationToken).ConfigureAwait(false);
        foreach (var (variety, quantity) in deliveries.Lacking)
        {
            await _stock.RequestReplenishmentAsync(variety, quantity, work.Outbox, cancellationToken).ConfigureAwait(false);
        }

        return [.. TripPlanner.PlanRecoveries(recovery.Recoveries).OrderBy(t => t.NeededBy).Select(_requests.RequestOf)];
    }

    /// <summary>
    /// ステーションごとの、これからそこで積むか降ろす消耗品の搬送（返す先が混んでいるかの判断に使う）。
    /// 届ける搬送は、もう積んでいれば（ステーションにない）、そのステーションを使わないので数えない。
    /// </summary>
    private StationTraffic ReadStationTraffic(IEnumerable<Trip> picking) =>
        new(_trips.Requests.Select(request => request.Trip)
            .Where(trip => trip.Kind == TripKind.Recovery || trip.Cargo.Any(id => _stock.LocationOf(id) is AtStation))
            .Concat(picking)
            .Select(trip => (trip.Station, trip.Device)));

    /// <summary>搬送を頼めずに待っているものがあれば、知らせる。</summary>
    private Task NotifyWaitingAsync(IReadOnlyList<ConsumableId> waiting, TransportWaitReason reason, CancellationToken cancellationToken) =>
        waiting.Count == 0 ? Task.CompletedTask : _stock.NotifyTransportWaitingAsync(waiting, reason, cancellationToken);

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
            _stock.ReleaseReservations(cancellation.Released);

            if (canceled.CargoLost)
            {
                // 受け渡しの途中で中断した：判断し直す前に、その受け渡しのものを所在不明にしてもらう（消耗品の管理の購読と、どちらが先に届いても同じ結果にするため）。
                // システムからは、また届けにも回収にも行かない（docs/domain/consumables.md「ステーション」の、回収の途中で中断したとき。装置の指示か人の確認を待つ）
                await _stock.AbandonTransferAsync(canceled.Transport, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                RequestPlateTripAgain(cancellation);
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
            _stock.ReleaseReservations(cancellation.Released);

            // プレートを届ける搬送と、プレートを回収する搬送は、また頼む（積む前に取りやめたときと同じ）
            RequestPlateTripAgain(cancellation);
            await ReplanCoreAsync(work, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>プレートを届ける搬送か回収する搬送を、積む前に取りやめたら、また頼む（積んだあとなら、どちらもない。積んだまま待つか、積んだものをステーションへ返す）。</summary>
    private void RequestPlateTripAgain(TripCancellation cancellation)
    {
        if (cancellation.PlateToRedeliver is { } plate)
        {
            _plates.NotePlateDeliveryCanceled(plate);
        }

        if (cancellation.PlateRecoveryToRetry is { } recovery)
        {
            _plates.NotePlateRecoveryCanceled(recovery.Device, recovery.Place);
        }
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
                var result = await _stock.PickAtStationAsync(pick.Trip.Station, pick.Trip.Device, pick.Trip.PickOrder, cancellationToken).ConfigureAwait(false);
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

        var reserved = await _stock.ReservePickedAsync(planned.Station, planned.Device, planned.PickOrder, picked.Picked, cancellationToken).ConfigureAwait(false);
        var result = new StationPickResult(reserved.Picked, [.. picked.Refused, .. reserved.Refused]);
        if (result.Picked.Count == 0)
        {
            return;
        }

        var designated = planned.Designated.Where(result.Picked.Contains).ToArray();
        var refused = result.Refused.Count == 0
            ? string.Empty
            : Invariant($"。{string.Join("、", result.Refused.Select(v => v.Value))} は、ステーションが届けられるものを返さなかったので、この回は届けない");
        var trip = planned with
        {
            Cargo = result.Picked,
            Designated = designated,
            Method = designated.Length > 0 ? TransportMethod.OneTimeKanban : TransportMethod.Kanban,
            Reason = Invariant($"{planned.Reason}。出す消耗品はステーションが選んだ{refused}"),
        };
        await _requests.RequestAsync([_requests.RequestOf(trip)], cancellationToken).ConfigureAwait(false);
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

}
