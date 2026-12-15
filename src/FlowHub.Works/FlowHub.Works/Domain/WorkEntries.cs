using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>入庫と、記録から外すこと、再起動の決まり（副作用のない計算）。docs/domain/works.md「ローダーと入出庫」。</summary>
internal static class WorkEntries
{
    /// <summary>
    /// 残してある記録を読んだあと：積んだ搬送は残らないので、AGV の中にあったワークは所在不明にして残し、知らせる（消耗品と同じ。基本の原則2）。
    /// </summary>
    /// <returns>結果は、所在不明にしたワーク。</returns>
    public static LedgerDecision<IReadOnlyList<WorkId>> Restart(WorkLedgerSnapshot loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        List<WorkRecord> works = [];
        List<WorkId> lost = [];
        List<LedgerWrite> writes = [];
        foreach (var work in loaded.Works)
        {
            if (work.Location is InAgv)
            {
                var unknown = work with { Location = new WorkLocationUnknown(WorkLostReason.RestartedOnAgv) };
                writes.Add(new LedgerWrite.SaveWork(unknown));
                lost.Add(unknown.Id);
                works.Add(unknown);
            }
            else
            {
                works.Add(work);
            }
        }

        // 内部の番号は、残した最後の番号と、残っているワークの番号の大きいほうから続ける（同じ番号を二度付けない）
        var lastNumber = Math.Max(loaded.LastWorkNumber, works.Count == 0 ? 0 : works.Max(w => w.Number.Value));
        return new LedgerDecision<IReadOnlyList<WorkId>>(lost, loaded with { Works = works, LastWorkNumber = lastNumber })
        {
            Writes = writes,
            Notices = [.. lost.Select(id => new LedgerNotice.Lost(id, WorkLostReason.RestartedOnAgv))],
        };
    }

    /// <summary>
    /// ローダーの「入庫した」：読んだ ID で記録する。読めないか、同じ ID のワークがあれば、仮の ID を付ける（通し番号を先に残す）。
    /// 入庫した時刻と待ち始めた時刻は、今。置ける数を超えても受け付け（知らせを正とする）、知らせに添える。
    /// </summary>
    /// <param name="setting">入庫したローダーの、ワークの設定。</param>
    public static LedgerDecision<WorkEntryResult> Enter(WorkLedgerSnapshot current, LoaderSerialNumber loader, ReadWorkId read, LoaderWorkSetting setting, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(setting);
        var nextNumber = current.LastTemporaryNumber + 1;
        (WorkId Id, TemporaryIdReason? Reason) assigned = read switch
        {
            WorkIdRead { Id: var id } when current.Works.All(w => w.Id != id) => (id, null),
            WorkIdRead { Id: var id } => (WorkDesignations.TemporaryId(nextNumber), new IdDuplicated(id)),
            WorkIdUnreadable => (WorkDesignations.TemporaryId(nextNumber), TemporaryIdReason.Unreadable),
            _ => throw new InvalidOperationException($"知らない、読んだ ID の様子です（{read}）。"),
        };

        List<LedgerWrite> writes = [];
        var next = current;
        if (assigned.Reason is not null)
        {
            writes.Add(new LedgerWrite.SaveTemporaryNumber(nextNumber));
            next = next with { LastTemporaryNumber = nextNumber };
        }

        // 変わらない内部の番号（入庫した順。ワークと一緒に、1つのまとまりで残す）
        var number = new WorkNumber(current.LastWorkNumber + 1);
        var work = new WorkRecord(number, assigned.Id, setting.Input, new OnLoader(loader), WorkEntrySource.Loader(loader), now, now, new AwaitingDesignation())
        {
            Origin = assigned.Reason is null ? WorkIdOrigin.Read : WorkIdOrigin.Temporary,
        };
        writes.Add(new LedgerWrite.SaveWork(work));
        writes.Add(new LedgerWrite.SaveWorkNumber(number.Value));
        next = (next with { Works = [.. next.Works, work], LastWorkNumber = number.Value }).Sorted();
        WorkEntryResult result = assigned.Reason is { } reason ? new WorkEnteredTemporarily(assigned.Id, reason) : new WorkEntered(assigned.Id);
        var onLoader = next.Works.Count(w => w.Location is OnLoader { Loader: var at } && at == loader);
        return new LedgerDecision<WorkEntryResult>(result, next)
        {
            Writes = writes,
            Notices = [new LedgerNotice.Entered(loader, result, onLoader, setting.Capacity)],
        };
    }

