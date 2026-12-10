using System.Globalization;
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
/// 先に知らせを予約してから、配車に搬送を頼む（docs/domain.md「ワークの搬送の選び方と順番」）。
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

    /// <summary>頼んだ搬送と、運んでいるワーク（まだ完了も取りやめもしていないもの）。</summary>
    private readonly Dictionary<TransportId, WorkId> _trips = [];

    /// <summary>取りやめを頼んで、まだ頼んだ搬送の記録に残っている搬送（同じ取りやめを重ねて頼まない）。</summary>
    private readonly HashSet<TransportId> _cancelRequested = [];

    /// <summary>頼めずに待っていることを知らせたワークと、そのわけ（待たなくなったら忘れ、また知らせられるようにする）。</summary>
    private readonly Dictionary<WorkId, WorkTransportWaitingReason> _noticed = [];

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
        WorkId? failedWork = null;
        ExceptionDispatchInfo? failure = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 判断（運べるかの仕分け、選び方、知らせる待つわけ）は Domain。ここでは、距離を見積もり、予約してから頼む
            var reserved = ledger.Reservations();
            var works = ledger.Works();
            var input = WorkReplanner.Prepare(works, reserved, ledger.Acceptances(), settings.CarrierFor, PlaceOf);

            // 距離は、受け入れできる運ぶ先にだけ見積もる（運ぶ先の受け渡しパネルがわからなければ、行けないものとする）
            Dictionary<(WorkId, WorkAcceptor), TravelDistance> distances = [];
            foreach (var query in input.DistanceQueries())
            {
                distances[(query.Work, query.Destination)] = PlaceOf(query.Destination) is { } to
                    ? await dispatching.EstimateDistanceAsync(DistanceStart.FromPanel(query.From, query.Carrier), to.Panel, cancellationToken).ConfigureAwait(false)
                    : TravelDistance.Unreachable;
            }

            var decision = WorkReplanner.Decide(input, (work, acceptor) => distances.GetValueOrDefault((work, acceptor), TravelDistance.Unreachable));
            foreach (var (trip, m) in decision.Trips)
            {
                var to = PlaceOf(trip.Destination) ?? throw new InvalidOperationException($"運ぶ先 {trip.Destination} の受け渡しパネルがわかりません。");
                if (await ledger.ReserveAsync(trip.Work, trip.Destination, cancellationToken).ConfigureAwait(false) != ReservationResult.Reserved)
                {
                    // 選んだあとに、ワークか知らせが変わった。変わったことのイベントで、選び直す
                    continue;
                }

                TransportId transport;
                try
                {
                    transport = await dispatching.RequestTransportAsync(
                        new TransportOrder(WorkTransports.Requester, [trip.Work.Value], m.From.Panel, m.From.Endpoint, to.Panel, to.Endpoint, m.Carrier, trip.Priority, trip.NeededBy),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    // 予約は、ロックの外で戻す（戻すとワークの管理がイベントを出し、その購読がこの窓口を呼ぶため）
                    failedWork = trip.Work;
                    failure = ExceptionDispatchInfo.Capture(exception);
                    break;
                }

                _trips[transport] = trip.Work;
                events.Add(new WorkTransportRequested(
                    EventMetadata.Start($"transport:{transport}", timeProvider),
                    trip.Work,
                    transport,
                    $"搬送 #{transport}：ワーク {trip.Work} を {TransferPartnerReference.DisplayName(m.From.Endpoint)} から {TransferPartnerReference.DisplayName(to.Endpoint)} へ",
                    string.Create(CultureInfo.InvariantCulture, $"受け入れできる運ぶ先のうち一番近い（{trip.DistanceMillimeters} mm、{trip.PulledAt:yyyy-MM-dd HH:mm:ss} に受け入れできると知らせた）")));
            }

            // 待ち始めたときに1回だけ知らせる（わけが変わったら、また知らせる。待たなくなったら忘れる）
            foreach (var notice in WorkReplanner.ToNotice(_noticed, decision.Waiting))
            {
                events.Add(new WorkTransportWaiting(EventMetadata.Start($"work:{notice.Work}", timeProvider), notice.Work, notice.Reason));
            }

            _noticed.Clear();
            foreach (var waiting in decision.Waiting)
            {
                _noticed[waiting.Work] = waiting.Reason;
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

        WorkId? work;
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
    /// （AGV が受け取りに向かっている途中でも。docs/domain.md「ローダーと入出庫」）。積んだあと（AGV の中）は、取りやめない。
    /// 頼んだ搬送の記録は、取りやめられたときだけ消す。取りやめの途中・最後まで終える・取りやめられないときは残し、取りやめか完了の知らせで消す。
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
            transport = _trips.FirstOrDefault(t => t.Value == removed.Work).Key;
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
            result = await dispatching.CancelAsync(transport, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 取りやめを頼めなかった：頼んだ搬送の記録は残したまま、印だけを外す（次の知らせで、また頼める）
            await LockedAsync(() => _cancelRequested.Remove(transport)).ConfigureAwait(false);
            throw;
        }

        if (result == TransportCancelResult.Canceled)
        {
            await LockedAsync(() => ForgetTrip(transport)).ConfigureAwait(false);
        }
    }

    /// <summary>頼んだ搬送の記録と、取りやめを頼んだ印を消す（ロックの中で呼ぶ）。運んでいたワーク（記録になければ null）を返す。</summary>
    private WorkId? ForgetTrip(TransportId transport)
    {
        _cancelRequested.Remove(transport);
        return _trips.Remove(transport, out var work) ? work : null;
    }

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

    /// <summary>頼んだ搬送のうち、まだ完了も取りやめもしていないもの（搬送の番号と、運んでいるワーク）。</summary>
    public IReadOnlyDictionary<TransportId, WorkId> ActiveTrips()
    {
        _gate.Wait();
        try
        {
            return new Dictionary<TransportId, WorkId>(_trips);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>受け入れる相手の、受け渡しをする場所（登録になければ null）。</summary>
    private TransferPlace? PlaceOf(WorkAcceptor acceptor) => DestinationKind.Of(acceptor).PlaceIn(equipment);
}
