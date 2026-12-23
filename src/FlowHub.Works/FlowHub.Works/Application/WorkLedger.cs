using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>ワークの記録を残す先。</summary>
internal interface IWorkLedgerRepository
{
    Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 1つの判断で書くもの（<see cref="LedgerWrite"/>）を、順に、1つのまとまり（1つのトランザクション）で残す。途中で失敗したら、どれも残さない。
    /// </summary>
    Task SaveAsync(IReadOnlyList<LedgerWrite> writes, CancellationToken cancellationToken);
}

/// <summary>
/// ワークの記録（入庫と指定、知らせ、予約、受け渡しで所在を変えること）。判断は Domain の純粋な関数（<see cref="WorkEntries"/>、<see cref="WorkDesignations"/>、
/// <see cref="WorkCorrections"/>、<see cref="WorkSignals"/>、<see cref="WorkMovements"/>）が決め、この窓口は、ロックを取って決めたことを実行するだけにする。
/// ロックを取る入り口は、すべて <see cref="ChangeAsync{TResult}(Func{WorkLedgerSnapshot, CancellationToken, Task{LedgerDecision{TResult}}}, CancellationToken)"/> を通す：
/// 決めたことを先に保存し（保存に失敗したら、メモリは変えない）、記録を入れ替え、ロックを外してから知らせる。
/// ワークの設定は、ロックを取らずに読む（読んだときの写し）。
/// </summary>
internal sealed class WorkLedger(IWorkLedgerRepository repository, IWorkSettings settings, IEventPublisher publisher, TimeProvider timeProvider)
    : IWorkLedger, IWorkLedgerLock, IWorkTransferLedger, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile WorkLedgerSnapshot _ledger = WorkLedgerSnapshot.Empty;

    /// <summary>
    /// ローダーと装置を「ワークが使っている」の数え方（組み立てが決めて渡す。既定は、予定も数える＝このシステムが運ぶ先を決めるとき）。
    /// </summary>
    public WorkUsageCounting Counting { get; init; } = WorkUsageCounting.PresentAndPlanned;

    /// <summary>
    /// ワークの設定に、この記録をつなぐ（組み立てのとき。使っているサイズを消させず、使っているローダー・装置を消させない、形を変えさせない、
    /// ワークの設定を外させない）。使っているかは、この記録のロックの中で確かめる（<see cref="IWorkLedgerLock"/>）。
    /// </summary>
    public void AttachToSettings()
    {
        if (settings is IWorkSettingsUsage usage)
        {
            usage.WatchUsage(this);
        }
    }

    /// <summary>
    /// ロックを取ったまま、今の記録を渡して行う（ワークの設定が、使っているかを確かめてから変え終えるまで、記録を変えさせない）。
    /// 記録の判断は、ワークの設定をロックの中で読むので、変え終えたあとの設定で判断する。
    /// </summary>
    async Task<TResult> IWorkLedgerLock.WhileLockedAsync<TResult>(Func<WorksInUse, Task<TResult>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action(new WorksInUse(_ledger, Counting)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>残してある記録を読む（起動のとき）。AGV の中にあったワークは、所在不明にして知らせる。</summary>
    public Task LoadAsync(CancellationToken cancellationToken) =>
        ChangeAsync(
            async (_, token) => WorkEntries.Restart((await repository.LoadAsync(token).ConfigureAwait(false)).Sorted()),
            cancellationToken);

    public IReadOnlyList<WorkRecord> Works() => _ledger.Works;

    public IReadOnlyList<AcceptanceSignal> Acceptances() => _ledger.Acceptances;

    public Task<int> ForgetAcceptancesAsync(CancellationToken cancellationToken) =>
        ChangeAsync((current, _) => Task.FromResult(WorkSignals.ForgetAcceptances(current)), cancellationToken);

    public IReadOnlyList<WorkReservation> Reservations() => _ledger.Reservations;

    public IReadOnlyDictionary<WorkNumber, WorkId> RemovedWorks() => _ledger.RemovedWorks.ToDictionary(r => r.Number, r => r.LastId);

    /// <summary>記録から外したワークなら、外したときの ID（覚えていなければ null）。</summary>
    public WorkId? RemovedIdOf(WorkNumber work) => _ledger.RemovedWorks.LastOrDefault(r => r.Number == work)?.LastId;

    public Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(read);

        // ローダーの設定は、ロックの中で読む（ローダーを消すときは、このロックを取ったまま確かめて消すので、消したあとの設定を読む）
        return ChangeAsync(
            current => settings.ConfiguredLoaders().TryGetValue(loader, out var loaderSetting)
                ? WorkEntries.Enter(current, loader, read, loaderSetting, timeProvider.GetUtcNow())
                : LedgerDecision.Unchanged<WorkEntryResult>(new EntryLoaderUnknown(loader), current) with { Notices = [new LedgerNotice.EntryFromUnknownLoader(loader, read)] },
            cancellationToken);
    }

    public Task<FoundOnDeviceResult> ReportFoundOnDeviceAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);

        // 装置のワークの設定は、ロックの中で読む（設定を外すときは、このロックを取ったまま確かめて外すので、外したあとの設定を読む）
        return ChangeAsync(
            current => settings.DeviceSettings().FirstOrDefault(d => d.Device == device) is { } setting
                ? WorkEntries.FoundOnDevice(current, device, work, setting, timeProvider.GetUtcNow())
                : LedgerDecision.Unchanged(FoundOnDeviceResult.DeviceNotHandlingWorks, current),
            cancellationToken);
    }

    public Task<FoundOnLoaderResult> ReportFoundOnLoaderAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(work);

        // ローダーの設定は、ロックの中で読む（ローダーを消すときは、このロックを取ったまま確かめて消すので、消したあとの設定を読む）
        return ChangeAsync(
            current => settings.ConfiguredLoaders().TryGetValue(loader, out var loaderSetting)
                ? WorkEntries.FoundOnLoader(current, loader, work, loaderSetting, timeProvider.GetUtcNow())
                : LedgerDecision.Unchanged(FoundOnLoaderResult.LoaderNotHandlingWorks, current),
            cancellationToken);
    }

    public Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken) =>
        DesignateByAsync(DesignationSource.Screen, work, recipe, size, priority, cancellationToken);

    public Task<DesignationResult> DesignateAsUpstreamAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken) =>
        DesignateByAsync(DesignationSource.Upstream, work, recipe, size, priority, cancellationToken);

    private Task<DesignationResult> DesignateByAsync(DesignationSource by, WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(size);
        ArgumentNullException.ThrowIfNull(priority);
        return ChangeAsync(current => WorkDesignations.Designate(current, work, recipe, size, priority, SettingsView(), timeProvider.GetUtcNow(), by), cancellationToken);
    }

    public Task<DesignationWithdrawal> WithdrawDesignationAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAsync(current => WorkDesignations.Withdraw(current, work, timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(priority);
        return ChangeAsync(current => WorkDesignations.ChangePriority(current, work, priority), cancellationToken);
    }

    public Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(temporary);
        ArgumentNullException.ThrowIfNull(actual);
        if (actual.HasTemporaryPrefix)
        {
            // 仮の ID の頭で始まる ID は、読めなかったのと同じ（仮の ID と見分けがつかなくなる）。入れ方の誤りとして断る（何も変えない）
            throw new ArgumentException($"「{WorkId.TemporaryPrefix}」で始まる ID は、仮の ID だけが使います。本当の ID を入れてください。", nameof(actual));
        }

        return ChangeAsync(current => WorkDesignations.ReplaceTemporaryId(current, temporary, actual), cancellationToken);
    }

    public Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAsync(current => WorkEntries.Remove(current, work), cancellationToken);
    }

    public Task<TakenOutResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAsync(current => WorkEntries.TakeOut(current, loader, work), cancellationToken);
    }

    public Task<LocationCorrectionResult> CorrectLocationAsync(WorkId work, WorkLocation location, int completedSteps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(location);
        if (location is not (OnLoader or OnDevice { Phase: DeviceWorkPhase.Processing or DeviceWorkPhase.Finished }))
        {
            throw new ArgumentException($"直す所在は、ローダーの上か、装置の上で加工中・加工が終わった、のどれかです（{location}）。", nameof(location));
        }

        return ChangeAsync(current => WorkCorrections.Correct(current, work, location, completedSteps, SettingsView(), timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<LocationCorrectionResult> CorrectPlaceAsync(WorkId work, WorkAcceptor place, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(place);
        return ChangeAsync(current => WorkCorrections.CorrectPlace(current, work, place, SettingsView(), timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return settings.DeviceSettings().FirstOrDefault(d => d.Device == device) is { } setting
            ? ChangeAsync(current => WorkSignals.RecordDeviceAcceptance(current, device, setting.Capacity, timeProvider.GetUtcNow()), cancellationToken)
            : Task.FromResult(SignalResult.NotWorkEquipment);
    }

    public Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return settings.ConfiguredLoaders().ContainsKey(loader)
            ? ChangeAsync(current => WorkSignals.RecordAcceptance(current, WorkAcceptor.Loader(loader), timeProvider.GetUtcNow()), cancellationToken)
            : Task.FromResult(SignalResult.NotWorkEquipment);
    }

    public Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAsync(
            current => WorkSignals.FinishProcessing(current, device, work, settings.DeviceSettings().ToDictionary(d => d.Device), timeProvider.GetUtcNow()),
            cancellationToken);
    }

    public Task<ReservationResult> ReserveAsync(WorkNumber work, WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(acceptor);
        return ChangeByNumberAsync(work, (current, id) => WorkSignals.Reserve(current, id, acceptor), ReservationResult.WorkNotWaiting, cancellationToken);
    }

    public Task ReleaseAsync(WorkNumber work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ChangeByNumberAsync(work, WorkSignals.Release, false, cancellationToken);
    }

    /// <summary>
    /// 受け渡しの許可を出してよいか（ワークが、受け渡しの相手のところにあるか）を、今の記録で確かめる。よければ、許可で伝える今のワークの ID を返す
    /// （ID を直したあとの受け渡しには、新しい ID を伝える）。
    /// </summary>
    /// <param name="partner">受け渡しの相手（積むときは、ワークのいる装置かローダー）。</param>
    /// <param name="current">ワークの記録にあれば、今の ID（だめなときも、知らせに添えるため）。</param>
    /// <param name="directedByHost">上位の頼みの搬送か（装置の上のワークを、加工の段階によらず積ませる）。</param>
    /// <returns>よければ null、だめならそのわけ。</returns>
    public WorkTransferRefusal? CheckTransfer(WorkNumber work, TransportId transport, TransferSide side, WorkAcceptor partner, bool directedByHost, out WorkId? current)
    {
        var ledger = _ledger;
        current = ledger.Find(work)?.Id;
        return current is null ? WorkTransferRefusal.WorkNotFound : WorkMovements.CheckTransfer(ledger, current, transport, side, partner, directedByHost);
    }

    /// <summary>積んだ：ワークを、その搬送の AGV の中にする。</summary>
    public Task LoadedAsync(WorkNumber work, TransportId transport, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.Loaded(current, id, transport), false, cancellationToken);

    /// <summary>上位の頼みの搬送で積んだ：ワークをその搬送の AGV の中にし、形を、積んだところの設定に合わせる。</summary>
    public Task LoadedAsDirectedByHostAsync(WorkNumber work, TransportId transport, WorkAcceptor from, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(
            work,
            (current, id) => WorkMovements.LoadedAsDirectedByHost(
                current, id, transport, from, settings.DeviceSettings().ToDictionary(d => d.Device), settings.ConfiguredLoaders()),
            false,
            cancellationToken);

    /// <summary>降ろした：装置なら「装置の上で加工中」、ローダーなら「ローダーの上（出庫した）」にし、予約した知らせを使い切る（消す）。</summary>
    public Task UnloadedAsync(WorkNumber work, WorkAcceptor partner, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.Unloaded(current, id, partner), false, cancellationToken);

    /// <summary>加工のリクエストに使う、そのワークの今の工程のデバイスデータの名前（その装置が今の工程にないか、ワークがなければ null）。</summary>
    /// <param name="current">ワークの記録にあれば、リクエストで伝える今の ID（同じ記録から読む）。</param>
    public DeviceDataName? DeviceDataFor(WorkNumber work, DeviceSerialNumber device, out WorkId? current)
    {
        var ledger = _ledger;
        current = ledger.Find(work)?.Id;
        return current is null ? null : WorkMovements.DeviceDataFor(ledger, current, device);
    }

    /// <summary>加工のリクエストを断られたか、返事がなかった：装置の上で加工中のワークを、要確認にする（自動で出し直さない）。</summary>
    public Task MarkProcessingNeedsCheckAsync(WorkNumber work, DeviceSerialNumber device, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.MarkProcessingNeedsCheck(current, id, device), false, cancellationToken);

    /// <summary>加工のリクエストを出し直して、装置が受けた：装置の上で要確認のワークを、加工中にする。</summary>
    public Task MarkProcessingAsync(WorkNumber work, DeviceSerialNumber device, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.MarkProcessing(current, id, device), false, cancellationToken);

    /// <summary>所在不明にする（運ばない）。予約は解く（知らせは、ほかのワークが使える）。</summary>
    public Task MarkLostAsync(WorkNumber work, WorkLostReason reason, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.MarkLost(current, id, reason), false, cancellationToken);

    /// <summary>受け渡しの途中で取りやめた：所在不明にして、所在不明にしたことを知らせる（ワークがなければ、何もしない）。</summary>
    public Task InterruptTransferAsync(WorkNumber work, TransportId transport, CancellationToken cancellationToken) =>
        ChangeByNumberAsync(work, (current, id) => WorkMovements.InterruptTransfer(current, id, transport), false, cancellationToken);

    public void Dispose() => _gate.Dispose();

    /// <summary>判断に要る、ワークの設定の写し（ロックを取らずに読む）。</summary>
    private WorkSettingsView SettingsView() => new(
        settings.DesignationSource(),
        settings.Recipes(),
        settings.Sizes(),
        settings.DeviceSettings().ToDictionary(d => d.Device),
        settings.ConfiguredLoaders());

    /// <summary>記録を変える（判断は、副作用のない関数）。</summary>
    private Task<TResult> ChangeAsync<TResult>(Func<WorkLedgerSnapshot, LedgerDecision<TResult>> decide, CancellationToken cancellationToken) =>
        ChangeAsync((current, _) => Task.FromResult(decide(current)), cancellationToken);

    /// <summary>
    /// 変わらない内部の番号で指したワークの記録を変える。ロックの中で、番号から今の ID を引いてから決める（ID を直したあとも、同じワークを指す）。
    /// ワークが記録になければ、何も変えずに <paramref name="missing"/> を返す。
    /// </summary>
    private Task<TResult> ChangeByNumberAsync<TResult>(WorkNumber work, Func<WorkLedgerSnapshot, WorkId, LedgerDecision<TResult>> decide, TResult missing, CancellationToken cancellationToken) =>
        ChangeAsync(current => current.Find(work) is { } record ? decide(current, record.Id) : LedgerDecision.Unchanged(missing, current), cancellationToken);

    /// <summary>
    /// 記録を変える、ただ1つの包み。1つずつ順に行い、ロックの中で決めて、決めたことを1回で（1つのトランザクションで）保存し、
    /// 保存できたときだけメモリを入れ替える（保存に失敗したら、DB にもメモリにも何も残さない）。知らせは、ロックを外してから、決めた順に出す（保存してから）。
    /// </summary>
    private async Task<TResult> ChangeAsync<TResult>(Func<WorkLedgerSnapshot, CancellationToken, Task<LedgerDecision<TResult>>> decide, CancellationToken cancellationToken)
    {
        LedgerDecision<TResult> decision;
        IReadOnlyList<WorkLocationChange> moved;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = _ledger;
            decision = await decide(before, cancellationToken).ConfigureAwait(false);
            if (decision.Writes.Count > 0)
            {
                await repository.SaveAsync(decision.Writes, cancellationToken).ConfigureAwait(false);
            }

            _ledger = decision.Next.Sorted();

            // 所在の変わったワークは、どの入り口から変えても、ここで拾う（知らせるのは、ロックを外してから）
            moved = WorkLocationChanges.Between(before, _ledger);
        }
        finally
        {
            _gate.Release();
        }

        foreach (var change in moved)
        {
            await PublishAsync(new WorkLocationChanged(EventMetadata.CreateRoot(CorrelationIds.Of("work", change.Work.Id), timeProvider), change.Work.Id, change.Work.Number, change.Before, change.Work.Location)).ConfigureAwait(false);
        }

        foreach (var notice in decision.Notices)
        {
            await PublishNoticeAsync(notice).ConfigureAwait(false);
        }

        return decision.Result;
    }

    /// <summary>知らせをイベントにして出す（ロックの外で）。</summary>
    private async Task PublishNoticeAsync(LedgerNotice notice)
    {
        switch (notice)
        {
            case LedgerNotice.WaitingChanged { Correlation: var correlation }:
                await PublishAsync(new WorkWaitingChanged(EventMetadata.CreateRoot(correlation, timeProvider))).ConfigureAwait(false);
                break;
            case LedgerNotice.Entered entered:
                // 仮の ID と、置ける数を超えたことは、1つの入庫の流れとして同じ相関 ID で出す（イベント ID は、知らせごとに別々）
                var entry = CorrelationIds.Of("work-entry", entered.Loader);
                if (entered.Result is WorkEnteredTemporarily temporary)
                {
                    await PublishAsync(new WorkGivenTemporaryId(EventMetadata.CreateRoot(entry, timeProvider), temporary.Work, entered.Loader, temporary.Reason)).ConfigureAwait(false);
                }

                if (entered.Overfilled)
                {
                    await PublishAsync(new LoaderOverfilled(EventMetadata.CreateRoot(entry, timeProvider), entered.Loader, entered.OnLoader, entered.Capacity)).ConfigureAwait(false);
                }

                break;
            case LedgerNotice.Removed { Work: var removed, Cause: var cause }:
                await PublishAsync(new WorkRemoved(EventMetadata.CreateRoot(CorrelationIds.Of("work", removed.Id), timeProvider), removed.Id, removed.Number, removed.Location, cause)).ConfigureAwait(false);
                await PublishAsync(new WorkWaitingChanged(EventMetadata.CreateRoot(CorrelationIds.Of("work", removed.Id), timeProvider))).ConfigureAwait(false);
                break;
            case LedgerNotice.Renamed { Number: var number, Temporary: var previous, Actual: var actual }:
                await PublishAsync(new WorkTemporaryIdReplaced(EventMetadata.CreateRoot(CorrelationIds.Of("work", actual), timeProvider), number, previous, actual)).ConfigureAwait(false);
                break;
            case LedgerNotice.TakenOutMismatch { Loader: var loader, Work: var work }:
                await PublishAsync(new TakenOutMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("loader", loader), timeProvider), loader, work)).ConfigureAwait(false);
                break;
            case LedgerNotice.ProcessingFinishedMismatch { Device: var device, Work: var work, Result: var result }:
                await PublishAsync(new ProcessingFinishedMismatched(EventMetadata.CreateRoot(CorrelationIds.Of("device", device), timeProvider), device, work, result)).ConfigureAwait(false);
                break;
            case LedgerNotice.EntryFromUnknownLoader { Loader: var loader, Read: var read }:
                await PublishAsync(new WorkEntryFromUnknownLoader(EventMetadata.CreateRoot(CorrelationIds.Of("work-entry", loader), timeProvider), loader, read)).ConfigureAwait(false);
                break;
            case LedgerNotice.OverCapacity { Device: var device, Held: var held, Capacity: var capacity }:
                await PublishAsync(new DeviceAcceptanceOverCapacity(EventMetadata.CreateRoot(CorrelationIds.Of("device", device), timeProvider), device, held, capacity)).ConfigureAwait(false);
                break;
            case LedgerNotice.Lost { Work: var work, Reason: var reason, Correlation: var correlation }:
                await PublishAsync(new WorkLost(EventMetadata.CreateRoot(correlation, timeProvider), work, reason)).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない、ワークの記録の知らせです（{notice}）。");
        }
    }

    private Task PublishAsync<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent => publisher.PublishAsync(integrationEvent, CancellationToken.None);
}
