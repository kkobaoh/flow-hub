using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>
/// ローダーを変えた結果（ロックの中で決め、ロックの外の後始末に渡す）。
/// ふつうは、呼んだ側へ返す結果と次の設定。登録と設定がずれたまま残ったときは、そのずれと失敗も持つ。
/// </summary>
internal abstract record LoaderOutcome(WorkSettingsSnapshot Next);

/// <summary>変え終えた（断ったときも含む）。</summary>
internal sealed record LoaderFinished(WorkSettingChangeResult Result, WorkSettingsSnapshot Next) : LoaderOutcome(Next);

/// <summary>登録と設定が、ずれたまま残った。後始末で知らせてから、<see cref="Failure"/> を呼んだ側へ伝える。</summary>
internal sealed record LoaderDiverged(LoaderSerialNumber Loader, LoaderDivergence Divergence, Exception Failure, WorkSettingsSnapshot Next) : LoaderOutcome(Next);

/// <summary>ローダー（登録は Equipment、入庫する形・出庫する形・置ける数はここ）。ワークの管理が窓口で、先に Equipment へ書く。</summary>
internal sealed partial class WorkSettingsService
{
    public IReadOnlyList<LoaderEntry> Loaders()
    {
        var settings = _settings.Loaders;
        return [.. devices.ListLoaders().Select(r => new LoaderEntry(
            r,
            settings.TryGetValue(r.SerialNumber, out var setting) ? new LoaderConfigured(setting) : new LoaderNotConfigured()))];
    }

    public Task<WorkSettingChangeResult> AddLoaderAsync(LoaderSerialNumber loader, PanelId transferPanel, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) =>
        LoaderKind.TryDefaultFor(loader, out var kind)
            ? AddLoaderAsync(new LoaderRegistration(loader, transferPanel, kind), setting, availablePanels, cancellationToken)
            : Task.FromResult(WorkSettingChangeResult.KindRequired);