    /// <summary>
    /// 上位が「この装置の上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「上位からの搬送の頼み」）。
    /// 形は装置の出す形、所在は装置の上で加工中（加工の段階は知らない）、入庫のもとはその装置、入庫した時刻と待ち始めた時刻は今。
    /// 同じ ID のワークがあれば、仮の ID は付けずに断る（上位が ID を添えて頼んだものなので、別の名前では運ばない）。持てる数は確かめない。
    /// </summary>
    /// <param name="setting">その装置の、ワークの設定。</param>
    public static LedgerDecision<DeviceEntryResult> FoundOnDevice(WorkLedgerSnapshot current, DeviceSerialNumber device, WorkId work, DeviceWorkSetting setting, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(setting);
        if (current.Works.Any(w => w.Id == work))
        {
            return LedgerDecision.Unchanged(DeviceEntryResult.AlreadyRegistered, current);
        }

        var number = new WorkNumber(current.LastWorkNumber + 1);
        var found = new WorkRecord(number, work, setting.Output, new OnDevice(device, DeviceWorkPhase.Processing), WorkEntrySource.Device(device), now, now, new AwaitingDesignation());
        return new LedgerDecision<DeviceEntryResult>(DeviceEntryResult.Recorded, (current with { Works = [.. current.Works, found], LastWorkNumber = number.Value }).Sorted())
        {
            Writes = [new LedgerWrite.SaveWork(found), new LedgerWrite.SaveWorkNumber(number.Value)],
        };
    }

    /// <summary>
    /// 上位が「このローダーの上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
    /// 形はローダーの入庫する形、所在はローダーの上、入庫のもとはそのローダー、入庫した時刻と待ち始めた時刻は今（ローダーの「入庫した」と同じ記録）。
    /// 同じ ID のワークがあれば、仮の ID は付けずに断る（上位が ID を添えて頼んだものなので、別の名前では運ばない）。
    /// 置ける数は見ず、超えても知らせない（運ぶものと置く場所は、上位が決める）。
    /// </summary>
    /// <param name="setting">そのローダーの、ワークの設定。</param>
    public static LedgerDecision<LoaderEntryResult> FoundOnLoader(WorkLedgerSnapshot current, LoaderSerialNumber loader, WorkId work, LoaderWorkSetting setting, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(setting);
        if (current.Works.Any(w => w.Id == work))
        {
            return LedgerDecision.Unchanged(LoaderEntryResult.AlreadyRegistered, current);
        }

        var number = new WorkNumber(current.LastWorkNumber + 1);
        var found = new WorkRecord(number, work, setting.Input, new OnLoader(loader), WorkEntrySource.Loader(loader), now, now, new AwaitingDesignation());
        return new LedgerDecision<LoaderEntryResult>(LoaderEntryResult.Recorded, (current with { Works = [.. current.Works, found], LastWorkNumber = number.Value }).Sorted())
        {
            Writes = [new LedgerWrite.SaveWork(found), new LedgerWrite.SaveWorkNumber(number.Value)],
        };
    }

    /// <summary>
    /// ローダーの「取り出された」：そのローダーの上のワークなら記録から外し、予約も解く。
    /// ローダーの上にない（AGV が積んだあと、など）なら、推測で直さず、記録は変えずに知らせる（基本の原則2・5）。
    /// </summary>
    public static LedgerDecision<TakenOutResult> TakeOut(WorkLedgerSnapshot current, LoaderSerialNumber loader, WorkId work)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(work);
        if (current.FindReported(work) is not { } record)
        {
            return LedgerDecision.Unchanged(TakenOutResult.WorkNotFound, current);
        }

        if (record.Location is not OnLoader { Loader: var at } || at != loader)
        {
            return LedgerDecision.Unchanged(TakenOutResult.WorkNotOnLoader, current) with { Notices = [new LedgerNotice.TakenOutMismatch(loader, work)] };
        }

        return Removing(current, record, WorkRemovalCause.TakenOut, TakenOutResult.Removed);
    }

    /// <summary>人が取り除いたワークを、所在によらず記録から外し、予約も解く。</summary>
    public static LedgerDecision<WorkChangeResult> Remove(WorkLedgerSnapshot current, WorkId work)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(work);
        return current.Find(work) is { } record
            ? Removing(current, record, WorkRemovalCause.RemovedByUser, WorkChangeResult.Saved)
            : LedgerDecision.Unchanged(WorkChangeResult.NotFound, current);
    }

    private static LedgerDecision<TResult> Removing<TResult>(WorkLedgerSnapshot current, WorkRecord record, WorkRemovalCause cause, TResult result) =>
        new(result, current.Without(record.Id).ReleasingReservationOf(record.Id).RememberingRemoved(record))
        {
            Writes = [new LedgerWrite.DeleteWork(record.Id)],
            Notices = [new LedgerNotice.Removed(record, cause)],
        };
}
