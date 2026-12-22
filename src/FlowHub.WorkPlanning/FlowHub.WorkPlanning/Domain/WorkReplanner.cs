using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Domain;

/// <summary>運べるワーク（キャリアの種類と、いる場所の受け渡しパネルがわかるもの）。</summary>
internal sealed record MovableWork(WorkRecord Record, CarrierTypeId Carrier, TransferPlace From);

/// <summary>搬送を頼めずに待っているワークと、そのわけ。</summary>
internal sealed record WaitingReason(WorkId Work, WorkTransportWaitingReason Reason);

/// <summary>見積もる距離（ワークのいる受け渡しパネルから、受け入れできる運ぶ先まで）。</summary>
internal sealed record DistanceQuery(WorkId Work, WorkAcceptor Destination, PanelId From, CarrierTypeId Carrier);

/// <summary>選び直しの材料：運べるワーク（待ち始めた順）、まだ予約していない知らせ、運べないワークと、そのわけ（ワークの順）。</summary>
internal sealed record ReplanInput(IReadOnlyList<MovableWork> Movable, IReadOnlyList<DestinationPull> Pulls, IReadOnlyList<WaitingReason> Waiting)
{
    /// <summary>見積もる距離：運べるワークごとに、運ぶ先の候補のうち、受け入れできるものにだけ（ワークの順、候補の順）。</summary>
    public IReadOnlyList<DistanceQuery> DistanceQueries() =>
        [.. Movable.SelectMany(m => m.Record.NextAcceptors()
            .Where(a => Pulls.Any(p => p.Destination == a))
            .Select(a => new DistanceQuery(m.Record.Id, a, m.From.Panel, m.Carrier)))];
}

/// <summary>選んだ搬送（運ぶワークの仕分けを添える）と、運べないワークのわけ（仕分けのわけ、行けないわけの順）。</summary>
internal sealed record ReplanDecision(IReadOnlyList<(PlannedWorkTrip Trip, MovableWork Work)> Trips, IReadOnlyList<WaitingReason> Waiting);

/// <summary>
/// ワークの選び直しの判断（docs/domain/works.md「ワークの搬送の選び方と順番」）。副作用のない計算。
/// 材料をそろえ（<see cref="Prepare"/>）、呼び出す側が距離を見積もったあとで選び（<see cref="Decide"/>）、前に知らせた待つわけとの差分を返す（<see cref="ToNotice"/>）。
/// </summary>
internal static class WorkReplanner
{
    /// <summary>
    /// 運ぶのを待っていて、まだ予約していないワークを、運べるもの（キャリアの種類と、いる場所の受け渡しパネルがわかる）と、運べないもの（そのわけ）に分ける。
    /// 知らせは、まだ予約していないものだけを使う。
    /// </summary>
    /// <param name="carrierFor">形ごとの、ワークを運ぶキャリアの種類。</param>
    /// <param name="placeOf">受け入れる相手の、受け渡しをする場所（登録になければ null）。</param>
    public static ReplanInput Prepare(
        IReadOnlyList<WorkRecord> works,
        IReadOnlyList<WorkReservation> reservations,
        IReadOnlyList<AcceptanceSignal> acceptances,
        Func<WorkForm, WorkCarrier> carrierFor,
        Func<WorkAcceptor, TransferPlace?> placeOf)
    {
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(reservations);
        ArgumentNullException.ThrowIfNull(acceptances);
        ArgumentNullException.ThrowIfNull(carrierFor);
        ArgumentNullException.ThrowIfNull(placeOf);
        var pulls = acceptances
            .Where(a => !reservations.Any(r => r.Acceptor == a.Acceptor))
            .Select(a => new DestinationPull(a.Acceptor, a.Since))
            .ToList();

        List<MovableWork> movable = [];
        List<WaitingReason> waiting = [];
        foreach (var work in works.Where(w => w.NextAcceptors().Count > 0 && !reservations.Any(r => r.Work == w.Id)))
        {
            if (carrierFor(work.Form) is not WorkCarrierSet { Carrier: var carrier })
            {
                waiting.Add(new WaitingReason(work.Id, WorkTransportWaitingReason.CarrierNotSet));
            }
            else if (placeOf(DestinationKind.At(work.Location)) is not { } from)
            {
                waiting.Add(new WaitingReason(work.Id, WorkTransportWaitingReason.PlaceNotRegistered));
            }
            else
            {
                movable.Add(new MovableWork(work, carrier, from));
            }
        }

        return new ReplanInput(movable, pulls, waiting);
    }

    /// <summary>
    /// 運ぶ先と運ぶワークを選ぶ（<see cref="WorkTripPlanner"/>）。受け入れできる運ぶ先がどれも行けないワークは、待つわけを足す
    /// （受け入れできる運ぶ先がないだけのふつうの待ちは、知らせない）。
    /// </summary>
    /// <param name="distance">見積もった距離（見積もっていなければ、行けないものとする）。</param>
    /// <exception cref="InvalidOperationException">運べるワークに、レシピの指定がないとき。</exception>
    public static ReplanDecision Decide(ReplanInput input, Func<WorkId, WorkAcceptor, TravelDistance> distance)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(distance);
        var plan = WorkTripPlanner.Plan([.. input.Movable.Select(m => ToWaitingWork(m.Record))], input.Pulls, distance);
        var byId = input.Movable.ToDictionary(m => m.Record.Id);
        return new ReplanDecision(
            [.. plan.Trips.Select(t => (t, byId[t.Work]))],
            [
                .. input.Waiting,
                .. plan.Unplanned
                    .Where(u => u.Reason == WorkNotPlannedReason.DestinationsUnreachable)
                    .Select(u => new WaitingReason(u.Work, WorkTransportWaitingReason.DestinationsUnreachable)),
            ]);
    }

    /// <summary>知らせる待つわけ：待ち始めたもの（前に知らせていない）と、わけが変わったもの（待たなくなったものは忘れ、また知らせられるようにする）。</summary>
    /// <param name="noticed">前に知らせた待つわけ。</param>
    /// <param name="waiting">今の待つわけ。</param>
    public static IReadOnlyList<WaitingReason> ToNotice(IReadOnlyDictionary<WorkId, WorkTransportWaitingReason> noticed, IReadOnlyList<WaitingReason> waiting)
    {
        ArgumentNullException.ThrowIfNull(noticed);
        ArgumentNullException.ThrowIfNull(waiting);
        return [.. waiting.Where(w => !noticed.TryGetValue(w.Work, out var before) || before != w.Reason)];
    }

    private static WaitingWork ToWaitingWork(WorkRecord record) => new(
        record.Id,
        record.Stage is WorkDesignated { Priority: var priority } ? priority : throw new InvalidOperationException($"ワーク {record.Id} に、レシピの指定がありません。"),
        record.WaitingSince,
        record.EnteredAt,
        record.NextAcceptors());
}
