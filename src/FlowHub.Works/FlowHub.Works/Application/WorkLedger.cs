using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>ワークの記録のまとまり（ID の順）と、最後に付けた仮の ID の通し番号。</summary>
internal sealed record WorkLedgerSnapshot(IReadOnlyList<WorkRecord> Works, int LastTemporaryNumber)
{
    public static WorkLedgerSnapshot Empty { get; } = new([], 0);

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

    /// <summary>残してある記録を読む（起動のとき）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _ledger = (await repository.LoadAsync(cancellationToken).ConfigureAwait(false)).Sorted();
        }
        finally
        {
            _gate.Release();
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

            var work = new WorkRecord(assigned.Id, loaderSetting.Input, new OnLoader(loader), loader, now, now, new AwaitingDesignation());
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
            var designated = record with { Stage = new Designated(found, size, priority, 0), WaitingSince = timeProvider.GetUtcNow() };
            await repository.SaveWorkAsync(designated, cancellationToken).ConfigureAwait(false);
            _ledger = (current with { Works = [.. current.Works.Where(w => w.Id != work), designated] }).Sorted();
            return DesignationResult.Designated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
