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
/// ワークの記録（入庫と指定、知らせ、予約、受け渡しで所在を変えること）。判断は Domain の純粋な関数（<see cref="WorkEntries"/>、<see cref="WorkDesignations"/>、
/// <see cref="WorkCorrections"/>、<see cref="WorkSignals"/>、<see cref="WorkMovements"/>）が決め、この窓口は、ロックを取って決めたことを実行するだけにする。
/// ロックを取る入り口は、すべて <see cref="ChangeAsync{TResult}(Func{WorkLedgerSnapshot, CancellationToken, Task{LedgerDecision{TResult}}}, CancellationToken)"/> を通す：
/// 決めたことを先に保存し（保存に失敗したら、メモリは変えない）、記録を入れ替え、ロックを外してから知らせる。
/// ワークの設定は、ロックを取らずに読む（読んだときの写し）。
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

    /// <summary>残してある記録を読む（起動のとき）。AGV の中にあったワークは、所在不明にして知らせる。</summary>
    public Task LoadAsync(CancellationToken cancellationToken) =>
        ChangeAsync(
            async (_, token) => WorkEntries.Restart((await repository.LoadAsync(token).ConfigureAwait(false)).Sorted()),
            cancellationToken);

    public IReadOnlyList<WorkRecord> Works() => _ledger.Works;

    public IReadOnlyList<AcceptanceSignal> Acceptances() => _ledger.Acceptances;

    public IReadOnlyList<WorkReservation> Reservations() => _ledger.Reservations;

    public Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(read);
        if (settings.Loaders().FirstOrDefault(l => l.Registration.SerialNumber == loader) is not { Setting: LoaderConfigured { Setting: var loaderSetting } })
        {
            return Task.FromResult<WorkEntryResult>(new EntryLoaderUnknown(loader));
        }

        return ChangeAsync(current => WorkEntries.Enter(current, loader, read, loaderSetting, timeProvider.GetUtcNow()), cancellationToken);
    }

    public Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(size);
        ArgumentNullException.ThrowIfNull(priority);
        return ChangeAsync(current => WorkDesignations.Designate(current, work, recipe, size, priority, SettingsView(), timeProvider.GetUtcNow()), cancellationToken);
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
        return settings.Loaders().Any(l => l.Registration.SerialNumber == loader && l.Setting is LoaderConfigured)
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

    public Task<ReservationResult> ReserveAsync(WorkId work, WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(acceptor);
        return ChangeAsync(current => WorkSignals.Reserve(current, work, acceptor), cancellationToken);
    }

    public Task ReleaseAsync(WorkId work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return ChangeAsync(current => WorkSignals.Release(current, work), cancellationToken);
    }

    /// <summary>受け渡しの許可を出してよいか（ワークが、受け渡しの相手のところにあるか）を、今の記録で確かめる。</summary>
    /// <param name="partner">受け渡しの相手（積むときは、ワークのいる装置かローダー）。</param>
    internal WorkTransferRefusal? CheckTransfer(WorkId work, TransportId transport, TransferSide side, WorkAcceptor partner) =>
        WorkMovements.CheckTransfer(_ledger, work, transport, side, partner);

    /// <summary>積んだ：ワークを、その搬送の AGV の中にする。</summary>
    internal Task LoadedAsync(WorkId work, TransportId transport, CancellationToken cancellationToken) =>
        ChangeAsync(current => WorkMovements.Loaded(current, work, transport), cancellationToken);

    /// <summary>降ろした：装置なら「装置の上で加工中」、ローダーなら「ローダーの上（出庫した）」にし、予約した知らせを使い切る（消す）。</summary>
    internal Task UnloadedAsync(WorkId work, WorkAcceptor partner, CancellationToken cancellationToken) =>
        ChangeAsync(current => WorkMovements.Unloaded(current, work, partner), cancellationToken);

    /// <summary>加工のリクエストに使う、そのワークの今の工程のデバイスデータの名前（その装置が今の工程にないか、ワークがなければ null）。</summary>
    internal DeviceDataName? DeviceDataFor(WorkId work, DeviceSerialNumber device) => WorkMovements.DeviceDataFor(_ledger, work, device);

    /// <summary>加工のリクエストを断られたか、返事がなかった：装置の上で加工中のワークを、要確認にする（自動で出し直さない）。</summary>
    internal Task MarkProcessingNeedsCheckAsync(WorkId work, DeviceSerialNumber device, CancellationToken cancellationToken) =>
        ChangeAsync(current => WorkMovements.MarkProcessingNeedsCheck(current, work, device), cancellationToken);

    /// <summary>加工のリクエストを出し直して、装置が受けた：装置の上で要確認のワークを、加工中にする。</summary>
    internal Task MarkProcessingAsync(WorkId work, DeviceSerialNumber device, CancellationToken cancellationToken) =>
        ChangeAsync(current => WorkMovements.MarkProcessing(current, work, device), cancellationToken);

    /// <summary>所在不明にする（運ばない）。予約は解く（知らせは、ほかのワークが使える）。</summary>
    internal Task MarkLostAsync(WorkId work, WorkLostReason reason, CancellationToken cancellationToken) =>
        ChangeAsync(current => WorkMovements.MarkLost(current, work, reason), cancellationToken);

    public void Dispose() => _gate.Dispose();

    /// <summary>判断に要る、ワークの設定の写し（ロックを取らずに読む）。</summary>
    private WorkSettingsView SettingsView() => new(
        settings.DesignationSource(),
        settings.Recipes(),
        settings.Sizes(),
        settings.DeviceSettings().ToDictionary(d => d.Device),
        settings.Loaders().Where(l => l.Setting is LoaderConfigured).ToDictionary(l => l.Registration.SerialNumber, l => ((LoaderConfigured)l.Setting).Setting));

    /// <summary>記録を変える（判断は、副作用のない関数）。</summary>
    private Task<TResult> ChangeAsync<TResult>(Func<WorkLedgerSnapshot, LedgerDecision<TResult>> decide, CancellationToken cancellationToken) =>
        ChangeAsync((current, _) => Task.FromResult(decide(current)), cancellationToken);

    /// <summary>
    /// 記録を変える、ただ1つの包み。1つずつ順に行い、ロックの中で決めて、決めた順に保存し、すべて保存できたときだけメモリを入れ替える。
    /// 知らせは、ロックを外してから、決めた順に出す（保存してから）。
    /// </summary>
    private async Task<TResult> ChangeAsync<TResult>(Func<WorkLedgerSnapshot, CancellationToken, Task<LedgerDecision<TResult>>> decide, CancellationToken cancellationToken)
    {
        LedgerDecision<TResult> decision;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            decision = await decide(_ledger, cancellationToken).ConfigureAwait(false);
            foreach (var write in decision.Writes)
            {
                await WriteAsync(write, cancellationToken).ConfigureAwait(false);
            }

            _ledger = decision.Next.Sorted();
        }
        finally
        {
            _gate.Release();
        }

        foreach (var notice in decision.Notices)
        {
            await PublishNoticeAsync(notice).ConfigureAwait(false);
        }

        return decision.Result;
    }

    private Task WriteAsync(LedgerWrite write, CancellationToken cancellationToken) => write switch
    {
        LedgerWrite.SaveWork { Work: var work } => repository.SaveWorkAsync(work, cancellationToken),
        LedgerWrite.SaveTemporaryNumber { Number: var number } => repository.SaveTemporaryNumberAsync(number, cancellationToken),
        LedgerWrite.DeleteWork { Work: var work } => repository.DeleteWorkAsync(work, cancellationToken),
        LedgerWrite.RenameWork { Before: var before, After: var after } => repository.RenameWorkAsync(before, after, cancellationToken),
        LedgerWrite.SaveAcceptance { Acceptance: var acceptance } => repository.SaveAcceptanceAsync(acceptance, cancellationToken),
        LedgerWrite.DeleteAcceptance { Acceptor: var acceptor } => repository.DeleteAcceptanceAsync(acceptor, cancellationToken),
        _ => throw new InvalidOperationException($"知らない、ワークの記録の保存です（{write}）。"),
    };

    /// <summary>知らせをイベントにして出す（ロックの外で）。</summary>
    private async Task PublishNoticeAsync(LedgerNotice notice)
    {
        switch (notice)
        {
            case LedgerNotice.WaitingChanged { Correlation: var correlation }:
                await PublishAsync(new WorkWaitingChanged(EventMetadata.Start(correlation, timeProvider))).ConfigureAwait(false);
                break;
            case LedgerNotice.Entered entered:
                // 仮の ID と、置ける数を超えたことは、1つの入庫の流れとして同じ相関 ID で出す（イベント ID は、知らせごとに別々）
                var entry = $"work-entry:{entered.Loader}";
                if (entered.Result is WorkEnteredTemporarily temporary)
                {
                    await PublishAsync(new WorkGivenTemporaryId(EventMetadata.Start(entry, timeProvider), temporary.Work, entered.Loader, temporary.Reason)).ConfigureAwait(false);
                }

                if (entered.Overfilled)
                {
                    await PublishAsync(new LoaderOverfilled(EventMetadata.Start(entry, timeProvider), entered.Loader, entered.OnLoader, entered.Capacity)).ConfigureAwait(false);
                }

                break;
            case LedgerNotice.Removed { Work: var removed, Cause: var cause }:
                await PublishAsync(new WorkRemoved(EventMetadata.Start($"work:{removed.Id}", timeProvider), removed.Id, removed.Location, cause)).ConfigureAwait(false);
                await PublishAsync(new WorkWaitingChanged(EventMetadata.Start($"work:{removed.Id}", timeProvider))).ConfigureAwait(false);
                break;
            case LedgerNotice.TakenOutMismatch { Loader: var loader, Work: var work }:
                await PublishAsync(new TakenOutMismatched(EventMetadata.Start($"loader:{loader}", timeProvider), loader, work)).ConfigureAwait(false);
                break;
            case LedgerNotice.OverCapacity { Device: var device, Held: var held, Capacity: var capacity }:
                await PublishAsync(new DeviceAcceptanceOverCapacity(EventMetadata.Start($"device:{device}", timeProvider), device, held, capacity)).ConfigureAwait(false);
                break;
            case LedgerNotice.Lost { Work: var work, Reason: var reason }:
                await PublishAsync(new WorkLost(EventMetadata.Start($"work:{work}", timeProvider), work, reason)).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException($"知らない、ワークの記録の知らせです（{notice}）。");
        }
    }

    private Task PublishAsync<TEvent>(TEvent integrationEvent)
        where TEvent : IIntegrationEvent => publisher.PublishAsync(integrationEvent, CancellationToken.None);
}
