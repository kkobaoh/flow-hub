using FlowHub.Works.Contracts;

namespace FlowHub.Works.Application;

/// <summary>ワークの設定のまとまり（どちらも、名前の順）。</summary>
internal sealed record WorkSettingsSnapshot(IReadOnlyList<WorkSizeId> Sizes, IReadOnlyList<FrameTypeId> FrameTypes)
{
    public static WorkSettingsSnapshot Empty { get; } = new([], []);

    public WorkSettingsSnapshot Sorted() => new(
        [.. Sizes.OrderBy(s => s.Value, StringComparer.Ordinal)],
        [.. FrameTypes.OrderBy(f => f.Value, StringComparer.Ordinal)]);
}

/// <summary>ワークの設定を残す先。</summary>
internal interface IWorkSettingsRepository
{
    Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken);

    Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);

    Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);
}

/// <summary>
/// ワークの設定（サイズ、フレームの種類）。設定はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// </summary>
internal sealed class WorkSettingsService(IWorkSettingsRepository repository) : IWorkSettings, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>設定。読む側は、作り直したまとまりを、そのまま読む。</summary>
    private volatile WorkSettingsSnapshot _settings = WorkSettingsSnapshot.Empty;

    /// <summary>残してある設定を読む（起動のとき）。</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _settings = (await repository.LoadAsync(cancellationToken).ConfigureAwait(false)).Sorted();
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<WorkSizeId> Sizes() => _settings.Sizes;

    public IReadOnlyList<FrameTypeId> FrameTypes() => _settings.FrameTypes;

    public Task<WorkSettingChangeResult> AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        return ChangeAsync(
            async current =>
            {
                if (current.Sizes.Contains(size))
                {
                    return (WorkSettingChangeResult.AlreadyRegistered, current);
                }

                await repository.AddSizeAsync(size, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { Sizes = [.. current.Sizes, size] });
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        return ChangeAsync(
            async current =>
            {
                if (!current.Sizes.Contains(size))
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                await repository.DeleteSizeAsync(size, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { Sizes = [.. current.Sizes.Where(s => s != size)] });
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        return ChangeAsync(
            async current =>
            {
                if (current.FrameTypes.Contains(frameType))
                {
                    return (WorkSettingChangeResult.AlreadyRegistered, current);
                }

                await repository.AddFrameTypeAsync(frameType, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { FrameTypes = [.. current.FrameTypes, frameType] });
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        return ChangeAsync(
            async current =>
            {
                if (!current.FrameTypes.Contains(frameType))
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                await repository.DeleteFrameTypeAsync(frameType, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { FrameTypes = [.. current.FrameTypes.Where(f => f != frameType)] });
            },
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>設定を変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private async Task<WorkSettingChangeResult> ChangeAsync(
        Func<WorkSettingsSnapshot, Task<(WorkSettingChangeResult Result, WorkSettingsSnapshot Next)>> change,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (result, next) = await change(_settings).ConfigureAwait(false);
            _settings = next.Sorted();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