    public Task<WorkSettingChangeResult> AddLoaderAsync(LoaderRegistration loader, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeLoaderAsync(
            loader.SerialNumber,
            async current =>
            {
                if (Refusal(await devices.AddAsync(loader, availablePanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
                {
                    return new LoaderFinished(refusal, current);
                }

                try
                {
                    await repository.SaveLoaderSettingAsync(loader.SerialNumber, setting, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception saveFailure) when (saveFailure is not OutOfMemoryException)
                {
                    // 設定を保存できなかった：登録を取り消す。取り消せなければ、登録だけが残る（知らせて、人が設定し直すか消す）
                    var undoFailure = await TryAsync(() => devices.RemoveAsync(loader.SerialNumber, CancellationToken.None)).ConfigureAwait(false);
                    if (undoFailure is null)
                    {
                        throw;
                    }

                    return new LoaderDiverged(loader.SerialNumber, LoaderDivergence.AddedWithoutSettings, new AggregateException(saveFailure, undoFailure), current);
                }

                return new LoaderFinished(WorkSettingChangeResult.Saved, current.WithLoader(loader.SerialNumber, setting));
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> UpdateLoaderAsync(LoaderRegistration loader, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return UpdateLoaderAsync(loader.SerialNumber, _ => loader, setting, availablePanels, cancellationToken);
    }

    public Task<WorkSettingChangeResult> UpdateLoaderAsync(LoaderSerialNumber loader, PanelId transferPanel, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(transferPanel);
        return UpdateLoaderAsync(loader, before => before with { TransferPanel = transferPanel }, setting, availablePanels, cancellationToken);
    }

    /// <param name="change">今の登録から、変えたあとの登録を決める（ロックの中で呼ぶ）。</param>
    private Task<WorkSettingChangeResult> UpdateLoaderAsync(
        LoaderSerialNumber serial, Func<LoaderRegistration, LoaderRegistration> change, LoaderWorkSetting setting, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(availablePanels);
        return ChangeLoaderCheckingWorksAsync(
            serial,
            async (current, works) =>
            {
                if (devices.Find(serial) is not RegisteredLoader { Registration: var before })
                {
                    return new LoaderFinished(WorkSettingChangeResult.NotFound, current);
                }

                var loader = change(before);

                // ワークが使っているローダーは、形を変えない（受け渡しパネルと置ける数は変えられる。ワークの記録のロックの中で確かめる）
                if (current.Loaders.TryGetValue(loader.SerialNumber, out var beforeSetting)
                    && (beforeSetting.Input != setting.Input || beforeSetting.Output != setting.Output)
                    && works.Uses(WorkAcceptor.Loader(loader.SerialNumber)))
                {
                    return new LoaderFinished(WorkSettingChangeResult.UsedByWorks, current);
                }

                var registrationChanged = before != loader;
                if (registrationChanged && Refusal(await devices.UpdateAsync(loader, availablePanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
                {
                    return new LoaderFinished(refusal, current);
                }

                try
                {
                    await repository.SaveLoaderSettingAsync(loader.SerialNumber, setting, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception saveFailure) when (registrationChanged && saveFailure is not OutOfMemoryException)
                {
                    // 登録をもとに戻す。戻せなければ、登録だけが変わったまま残る（知らせて、人が設定し直す）
                    var undoFailure = await TryAsync(() => devices.UpdateAsync(before, new HashSet<PanelId> { before.TransferPanel }, CancellationToken.None)).ConfigureAwait(false);
                    if (undoFailure is null)
                    {
                        throw;
                    }

                    return new LoaderDiverged(loader.SerialNumber, LoaderDivergence.ChangedWithoutSettings, new AggregateException(saveFailure, undoFailure), current);
                }

                return new LoaderFinished(WorkSettingChangeResult.Saved, current.WithLoader(loader.SerialNumber, setting));
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> RemoveLoaderAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return ChangeLoaderCheckingWorksAsync(
            loader,
            async (current, works) =>
            {
                if (devices.Find(loader) is not RegisteredLoader)
                {
                    return new LoaderFinished(WorkSettingChangeResult.NotFound, current);
                }

                // ワークが使っているローダーは、消さない（ワークの記録のロックの中で確かめ、消し終えるまで入庫させない）
                if (works.Uses(WorkAcceptor.Loader(loader)))
                {
                    return new LoaderFinished(WorkSettingChangeResult.UsedByWorks, current);
                }

                await repository.DeleteLoaderSettingAsync(loader, cancellationToken).ConfigureAwait(false);
                var next = current.WithoutLoader(loader);
                if (await TryAsync(() => devices.RemoveAsync(loader, cancellationToken)).ConfigureAwait(false) is { } removeFailure)
                {
                    // 設定は消えたが、登録から消せなかった（設定のないローダーとして登録に残る。知らせて、人が消し直す）
                    return new LoaderDiverged(loader, LoaderDivergence.RemovedSettingsOnly, removeFailure, next);
                }

                return new LoaderFinished(WorkSettingChangeResult.Saved, next);
            },
            cancellationToken);
    }

    /// <summary>
    /// ロックの中でローダーを変える。登録と設定がずれたまま残ったら、ロックの外で知らせてから、失敗を呼んだ側へ伝える（基本の原則5）。
    /// ロックを取る順番は、ワークの管理 → Equipment。
    /// </summary>
    private async Task<WorkSettingChangeResult> ChangeLoaderAsync(LoaderSerialNumber loader, Func<WorkSettingsSnapshot, Task<LoaderOutcome>> change, CancellationToken cancellationToken) =>
        await FinishLoaderAsync(
            loader,
            await LockedAsync(async () => ApplyLoader(await change(_settings).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>
    /// ワークが使っているかを確かめてから、ローダーを変える。ワークの記録のロックを取ったまま、確かめて、変えて、メモリを入れ替える
    /// （確かめてから変え終えるまでの入庫を見落とさない）。ロックを取る順番は、ワークの設定 → ワークの記録 → Equipment。
    /// </summary>
    private async Task<WorkSettingChangeResult> ChangeLoaderCheckingWorksAsync(
        LoaderSerialNumber loader, Func<WorkSettingsSnapshot, WorksInUse, Task<LoaderOutcome>> change, CancellationToken cancellationToken) =>
        await FinishLoaderAsync(
            loader,
            await LockedAsync(
                () => _works.WhileLockedAsync(async works => ApplyLoader(await change(_settings, works).ConfigureAwait(false)), cancellationToken),
                cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

    /// <summary>決めた次の設定に入れ替える（ロックの中で呼ぶ）。</summary>
    private LoaderOutcome ApplyLoader(LoaderOutcome outcome)
    {
        _settings = outcome.Next.Sorted();
        return outcome;
    }

    /// <summary>ロックの外の後始末：登録と設定がずれたまま残ったら、知らせてから失敗を伝える。</summary>
    private async Task<WorkSettingChangeResult> FinishLoaderAsync(LoaderSerialNumber loader, LoaderOutcome outcome)
    {
        switch (outcome)
        {
            case LoaderFinished finished:
                return finished.Result;
            case LoaderDiverged diverged:
                await publisher.PublishAsync(
                    new LoaderRegistrationDiverged(EventMetadata.CreateRoot(CorrelationIds.Of("loader", loader), timeProvider), diverged.Loader, diverged.Divergence), CancellationToken.None).ConfigureAwait(false);
                ExceptionDispatchInfo.Throw(diverged.Failure);
                throw new UnreachableException();
            default:
                throw new InvalidOperationException($"想定していないローダーの変更の結果です：{outcome}");
        }
    }

    /// <summary>登録の断りを、ワークの設定の結果にする。断っていなければ null（この中だけで、断っていないことを表す）。</summary>
    private static WorkSettingChangeResult? Refusal(RegistrationResult result) => result switch
    {
        RegistrationResult.Saved => null,
        RegistrationResult.AlreadyRegistered => WorkSettingChangeResult.AlreadyRegistered,
        RegistrationResult.NotFound => WorkSettingChangeResult.NotFound,
        RegistrationResult.PanelUnavailable => WorkSettingChangeResult.PanelUnavailable,
        RegistrationResult.TransferInProgress => WorkSettingChangeResult.TransferInProgress,
        _ => throw new InvalidOperationException($"想定していないローダーの登録の結果です：{result}"),
    };

    /// <summary>登録へ書く（取り消し、消すなど）。失敗したら、その例外を返す（成功なら null）。</summary>
    private static async Task<Exception?> TryAsync(Func<Task<RegistrationResult>> write)
    {
        try
        {
            await write().ConfigureAwait(false);
            return null;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return failure;
        }
    }
}
