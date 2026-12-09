using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>ワークの記録のまとまり（ID の順）と、最後に付けた仮の ID の通し番号、まだ使っていない「受け入れできる」の知らせ。</summary>
internal sealed record WorkLedgerSnapshot(IReadOnlyList<WorkRecord> Works, int LastTemporaryNumber)
{
    public static WorkLedgerSnapshot Empty { get; } = new([], 0);

    /// <summary>まだ使っていない「受け入れできる」の知らせ（相手ごとに1つまで）。</summary>
    public IReadOnlyList<AcceptanceSignal> Acceptances { get; init; } = [];

    /// <summary>予約した知らせ（ワークごとに1つまで。DB に残さない）。</summary>
    public IReadOnlyList<WorkReservation> Reservations { get; init; } = [];

    public WorkLedgerSnapshot Sorted() => this with { Works = [.. Works.OrderBy(w => w.Id.Value, StringComparer.Ordinal)] };
}

/// <summary>ワークの記録を残す先。</summary>
internal interface IWorkLedgerRepository
{
    Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken);

    /// <summary>加えるか、同じ ID の記録を書き換える。</summary>
    Task SaveWorkAsync(WorkRecord work, CancellationToken cancellationToken);

    /// <summary>最後に付けた仮の ID の通し番号を残す（再起動しても、続きから付ける）。</summary>
    Task SaveTemporaryNumberAsync(int number, CancellationToken cancellationToken);

    Task DeleteWorkAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>ワークの ID を変える（古い ID の記録を消し、新しい ID で残す。1つのまとまりで）。</summary>
    Task RenameWorkAsync(WorkId before, WorkRecord after, CancellationToken cancellationToken);

    /// <summary>「受け入れできる」の知らせを残す（同じ相手のものは書き換える）。</summary>
    Task SaveAcceptanceAsync(AcceptanceSignal acceptance, CancellationToken cancellationToken);

    /// <summary>使い切った「受け入れできる」の知らせを消す。</summary>
    Task DeleteAcceptanceAsync(WorkAcceptor acceptor, CancellationToken cancellationToken);
}

