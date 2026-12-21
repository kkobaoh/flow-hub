using System.Runtime.ExceptionServices;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.WorkPlanning.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Application;

/// <summary>
/// ワークの搬送計画の窓口。運ぶのを待っているワークと「受け入れできる」の知らせから、運ぶ先と運ぶワークを選び（<see cref="WorkTripPlanner"/>）、
/// 先に知らせを予約してから、配車に搬送を頼む（docs/domain/works.md「ワークの搬送の選び方と順番」）。
/// </summary>
/// <remarks>
/// 予約はワークの管理が持ち、DB に残さない（再起動したら、知らせはまだ使っていないに戻り、頼み直す）。
/// 予約を解くとワークの管理がイベントを出し、その購読がこの窓口を呼ぶので、予約を解くのは、このロックの外で行う。
/// </remarks>
public sealed class WorkPlanningService(
    IWorkLedger ledger,
    IWorkSettings settings,
    IEquipmentDirectory equipment,
    IDispatchingService dispatching,
    IEventPublisher publisher,
    TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 頼んだ搬送と、運んでいるワーク（まだ完了も取りやめもしていないもの）。ワークは変わらない内部の番号で覚える（搬送の途中で ID を直されても、同じワークを指す）。
    /// </summary>
    private readonly Dictionary<TransportId, WorkNumber> _trips = [];

    /// <summary>
    /// <see cref="_trips"/> の写し（画面が読む。変えるたびに置き直す）。判断は配車の答えを待つあいだもロックを持つので、画面はロックで待たずに写しを読む（R17。もと #94）。
    /// </summary>
    private IReadOnlyDictionary<TransportId, WorkNumber> _tripsView = new Dictionary<TransportId, WorkNumber>();

    /// <summary>取りやめを頼んで、まだ頼んだ搬送の記録に残っている搬送（同じ取りやめを重ねて頼まない）。</summary>
    private readonly HashSet<TransportId> _cancelRequested = [];

    /// <summary>頼めずに待っていることを知らせたワーク（変わらない内部の番号）と、そのわけ（待たなくなったら忘れ、また知らせられるようにする）。</summary>
    private readonly Dictionary<WorkNumber, WorkTransportWaitingReason> _noticed = [];

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// 運ぶ先と運ぶワークを選び直し、搬送を頼む。システムの運転状態が停止の間は、何もしない（スタートしたら選ぶ）。
    /// 配車に頼めなかったら、その予約を戻してから、例外をそのまま伝える。
    /// </summary>
    public async Task ReplanAsync(CancellationToken cancellationToken)
    {
        if (!dispatching.IsRunning)
        {
            return;
        }

        List<IIntegrationEvent> events = [];
        WorkNumber? failedWork = null;
        ExceptionDispatchInfo? failure = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 判断（運べるかの仕分け、選び方、知らせる待つわけ）は Domain。ここでは、距離を見積もり、予約してから頼む
            var reserved = ledger.Reservations();
            var works = ledger.Works();
            var input = WorkReplanner.Prepare(works, reserved, ledger.Acceptances(), settings.CarrierFor, PlaceOf);

            // 距離は、受け入れできる運ぶ先にだけ見積もる（運ぶ先の受け渡しパネルがわからなければ、行けないものとする）。
            // 配車には、まとめて1回で頼む（1件ずつ配車のロックを取らないため。R17。もと #94）
            Dictionary<(WorkId, WorkAcceptor), TravelDistance> distances = [];
            var asking = input.DistanceQueries()
                .Select(query => (Query: query, To: PlaceOf(query.Destination)))
                .ToArray();
            var known = asking.Where(a => a.To is not null).ToArray();
            var answers = known.Length == 0 ? [] : await dispatching.EstimateDistancesAsync(
                [.. known.Select(a => new DistanceRequest(DistanceStart.FromPanel(a.Query.From, a.Query.Carrier), a.To!.Panel))], cancellationToken).ConfigureAwait(false);
            foreach (var (query, _) in asking.Where(a => a.To is null))
            {
                distances[(query.Work, query.Destination)] = TravelDistance.Unreachable;
            }

            foreach (var ((query, _), answer) in known.Zip(answers))
            {
                distances[(query.Work, query.Destination)] = answer;
            }

            var decision = WorkReplanner.Decide(input, (work, acceptor) => distances.GetValueOrDefault((work, acceptor), TravelDistance.Unreachable));
            foreach (var (trip, m) in decision.Trips)
            {
                // 予約・配車への頼み（運ぶものの参照）・頼んだ搬送の覚えは、変わらない内部の番号で（あとで ID を直されても、同じワークを指す）
                var number = m.Record.Number;
                var to = PlaceOf(trip.Destination) ?? throw new InvalidOperationException($"運ぶ先 {trip.Destination} の受け渡しパネルがわかりません。");
                if (await ledger.ReserveAsync(number, trip.Destination, cancellationToken).ConfigureAwait(false) != ReservationResult.Reserved)
                {
                    // 選んだあとに、ワークか知らせが変わった。変わったことのイベントで、選び直す
                    continue;
                }

                TransportId transport;
                try
                {
                    transport = await dispatching.RequestTransportAsync(
                        new TransportOrder(WorkTransports.Requester, [number.CargoRef], m.From.Panel, m.From.Endpoint, to.Panel, to.Endpoint, m.Carrier, trip.Priority, trip.NeededBy),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    // 予約は、ロックの外で戻す（戻すとワークの管理がイベントを出し、その購読がこの窓口を呼ぶため）
                    failedWork = number;
                    failure = ExceptionDispatchInfo.Capture(exception);
                    break;
                }

                _trips[transport] = number;
                PublishTrips();
                events.Add(new WorkTransportRequested(
                    EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), timeProvider),
                    trip.Work,
                    transport,
                    m.From.Endpoint,
                    to.Endpoint,
                    trip.DistanceMillimeters,
                    trip.PulledAt));
            }

            // 待ち始めたときに1回だけ知らせる（わけが変わったら、また知らせる。待たなくなったら忘れる）。
            // 知らせたことは内部の番号で覚え、判断（ID で見分ける）には、今の ID に引き直して渡す（ID を直しても、知らせ直さない）
            var numberOf = works.ToDictionary(w => w.Id, w => w.Number);
            var noticed = works.Where(w => _noticed.ContainsKey(w.Number)).ToDictionary(w => w.Id, w => _noticed[w.Number]);
            foreach (var notice in WorkReplanner.ToNotice(noticed, decision.Waiting))
            {
                events.Add(new WorkTransportWaiting(EventMetadata.CreateRoot(CorrelationIds.Of("work", notice.Work), timeProvider), notice.Work, notice.Reason));
            }

            _noticed.Clear();
            foreach (var waiting in decision.Waiting)
            {
                _noticed[numberOf[waiting.Work]] = waiting.Reason;
            }
        }
        finally
        {
            _gate.Release();
        }

        foreach (var e in events)
        {
            await publisher.PublishAsync(e, CancellationToken.None).ConfigureAwait(false);
        }

        if (failedWork is not null)
        {
            await ledger.ReleaseAsync(failedWork, CancellationToken.None).ConfigureAwait(false);
            failure!.Throw();
        }
    }

    /// <summary>
    /// 搬送が取りやめになった。頼んだ搬送の記録を消す（取りやめた搬送に、完了は来ない）。
    /// 積む前なら予約を解く（予約を解いたイベントで、選び直す）。積んだあと（ワークは AGV の中）は、予約を残す
    /// （ワークの所在と一緒に、ワークの管理が扱う）。
    /// </summary>
    public async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != WorkTransports.Requester)
        {
            return;
        }

        WorkNumber? work;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            work = ForgetTrip(canceled.Transport);
        }
        finally
        {
            _gate.Release();
        }

        if (work is not null && !canceled.Loaded)
        {
            await ledger.ReleaseAsync(work, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 割り当て前の搬送が取りやめになった（画面で取りやめた、など。AGV は、まだ積んでいない）。頼んだ搬送の記録を消し、予約を解く
    /// （予約を解いたイベントで、選び直す）。この窓口が取りやめを頼んで、もう記録を消した搬送と、同じ知らせがもう一度届いたときは、何もしない。
    /// </summary>
    public async Task OnTransportCanceledBeforeAssignmentAsync(TransportCanceledBeforeAssignment canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        if (canceled.Requester != WorkTransports.Requester)
        {
            return;
        }

        WorkNumber? work;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            work = ForgetTrip(canceled.Transport);
        }
        finally
        {
            _gate.Release();
        }

        if (work is not null)
        {
            await ledger.ReleaseAsync(work, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>頼んだ搬送が完了した（ワークの所在と、予約した知らせの使い切りは、ワークの受け渡しが記録した）。頼んだ搬送の記録を消す。</summary>
    public async Task OnTransportCompletedAsync(TransportCompleted completed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (completed.Requester != WorkTransports.Requester)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ForgetTrip(completed.Transport);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// ワークが記録から外れた（ローダーから取り出された、人が取り除いた）。そのワークの搬送を頼んでいて、まだ積んでいなければ、取りやめる
    /// （AGV が受け取りに向かっている途中でも。docs/domain/works.md「ローダーと入出庫」）。積んだあと（AGV の中）は、取りやめない。
    /// 頼んだ搬送の記録は、取りやめられたときと、配車が知らない搬送と返したときだけ消す。取りやめの途中・最後まで終える・取りやめられないときは残し、取りやめか完了の知らせで消す。
    /// 取りやめを頼んだ搬送には、重ねて頼まない（頼めなかった・例外のときは、次の知らせでまた頼める）。
    /// </summary>
    public async Task OnWorkRemovedAsync(WorkRemoved removed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (removed.LastLocation is InAgv)
        {
            return;
        }

        TransportId? transport;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            transport = _trips.FirstOrDefault(t => t.Value == removed.Number).Key;
            if (transport is not null && !_cancelRequested.Add(transport))
            {
                transport = null; // もう取りやめを頼んだ
            }
        }
        finally
        {
            _gate.Release();
        }

        if (transport is null)
        {
            return;
        }

        // 取りやめは、ロックの外で頼む（取りやめの知らせを受けて、この窓口が呼ばれるため）
        TransportCancelResult result;
        try
        {
            result = await dispatching.CancelAsync(transport, TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 取りやめを頼めなかった：頼んだ搬送の記録は残したまま、印だけを外す（次の知らせで、また頼める）
            await LockedAsync(() => _cancelRequested.Remove(transport)).ConfigureAwait(false);
            throw;
        }

        // 取りやめた搬送と、配車がもう知らない搬送（忘れた、再起動の前）には、取りやめ・完了の知らせが来ないので、ここで消す
        if (result is TransportCancelResult.Canceled or TransportCancelResult.UnknownTransport)
        {
            await LockedAsync(() => ForgetTrip(transport)).ConfigureAwait(false);
        }
    }

    /// <summary>頼んだ搬送の記録と、取りやめを頼んだ印を消す（ロックの中で呼ぶ）。運んでいたワーク（記録になければ null）を返す。</summary>
    private WorkNumber? ForgetTrip(TransportId transport)
    {
        _cancelRequested.Remove(transport);
        if (!_trips.Remove(transport, out var work))
        {
            return null;
        }

        PublishTrips();
        return work;
    }

    /// <summary>頼んだ搬送の記録の写しを置き直す（ロックの中で、記録を変えたあとに呼ぶ）。</summary>
    private void PublishTrips() => Volatile.Write(ref _tripsView, new Dictionary<TransportId, WorkNumber>(_trips));

    /// <summary>ロックを取って、状態を変える（通信はしない）。</summary>
    private async Task LockedAsync(Action change)
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            change();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 頼んだ搬送のうち、まだ完了も取りやめもしていないもの（搬送の番号と、運んでいるワークの変わらない内部の番号）。
    /// ロックで待たず、最後に変えたときの写しを返す（判断の途中で頼んだものは、頼んだ時点で入る）。
    /// </summary>
    public IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => Volatile.Read(ref _tripsView);

    /// <summary>受け入れる相手の、受け渡しをする場所（登録になければ null）。</summary>
    private TransferPlace? PlaceOf(WorkAcceptor acceptor) => DestinationKind.Of(acceptor).PlaceIn(equipment);
}
