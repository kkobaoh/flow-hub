using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>
/// ワークの受け渡しと加工のリクエストで、所在を変える決まり（副作用のない計算）。docs/domain/works.md「装置とのやり取り（ワーク）」。
/// 所在を変えるものは、ワークがなければ何もしない（知らせも出さない）。所在が変わらなくても、保存はする。
/// </summary>
internal static class WorkMovements
{
    /// <summary>受け渡しの許可を出してよいか（ワークが、受け渡しの相手のところにあるか）。よければ null、だめならそのわけ。</summary>
    /// <param name="partner">受け渡しの相手（積むときは、ワークのいる装置かローダー）。</param>
    /// <param name="directedByHost">上位の頼みの搬送か（装置の上のワークを、加工の段階によらず積ませる。<see cref="AcceptorKind.CanLoadWhenDirectedByHost"/>）。</param>
    /// <exception cref="ArgumentOutOfRangeException">知らない受け渡しの向きのとき。</exception>
    public static WorkTransferRefusal? CheckTransfer(WorkLedgerSnapshot current, WorkId work, TransportId transport, TransferSide side, WorkAcceptor partner, bool directedByHost = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(partner);
        if (current.Find(work) is not { } record)
        {
            return WorkTransferRefusal.WorkNotFound;
        }

        var there = side switch
        {
            TransferSide.Load => directedByHost ? AcceptorKind.Of(partner).CanLoadWhenDirectedByHost(record.Location) : AcceptorKind.Of(partner).CanLoad(record.Location),
            TransferSide.Unload => record.Location is InAgv { LoadedBy: var by } && by == transport,
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "知らない受け渡しの向きです。"),
        };
        return there ? null : WorkTransferRefusal.WorkNotThere;
    }

    /// <summary>積んだ：ワークを、その搬送の AGV の中にする（予約は残す）。</summary>
    public static LedgerDecision<bool> Loaded(WorkLedgerSnapshot current, WorkId work, TransportId transport) =>
        Move(current, work, _ => new InAgv(transport), ReservationAfterMove.Keep);

    /// <summary>
    /// 上位の頼みの搬送で積んだ：<see cref="Loaded"/> に加えて、形を、積んだところの設定（装置の出す形、ローダーの入庫する形）に合わせる
    /// （加工が終わった知らせを記録に使わないので、積んだときに追い付かせる。docs/domain/host-link.md「ワークの形」）。設定がなければ、推測せず今の形のままにする。
    /// </summary>
    /// <param name="from">積んだところ。</param>
    public static LedgerDecision<bool> LoadedAsDirectedByHost(
        WorkLedgerSnapshot current,
        WorkId work,
        TransportId transport,
        WorkAcceptor from,
        IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices,
        IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> loaders)
    {
        var leaving = AcceptorKind.Of(from).FormLeaving(devices, loaders);
        return Change(current, work, record => record with { Location = new InAgv(transport), Form = leaving ?? record.Form }, ReservationAfterMove.Keep);
    }

    /// <summary>降ろした：受け渡しの相手の種類の所在（装置なら加工中、ローダーなら出庫した）にし、予約した知らせを使い切る（消す）。</summary>
    public static LedgerDecision<bool> Unloaded(WorkLedgerSnapshot current, WorkId work, WorkAcceptor partner)
    {
        var delivered = AcceptorKind.Of(partner).Delivered();
        return Move(current, work, _ => delivered, ReservationAfterMove.ConsumeAcceptance);
    }

    /// <summary>加工のリクエストを断られたか、返事がなかった：その装置の上で加工中のワークを、要確認にする（自動で出し直さない）。</summary>
    public static LedgerDecision<bool> MarkProcessingNeedsCheck(WorkLedgerSnapshot current, WorkId work, DeviceSerialNumber device) =>
        Move(
            current,
            work,
            record => record.Location is OnDevice { Device: var at, Phase: DeviceWorkPhase.Processing } && at == device
                ? new OnDevice(device, DeviceWorkPhase.NeedsCheck)
                : record.Location,
            ReservationAfterMove.Keep);

    /// <summary>加工のリクエストを出し直して、装置が受けた：その装置の上で要確認のワークを、加工中にする。</summary>
    public static LedgerDecision<bool> MarkProcessing(WorkLedgerSnapshot current, WorkId work, DeviceSerialNumber device) =>
        Move(
            current,
            work,
            record => record.Location is OnDevice { Device: var at, Phase: DeviceWorkPhase.NeedsCheck } && at == device
                ? new OnDevice(device, DeviceWorkPhase.Processing)
                : record.Location,
            ReservationAfterMove.Keep);

    /// <summary>所在不明にする（運ばない）。予約は解く（知らせは、ほかのワークが使える）。待っているワークが変わったと知らせる（ワークがなければ、何もせず知らせない）。</summary>
    public static LedgerDecision<bool> MarkLost(WorkLedgerSnapshot current, WorkId work, WorkLostReason reason)
    {
        var moved = Move(current, work, _ => new WorkLocationUnknown(reason), ReservationAfterMove.Release);
        return moved.Result
            ? moved with { Notices = [new LedgerNotice.WaitingChanged(CorrelationIds.Of("work", work))] }
            : moved;
    }

    /// <summary>
    /// 受け渡しの途中で取りやめた：どこまで受け渡したかわからないので、所在不明にし（<see cref="MarkLost"/>）、所在不明にしたことも、その搬送の流れとして知らせる
    /// （ワークがなければ、何もせず知らせない）。
    /// </summary>
    public static LedgerDecision<bool> InterruptTransfer(WorkLedgerSnapshot current, WorkId work, TransportId transport)
    {
        var lost = MarkLost(current, work, WorkLostReason.TransferInterrupted);
        return lost.Result
            ? lost with { Notices = [.. lost.Notices, new LedgerNotice.Lost(work, WorkLostReason.TransferInterrupted) { Correlation = CorrelationIds.Of("transport", transport) }] }
            : lost;
    }

    /// <summary>加工のリクエストに使う、そのワークの今の工程のデバイスデータの名前（その装置が今の工程にないか、ワークがなければ null）。</summary>
    public static DeviceDataName? DeviceDataFor(WorkLedgerSnapshot current, WorkId work, DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current.Find(work) is { Stage: WorkDesignated designated } && designated.CompletedSteps < designated.Recipe.Steps.Count
            ? designated.Recipe.Steps[designated.CompletedSteps].Devices.FirstOrDefault(d => d.Device == device)?.Data
            : null;
    }

    /// <summary>所在を変えたあとの予約の扱い。</summary>
    private enum ReservationAfterMove
    {
        /// <summary>予約を残す。</summary>
        Keep,

        /// <summary>予約した知らせを使い切る（知らせも予約も消す）。</summary>
        ConsumeAcceptance,

        /// <summary>予約を解く（知らせは残す）。</summary>
        Release,
    }

    /// <summary>ワークの所在を変えて保存する。結果は、ワークがあって変えたか。</summary>
    private static LedgerDecision<bool> Move(WorkLedgerSnapshot current, WorkId work, Func<WorkRecord, WorkLocation> to, ReservationAfterMove reservation) =>
        Change(current, work, record => record with { Location = to(record) }, reservation);

    /// <summary>ワークの記録を変え、予約を決まりのとおりに扱う（ワークがなければ、何もしない）。</summary>
    private static LedgerDecision<bool> Change(WorkLedgerSnapshot current, WorkId work, Func<WorkRecord, WorkRecord> change, ReservationAfterMove reservation)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(work);
        if (current.Find(work) is not { } record)
        {
            return LedgerDecision.Unchanged(false, current);
        }

        var moved = change(record);
        var next = current.Replace(moved);
        List<LedgerWrite> writes = [new LedgerWrite.SaveWork(moved)];
        switch (reservation)
        {
            case ReservationAfterMove.Keep:
                break;
            case ReservationAfterMove.ConsumeAcceptance:
                if (current.Reservations.FirstOrDefault(r => r.Work == work) is { } reserved)
                {
                    writes.Add(new LedgerWrite.DeleteAcceptance(reserved.Acceptor));
                    next = next.ReleasingReservationOf(work) with { Acceptances = [.. next.Acceptances.Where(a => a.Acceptor != reserved.Acceptor)] };
                }

                break;
            case ReservationAfterMove.Release:
                next = next.ReleasingReservationOf(work);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(reservation), reservation, "知らない、予約の扱いです。");
        }

        return new LedgerDecision<bool>(true, next.Sorted()) { Writes = writes };
    }
}