/// <summary>
/// ワークの記録（入庫と指定）。記録はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// 知らせ（仮の ID、置ける数を超えた）は、ロックの外で出す。ワークの設定は、ロックを取らずに読む（読んだときの写し）。
/// </summary>
internal sealed class WorkLedger(IWorkLedgerRepository repository, IWorkSettings settings, IEventPublisher publisher, TimeProvider timeProvider)
    : IWorkLedger, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile WorkLedgerSnapshot _ledger = WorkLedgerSnapshot.Empty;

    /// <summary>ワークの設定に、サイズを使っているかを答える口をつなぐ（組み立てのとき。使っているサイズを消させない）。</summary>
    public void AttachToSettings()
    {
        if (settings is IWorkSettingsUsage usage)
        {
            usage.WatchSizeUsage(size => _ledger.Works.Any(w => w.Stage is WorkDesignated { Size: var used } && used == size));
        }
    }

    /// <summary>残してある記録を読む（起動のとき）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        List<WorkId> lostOnRestart = [];
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var loaded = (await repository.LoadAsync(cancellationToken).ConfigureAwait(false)).Sorted();

            // 積んだ搬送は残らないので、AGV の中にあったワークは所在不明にする（消耗品と同じ。基本の原則2）
            List<WorkRecord> works = [];
            foreach (var work in loaded.Works)
            {
                if (work.Location is InAgv)
                {
                    var lost = work with { Location = new WorkLocationUnknown(WorkLostReason.RestartedOnAgv) };
                    await repository.SaveWorkAsync(lost, cancellationToken).ConfigureAwait(false);
                    lostOnRestart.Add(lost.Id);
                    works.Add(lost);
                }
                else
                {
                    works.Add(work);
                }
            }

            _ledger = loaded with { Works = works };
        }
        finally
        {
            _gate.Release();
        }

        foreach (var work in lostOnRestart)
        {
            await publisher.PublishAsync(new WorkLost(EventMetadata.Start($"work:{work}", timeProvider), work, WorkLostReason.RestartedOnAgv), CancellationToken.None).ConfigureAwait(false);
        }
    }

    public IReadOnlyList<WorkRecord> Works() => _ledger.Works;

    public async Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(read);
        if (settings.Loaders().FirstOrDefault(l => l.Registration.SerialNumber == loader) is not { Setting: LoaderConfigured { Setting: var loaderSetting } })
        {
            return new EntryLoaderUnknown(loader);
        }

        WorkEntryResult result;
        int onLoader;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            var now = timeProvider.GetUtcNow();
            (WorkId Id, TemporaryIdReason? Reason) assigned = read switch
            {
                WorkIdRead { Id: var id } when current.Works.All(w => w.Id != id) => (id, null),
                WorkIdRead { Id: var id } => (WorkDesignations.TemporaryId(current.LastTemporaryNumber + 1), new IdDuplicated(id)),
                WorkIdUnreadable => (WorkDesignations.TemporaryId(current.LastTemporaryNumber + 1), TemporaryIdReason.Unreadable),
                _ => throw new InvalidOperationException($"知らない、読んだ ID の様子です（{read}）。"),
            };
            var next = current;
            if (assigned.Reason is not null)
            {
                await repository.SaveTemporaryNumberAsync(current.LastTemporaryNumber + 1, cancellationToken).ConfigureAwait(false);
                next = next with { LastTemporaryNumber = current.LastTemporaryNumber + 1 };
            }

            var work = new WorkRecord(assigned.Id, loaderSetting.Input, new OnLoader(loader), loader, now, now, new AwaitingDesignation())
            {
                Origin = assigned.Reason is null ? WorkIdOrigin.Read : WorkIdOrigin.Temporary,
            };
            await repository.SaveWorkAsync(work, cancellationToken).ConfigureAwait(false);
            _ledger = (next with { Works = [.. next.Works, work] }).Sorted();
            onLoader = _ledger.Works.Count(w => w.Location is OnLoader { Loader: var l } && l == loader);
            result = assigned.Reason is { } reason ? new WorkEnteredTemporarily(assigned.Id, reason) : new WorkEntered(assigned.Id);
        }
        finally
        {
            _gate.Release();
        }

        // 知らせは、ロックの外で出す
        var metadata = EventMetadata.Start($"work-entry:{loader}", timeProvider);
        if (result is WorkEnteredTemporarily temporary)
        {
            await publisher.PublishAsync(new WorkGivenTemporaryId(metadata, temporary.Work, loader, temporary.Reason), CancellationToken.None).ConfigureAwait(false);
        }

        if (onLoader > loaderSetting.Capacity)
        {
            await publisher.PublishAsync(new LoaderOverfilled(metadata, loader, onLoader, loaderSetting.Capacity), CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(size);
        ArgumentNullException.ThrowIfNull(priority);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            if (current.Works.FirstOrDefault(w => w.Id == work) is not { } record)
            {
                return DesignationResult.WorkNotFound;
            }

            if (record.Stage is not AwaitingDesignation)
            {
                return DesignationResult.AlreadyDesignated;
            }

            if (settings.Recipes().FirstOrDefault(r => r.Id == recipe) is not { } found)
            {
                return DesignationResult.RecipeNotFound;
            }

            if (!settings.Sizes().Contains(size))
            {
                return DesignationResult.SizeNotFound;
            }

            if (settings.Loaders().FirstOrDefault(l => l.Registration.SerialNumber == record.EntryLoader) is not { Setting: LoaderConfigured { Setting: var loaderSetting } })
            {
                throw new InvalidOperationException($"ワーク {work} を入庫したローダー {record.EntryLoader} の設定がありません。");
            }

            var fit = WorkDesignations.FormsFit(record.Form, loaderSetting.Output, found, settings.DeviceSettings().ToDictionary(d => d.Device));
            if (fit != DesignationResult.Designated)
            {
                return fit;
            }

            // レシピは写して持つ（Recipe は変えられない型なので、そのまま持てば写しになる）。待ち始めた時刻は、指定した時刻
            var designated = record with { Stage = new WorkDesignated(found, size, priority, 0), WaitingSince = timeProvider.GetUtcNow() };
            await repository.SaveWorkAsync(designated, cancellationToken).ConfigureAwait(false);
            _ledger = (current with { Works = [.. current.Works.Where(w => w.Id != work), designated] }).Sorted();
        }
        finally
        {
            _gate.Release();
        }

        await PublishWaitingChangedAsync($"work:{work}").ConfigureAwait(false);
        return DesignationResult.Designated;
    }

    public Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(priority);
        return ChangeAndPublishAsync(
            $"work:{work}",
            async current =>
            {
                if (current.Works.FirstOrDefault(w => w.Id == work) is not { } record)
                {
                    return (WorkChangeResult.NotFound, current);
                }

                if (record.Stage is not WorkDesignated designated)
                {
                    return (WorkChangeResult.NotDesignated, current);
                }

                var changed = record with { Stage = designated with { Priority = priority } };
                await repository.SaveWorkAsync(changed, cancellationToken).ConfigureAwait(false);
                return (WorkChangeResult.Saved, current with { Works = [.. current.Works.Where(w => w.Id != work), changed] });
            },
            cancellationToken);
    }

    public Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        ArgumentNullException.ThrowIfNull(actual);
        return ChangeAndPublishAsync(
            $"work:{actual}",
            async current =>
            {
                if (current.Works.FirstOrDefault(w => w.Id == temporary) is not { } record)
                {
                    return (WorkChangeResult.NotFound, current);
                }

                if (record.Origin != WorkIdOrigin.Temporary)
                {
                    return (WorkChangeResult.NotTemporary, current);
                }

                if (current.Works.Any(w => w.Id == actual))
                {
                    return (WorkChangeResult.AlreadyRegistered, current);
                }

                var renamed = record with { Id = actual, Origin = WorkIdOrigin.Read };
                await repository.RenameWorkAsync(temporary, renamed, cancellationToken).ConfigureAwait(false);

                // 予約も、新しい ID に付け替える
                return (WorkChangeResult.Saved, current with
                {
                    Works = [.. current.Works.Where(w => w.Id != temporary), renamed],
                    Reservations = [.. current.Reservations.Select(r => r.Work == temporary ? r with { Work = actual } : r)],
                });
            },
            cancellationToken);
    }

    public Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAndPublishAsync(
            $"work:{work}",
            async current =>
            {
                if (!current.Works.Any(w => w.Id == work))
                {
                    return (WorkChangeResult.NotFound, current);
                }

                // 予約も解く（取っておいた知らせは、ほかのワークが使える）
                await repository.DeleteWorkAsync(work, cancellationToken).ConfigureAwait(false);
                return (WorkChangeResult.Saved, current with { Works = [.. current.Works.Where(w => w.Id != work)], Reservations = [.. current.Reservations.Where(r => r.Work != work)] });
            },
            cancellationToken);
    }

    public IReadOnlyList<AcceptanceSignal> Acceptances() => _ledger.Acceptances;

    public Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return settings.DeviceSettings().Any(d => d.Device == device)
            ? RecordAcceptanceAsync(WorkAcceptor.Device(device), cancellationToken)
            : Task.FromResult(SignalResult.NotWorkEquipment);
    }

    public Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return settings.Loaders().Any(l => l.Registration.SerialNumber == loader && l.Setting is LoaderConfigured)
            ? RecordAcceptanceAsync(WorkAcceptor.Loader(loader), cancellationToken)
            : Task.FromResult(SignalResult.NotWorkEquipment);
    }

    public async Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            if (current.Works.FirstOrDefault(w => w.Id == work) is not { } record)
            {
                return ProcessingFinishedResult.WorkNotFound;
            }

            if (record.Location is not OnDevice { Device: var at, Phase: var phase } || at != device)
            {
                return ProcessingFinishedResult.WorkNotOnDevice;
            }

            if (phase == DeviceWorkPhase.Finished)
            {
                return ProcessingFinishedResult.AlreadyFinished;
            }

            if (record.Stage is not WorkDesignated designated)
            {
                throw new InvalidOperationException($"装置 {device} の上のワーク {work} に、レシピの指定がありません。");
            }

            // 出す形がわからなければ、推測で決めない（基本の原則2）
            if (settings.DeviceSettings().FirstOrDefault(d => d.Device == device) is not { } deviceSetting)
            {
                return ProcessingFinishedResult.DeviceNotHandlingWorks;
            }

            // 工程を1つ進め、形を装置の出す形にし、待ち始めた時刻を知らせの時刻にする（次の工程へ運ぶのを待つ）
            var finished = record with
            {
                Form = deviceSetting.Output,
                Location = new OnDevice(device, DeviceWorkPhase.Finished),
                Stage = designated with { CompletedSteps = designated.CompletedSteps + 1 },
                WaitingSince = timeProvider.GetUtcNow(),
            };
            await repository.SaveWorkAsync(finished, cancellationToken).ConfigureAwait(false);
            _ledger = (current with { Works = [.. current.Works.Where(w => w.Id != work), finished] }).Sorted();
        }
        finally
        {
            _gate.Release();
        }

        await PublishWaitingChangedAsync($"device:{device}").ConfigureAwait(false);
        return ProcessingFinishedResult.Recorded;
    }

    public IReadOnlyList<WorkReservation> Reservations() => _ledger.Reservations;

    public async Task<ReservationResult> ReserveAsync(WorkId work, WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(acceptor);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            if (current.Works.FirstOrDefault(w => w.Id == work) is not { } record
                || record.NextAcceptors().Count == 0
                || current.Reservations.Any(r => r.Work == work))
            {
                return ReservationResult.WorkNotWaiting;
            }

            if (!record.NextAcceptors().Contains(acceptor))
            {
                return ReservationResult.NotNextDestination;
            }

            if (!current.Acceptances.Any(a => a.Acceptor == acceptor) || current.Reservations.Any(r => r.Acceptor == acceptor))
            {
                return ReservationResult.AcceptanceNotOpen;
            }

            // 予約は DB に残さない（再起動したら、知らせはまだ使っていないに戻る）
            _ledger = current with { Reservations = [.. current.Reservations, new WorkReservation(work, acceptor)] };
            return ReservationResult.Reserved;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReleaseAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        bool released;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            released = current.Reservations.Any(r => r.Work == work);
            if (released)
            {
                _ledger = current with { Reservations = [.. current.Reservations.Where(r => r.Work != work)] };
            }
        }
        finally
        {
            _gate.Release();
        }

        if (released)
        {
            await PublishWaitingChangedAsync($"work:{work}").ConfigureAwait(false);
        }
    }

    /// <summary>受け渡しの許可を出してよいか（ワークが、受け渡しの相手のところにあるか）を、今の記録で確かめる。</summary>
    /// <param name="partner">受け渡しの相手（積むときは、ワークのいる装置かローダー）。</param>
    internal WorkTransferRefusal? CheckTransfer(WorkId work, TransportId transport, TransferSide side, WorkAcceptor partner)
    {
        if (_ledger.Works.FirstOrDefault(w => w.Id == work) is not { } record)
        {
            return WorkTransferRefusal.WorkNotFound;
        }

        var there = (side, record.Location, partner) switch
        {
            (TransferSide.Load, OnLoader { Loader: var at }, LoaderAcceptor { SerialNumber: var to }) => at == to,
            (TransferSide.Load, OnDevice { Device: var at, Phase: DeviceWorkPhase.Finished }, DeviceAcceptor { SerialNumber: var to }) => at == to,
            (TransferSide.Unload, InAgv { LoadedBy: var by }, _) => by == transport,
            (TransferSide.Load or TransferSide.Unload, _, _) => false,
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "知らない受け渡しの向きです。"),
        };
        return there ? null : WorkTransferRefusal.WorkNotThere;
    }

    /// <summary>積んだ：ワークを、その搬送の AGV の中にする。</summary>
    internal Task LoadedAsync(WorkId work, TransportId transport, CancellationToken cancellationToken) =>
        MoveAsync(work, _ => new InAgv(transport), consumeAcceptance: false, cancellationToken);

    /// <summary>
    /// 降ろした：装置なら「装置の上で加工中」、ローダーなら「ローダーの上（出庫した）」にし、予約した知らせを使い切る（消す）。
    /// </summary>
    internal Task UnloadedAsync(WorkId work, WorkAcceptor partner, CancellationToken cancellationToken) =>
        MoveAsync(
            work,
            _ => partner switch
            {
                DeviceAcceptor { SerialNumber: var device } => new OnDevice(device, DeviceWorkPhase.Processing),
                LoaderAcceptor { SerialNumber: var loader } => new OnLoader(loader),
                _ => throw new ArgumentOutOfRangeException(nameof(partner), partner, "知らない受け渡しの相手です。"),
            },
            consumeAcceptance: true,
            cancellationToken);

    /// <summary>所在不明にする（運ばない）。予約は解く（知らせは、ほかのワークが使える）。</summary>
    internal async Task MarkLostAsync(WorkId work, WorkLostReason reason, CancellationToken cancellationToken)
    {
        await MoveAsync(work, _ => new WorkLocationUnknown(reason), consumeAcceptance: false, cancellationToken, releaseReservation: true).ConfigureAwait(false);
        await PublishWaitingChangedAsync($"work:{work}").ConfigureAwait(false);
    }

    /// <summary>ワークの所在を変えて保存する。知らせを使い切るときは、予約した知らせを消す。ワークがなければ何もしない。</summary>
    private async Task MoveAsync(WorkId work, Func<WorkRecord, WorkLocation> to, bool consumeAcceptance, CancellationToken cancellationToken, bool releaseReservation = false)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            if (current.Works.FirstOrDefault(w => w.Id == work) is not { } record)
            {
                return;
            }

            var moved = record with { Location = to(record) };
            await repository.SaveWorkAsync(moved, cancellationToken).ConfigureAwait(false);
            var next = current with { Works = [.. current.Works.Where(w => w.Id != work), moved] };
            if (consumeAcceptance && current.Reservations.FirstOrDefault(r => r.Work == work) is { } reservation)
            {
                await repository.DeleteAcceptanceAsync(reservation.Acceptor, cancellationToken).ConfigureAwait(false);
                next = next with
                {
                    Acceptances = [.. next.Acceptances.Where(a => a.Acceptor != reservation.Acceptor)],
                    Reservations = [.. next.Reservations.Where(r => r.Work != work)],
                };
            }
            else if (releaseReservation)
            {
                next = next with { Reservations = [.. next.Reservations.Where(r => r.Work != work)] };
            }

            _ledger = next.Sorted();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>「受け入れできる」の知らせを覚える。まだ使っていない同じ知らせがあれば、1回とみなす（時刻も変えない）。</summary>
    private async Task<SignalResult> RecordAcceptanceAsync(WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _ledger;
            if (current.Acceptances.Any(a => a.Acceptor == acceptor))
            {
                return SignalResult.AlreadyRecorded;
            }

            var acceptance = new AcceptanceSignal(acceptor, timeProvider.GetUtcNow());
            await repository.SaveAcceptanceAsync(acceptance, cancellationToken).ConfigureAwait(false);
            _ledger = current with { Acceptances = [.. current.Acceptances, acceptance] };
        }
        finally
        {
            _gate.Release();
        }

        await PublishWaitingChangedAsync(acceptor switch
        {
            DeviceAcceptor { SerialNumber: var device } => $"device:{device}",
            LoaderAcceptor { SerialNumber: var loader } => $"loader:{loader}",
            _ => throw new InvalidOperationException($"知らない、受け入れる相手です（{acceptor}）。"),
        }).ConfigureAwait(false);
        return SignalResult.Recorded;
    }

    /// <summary>運ぶのを待っているワークか知らせが変わったことを、ロックの外で知らせる（保存してから）。</summary>
    private Task PublishWaitingChangedAsync(string correlation) =>
        publisher.PublishAsync(new WorkWaitingChanged(EventMetadata.Start(correlation, timeProvider)), CancellationToken.None);

    /// <summary>記録を変え、保存できたら（<see cref="WorkChangeResult.Saved"/>）、ロックの外で知らせる。</summary>
    private async Task<WorkChangeResult> ChangeAndPublishAsync(
        string correlation,
        Func<WorkLedgerSnapshot, Task<(WorkChangeResult Result, WorkLedgerSnapshot Next)>> change,
        CancellationToken cancellationToken)
    {
        var result = await ChangeAsync(change, cancellationToken).ConfigureAwait(false);
        if (result == WorkChangeResult.Saved)
        {
            await PublishWaitingChangedAsync(correlation).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>記録を変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private async Task<WorkChangeResult> ChangeAsync(
        Func<WorkLedgerSnapshot, Task<(WorkChangeResult Result, WorkLedgerSnapshot Next)>> change,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (result, next) = await change(_ledger).ConfigureAwait(false);
            _ledger = next.Sorted();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
