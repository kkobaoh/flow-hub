using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>装置とローダーの知らせ（受け入れできる、加工が終わった）と、知らせの予約の決まり（副作用のない計算）。docs/domain/works.md「装置とのやり取り（ワーク）」。</summary>
internal static class WorkSignals
{
    /// <summary>まだ使っていない「受け入れできる」の知らせを、すべて捨てる（モードを変えて再起動したとき）。結果は、捨てた数。</summary>
    public static LedgerDecision<int> ForgetAcceptances(WorkLedgerSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Acceptances.Count == 0)
        {
            return LedgerDecision.Unchanged(0, current);
        }

        return new LedgerDecision<int>(current.Acceptances.Count, current with { Acceptances = [] })
        {
            Writes = [.. current.Acceptances.Select(a => new LedgerWrite.DeleteAcceptance(a.Acceptor))],
        };
    }

    /// <summary>「受け入れできる」の知らせを覚える。まだ使っていない同じ知らせがあれば、1回とみなす（時刻も変えない）。</summary>
    public static LedgerDecision<SignalResult> RecordAcceptance(WorkLedgerSnapshot current, WorkAcceptor acceptor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(acceptor);
        if (current.Acceptances.Any(a => a.Acceptor == acceptor))
        {
            return LedgerDecision.Unchanged(SignalResult.AlreadyRecorded, current);
        }

        var acceptance = new AcceptanceSignal(acceptor, now);
        return new LedgerDecision<SignalResult>(SignalResult.Recorded, current with { Acceptances = [.. current.Acceptances, acceptance] })
        {
            Writes = [new LedgerWrite.SaveAcceptance(acceptance)],
            Notices = [new LedgerNotice.WaitingChanged(AcceptorKind.Of(acceptor).Correlation)],
        };
    }

    /// <summary>
    /// 装置の「受け入れできる」を覚える。覚える前の、装置の上のワークと届ける途中（予約した）ワークが持てる数以上なら、知らせを正として覚え、
    /// 食い違いも知らせる（基本の原則4・5）。
    /// </summary>
    public static LedgerDecision<SignalResult> RecordDeviceAcceptance(WorkLedgerSnapshot current, DeviceSerialNumber device, int capacity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(device);
        var acceptor = WorkAcceptor.Device(device);
        var decision = RecordAcceptance(current, acceptor, now);
        var held = current.Works.Count(w => w.Location is OnDevice { Device: var at } && at == device)
            + current.Reservations.Count(r => r.Acceptor == acceptor);
        return decision.Result == SignalResult.Recorded && held >= capacity
            ? decision with { Notices = [.. decision.Notices, new LedgerNotice.OverCapacity(device, held, capacity)] }
            : decision;
    }

    /// <summary>
    /// 装置の「加工が終わった」：工程を1つ進め、形を装置の出す形にし、待ち始めた時刻を知らせの時刻（今）にする（次の工程へ運ぶのを待つ）。
    /// もう終わったとしてあれば何もしない。出す形がわからなければ、推測で決めない（基本の原則2）。
    /// </summary>
    /// <param name="devices">装置のワークの設定。</param>
    /// <exception cref="InvalidOperationException">装置の上のワークに、レシピの指定がないとき。</exception>
    public static LedgerDecision<ProcessingFinishedResult> FinishProcessing(
        WorkLedgerSnapshot current, DeviceSerialNumber device, WorkId work, IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(devices);
        if (current.FindReported(work) is not { } record)
        {
            return Mismatched(ProcessingFinishedResult.WorkNotFound);
        }

        if (record.Location is not OnDevice { Device: var at, Phase: var phase } || at != device)
        {
            return Mismatched(ProcessingFinishedResult.WorkNotOnDevice);
        }

        if (phase == DeviceWorkPhase.Finished)
        {
            return LedgerDecision.Unchanged(ProcessingFinishedResult.AlreadyFinished, current);
        }

        if (record.Stage is not WorkDesignated designated)
        {
            throw new InvalidOperationException($"装置 {device} の上のワーク {work} に、レシピの指定がありません。");
        }

        if (!devices.TryGetValue(device, out var setting))
        {
            return LedgerDecision.Unchanged(ProcessingFinishedResult.DeviceNotHandlingWorks, current);
        }

        var finished = record with
        {
            Form = setting.Output,
            Location = new OnDevice(device, DeviceWorkPhase.Finished),
            Stage = designated with { CompletedSteps = designated.CompletedSteps + 1 },
            WaitingSince = now,
        };
        return new LedgerDecision<ProcessingFinishedResult>(ProcessingFinishedResult.Recorded, current.Replace(finished).Sorted())
        {
            Writes = [new LedgerWrite.SaveWork(finished)],
            Notices = [new LedgerNotice.WaitingChanged(CorrelationIds.Of("device", device))],
        };

        // 記録と合わない知らせは、記録を変えずに、画面とログに知らせる（2026-12-21）
        LedgerDecision<ProcessingFinishedResult> Mismatched(ProcessingFinishedResult result) =>
            LedgerDecision.Unchanged(result, current) with { Notices = [new LedgerNotice.ProcessingFinishedMismatch(device, work, result)] };
    }

    /// <summary>
    /// 搬送を頼む前に、運ぶ先の知らせをワークのために予約する。運ぶのを待っていて、まだ予約していないワークを、運ぶ先の候補の、
    /// まだ使っていない（ほかのワークが予約していない）知らせにだけ付ける。予約は DB に残さず、知らせない（頼む側がしたことなので）。
    /// </summary>
    public static LedgerDecision<ReservationResult> Reserve(WorkLedgerSnapshot current, WorkId work, WorkAcceptor acceptor)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Find(work) is not { } record
            || record.NextAcceptors().Count == 0
            || current.Reservations.Any(r => r.Work == work))
        {
            return LedgerDecision.Unchanged(ReservationResult.WorkNotWaiting, current);
        }

        if (!record.NextAcceptors().Contains(acceptor))
        {
            return LedgerDecision.Unchanged(ReservationResult.NotNextDestination, current);
        }

        if (!current.Acceptances.Any(a => a.Acceptor == acceptor) || current.Reservations.Any(r => r.Acceptor == acceptor))
        {
            return LedgerDecision.Unchanged(ReservationResult.AcceptanceNotOpen, current);
        }

        return new LedgerDecision<ReservationResult>(ReservationResult.Reserved, current with { Reservations = [.. current.Reservations, new WorkReservation(work, acceptor)] });
    }

    /// <summary>予約を解く。予約がなければ何もしない。解いたときだけ、待っているワークが変わったと知らせる。</summary>
    /// <returns>結果は、予約を解いたか。</returns>
    public static LedgerDecision<bool> Release(WorkLedgerSnapshot current, WorkId work)
    {
        ArgumentNullException.ThrowIfNull(current);
        return current.Reservations.Any(r => r.Work == work)
            ? new LedgerDecision<bool>(true, current.ReleasingReservationOf(work)) { Notices = [new LedgerNotice.WaitingChanged(CorrelationIds.Of("work", work))] }
            : LedgerDecision.Unchanged(false, current);
    }
}
