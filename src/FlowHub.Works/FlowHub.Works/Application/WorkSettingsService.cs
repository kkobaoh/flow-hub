using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Application;

/// <summary>ワークの設定のまとまり（サイズとフレームの種類は名前の順、装置のワークの設定は装置のシリアルナンバーの順）。</summary>
internal sealed record WorkSettingsSnapshot(IReadOnlyList<WorkSizeId> Sizes, IReadOnlyList<FrameTypeId> FrameTypes, IReadOnlyList<DeviceWorkSetting> Devices)
{
    public static WorkSettingsSnapshot Empty { get; } = new([], [], []);

    /// <summary>レシピ（名前の順）。</summary>
    public IReadOnlyList<Recipe> Recipes { get; init; } = [];

    /// <summary>ローダーのワークの設定（ローダーの登録は Equipment が持つ）。</summary>
    public IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> Loaders { get; init; } = new Dictionary<LoaderSerialNumber, LoaderWorkSetting>();

    /// <summary>入庫したワークに指定するのはだれか（既定は画面）。</summary>
    public DesignationSource DesignationSource { get; init; } = DesignationSource.Screen;

    /// <summary>形ごとの、ワークを運ぶキャリアの種類（決めたものだけ）。</summary>
    public IReadOnlyDictionary<WorkForm, CarrierTypeId> Carriers { get; init; } = new Dictionary<WorkForm, CarrierTypeId>();

    public WorkSettingsSnapshot Sorted() => this with
    {
        Sizes = [.. Sizes.OrderBy(s => s.Value, StringComparer.Ordinal)],
        FrameTypes = [.. FrameTypes.OrderBy(f => f.Value, StringComparer.Ordinal)],
        Devices = [.. Devices.OrderBy(d => d.Device.Value, StringComparer.Ordinal)],
        Recipes = [.. Recipes.OrderBy(r => r.Id.Value, StringComparer.Ordinal)],
    };

    public WorkSettingsSnapshot WithLoader(LoaderSerialNumber loader, LoaderWorkSetting setting) =>
        this with { Loaders = new Dictionary<LoaderSerialNumber, LoaderWorkSetting>(Loaders) { [loader] = setting } };

    public WorkSettingsSnapshot WithoutLoader(LoaderSerialNumber loader) =>
        this with { Loaders = Loaders.Where(pair => pair.Key != loader).ToDictionary(pair => pair.Key, pair => pair.Value) };
}

/// <summary>ワークの設定を残す先。</summary>
internal interface IWorkSettingsRepository
{
    Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken);

    Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken);

    Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);

    Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken);

    /// <summary>加えるか、同じ装置の設定を書き換える。</summary>
    Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken);

    Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>加えるか、同じローダーの設定を書き換える。</summary>
    Task SaveLoaderSettingAsync(LoaderSerialNumber loader, LoaderWorkSetting setting, CancellationToken cancellationToken);

    Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);

    /// <summary>加えるか、同じ名前のレシピを書き換える。</summary>
    Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken);

    Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken);

    /// <summary>その形のワークを運ぶキャリアの種類を残す（決めてあれば書き換える）。</summary>
    Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken);

    /// <summary>入庫したワークに指定するのはだれかを残す。</summary>
    Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken);
}

/// <summary>
/// ワークの設定（サイズ、フレームの種類、装置のワークの設定）。設定はメモリに持ち、変えるたびに先に保存する（保存に失敗したら、メモリは変えない）。
/// </summary>
/// <remarks>
/// ワークの設定を持つ装置は、装置の登録（Equipment）で「使っている相手」になり、消せなくなる。
/// ロックを取る順番は、ワークの管理 → Equipment（依存の向きと同じ）。使っている相手は DB に残さないので、起動のたびに付け直す。
/// </remarks>
/// <summary>ワークの設定を使っている相手（ワークの記録）をつなぐ口。</summary>
internal interface IWorkSettingsUsage
{
    /// <summary>
    /// ワークの記録をつなぐ。使っているかの確かめ（サイズ、ローダー、装置）は、ワークの記録のロックを取ったまま行い、
    /// 確かめてから設定を変え終えるまで、入庫や指定などでワークの記録が変わらないようにする。
    /// </summary>
    void WatchUsage(IWorkLedgerLock works);
}

/// <summary>ワークの記録のロックを取ったまま、ワークの設定を変える口（ロックの順番は、ワークの設定 → ワークの記録 → Equipment）。</summary>
internal interface IWorkLedgerLock
{
    /// <summary>ワークの記録のロックを取り、今の記録を渡して <paramref name="action"/> を行う（記録は変えない）。</summary>
    Task<TResult> WhileLockedAsync<TResult>(Func<WorksInUse, Task<TResult>> action, CancellationToken cancellationToken);
}

internal sealed partial class WorkSettingsService(IWorkSettingsRepository repository, IEquipmentRegistry devices, IEventPublisher publisher, TimeProvider timeProvider)
    : IWorkSettings, IWorkSettingsUsage, IDisposable
{
    /// <summary>ワークの記録（つなぐまでは、ワークがないものとする）。</summary>
    private volatile IWorkLedgerLock _works = NoWorks.Instance;

    public void WatchUsage(IWorkLedgerLock works)
    {
        ArgumentNullException.ThrowIfNull(works);
        _works = works;
    }

    /// <summary>ワークの記録をつなぐ前：ワークがないものとして行う。</summary>
    private sealed class NoWorks : IWorkLedgerLock
    {
        public static readonly NoWorks Instance = new();

        public Task<TResult> WhileLockedAsync<TResult>(Func<WorksInUse, Task<TResult>> action, CancellationToken cancellationToken) => action(WorksInUse.None);
    }

    /// <summary>装置の登録で、装置を使っている相手としての名前。</summary>
    internal static readonly EquipmentHolder Holder = new("works");

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>設定。読む側は、作り直したまとまりを、そのまま読む。</summary>
    private volatile WorkSettingsSnapshot _settings = WorkSettingsSnapshot.Empty;

    /// <summary>残してある設定を読む（起動のとき）。</summary>
    public Task LoadAsync(CancellationToken cancellationToken) =>
        LockedAsync(
            async () =>
            {
                var loaded = (await repository.LoadAsync(cancellationToken).ConfigureAwait(false)).Sorted();

                // ワークの設定のある装置を、使っている相手として付け直す。装置の登録になければ、起動を止める
                List<string> missing = [];
                foreach (var setting in loaded.Devices)
                {
                    if (await devices.HoldAsync(setting.Device, Holder, cancellationToken).ConfigureAwait(false) == RegistrationResult.NotFound)
                    {
                        missing.Add(setting.Device.Value);
                    }
                }

                if (missing.Count > 0)
                {
                    throw new InvalidOperationException($"ワークの設定のある装置（{string.Join("、", missing)}）が、装置の登録（Equipment）にありません。");
                }

                // 設定のあるローダーが登録になければ、起動を止める（登録にあって設定のないローダーは、一覧に「設定がない」と出す）
                var missingLoaders = loaded.Loaders.Keys.Where(l => devices.Find(l) is not RegisteredLoader).Select(l => l.Value).Order(StringComparer.Ordinal).ToArray();
                if (missingLoaders.Length > 0)
                {
                    throw new InvalidOperationException($"ワークの設定のあるローダー（{string.Join("、", missingLoaders)}）が、ローダーの登録（Equipment）にありません。");
                }

                // レシピで同じ工程に並んだ装置の組を、装置の登録に付け直す（DB には残さない）
                await devices.SetKindGroupsAsync(Holder, RecipeRules.KindGroups(loaded.Recipes), cancellationToken).ConfigureAwait(false);
                _settings = loaded;

                return true;
            },
            cancellationToken);

    public IReadOnlyList<WorkSizeId> Sizes() => _settings.Sizes;

    public IReadOnlyList<FrameTypeId> FrameTypes() => _settings.FrameTypes;

    public IReadOnlyList<DeviceWorkSetting> DeviceSettings() => _settings.Devices;

    DesignationSource IWorkSettings.DesignationSource() => _settings.DesignationSource;

    public Task<WorkSettingChangeResult> SetDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "知らない、指定するもとです。");
        }

        return ChangeAsync(
            async current =>
            {
                await repository.SaveDesignationSourceAsync(source, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { DesignationSource = source });
            },
            cancellationToken);
    }

    public WorkCarrier CarrierFor(WorkForm form)
    {
        if (!Enum.IsDefined(form))
        {
            throw new ArgumentOutOfRangeException(nameof(form), form, "知らないワークの形です。");
        }

        return _settings.Carriers.TryGetValue(form, out var carrier) ? WorkCarrier.Of(carrier) : WorkCarrier.NotSet;
    }

    /// <summary>
    /// その形のワークを運ぶキャリアの種類を決める。残したら、運ぶのを待っているワークを選び直すきっかけ（<see cref="WorkWaitingChanged"/>）を知らせる
    /// （決めるまで運べなかったワークを、運べるようになったかもしれないため。残してから知らせる）。
    /// </summary>
    public async Task<WorkSettingChangeResult> SetCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        if (!Enum.IsDefined(form))
        {
            throw new ArgumentOutOfRangeException(nameof(form), form, "知らないワークの形です。");
        }

        var result = await ChangeAsync(
            async current =>
            {
                await repository.SaveCarrierAsync(form, carrier, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { Carriers = new Dictionary<WorkForm, CarrierTypeId>(current.Carriers) { [form] = carrier } });
            },
            cancellationToken).ConfigureAwait(false);

        if (result == WorkSettingChangeResult.Saved)
        {
            await publisher.PublishAsync(new WorkWaitingChanged(EventMetadata.CreateRoot(CorrelationIds.Of("work-carrier", form), timeProvider)), CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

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
        return ChangeCheckingWorksAsync(
            async (current, works) =>
            {
                if (!current.Sizes.Contains(size))
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                // ワークが使っているサイズは、消さない（ワークの記録のロックの中で確かめ、消し終えるまで指定させない）
                if (works.UsesSize(size))
                {
                    return (WorkSettingChangeResult.InUse, current);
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

    public Task<WorkSettingChangeResult> AddDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ChangeAsync(
            async current =>
            {
                if (current.Devices.Any(d => d.Device == setting.Device))
                {
                    return (WorkSettingChangeResult.AlreadyRegistered, current);
                }

                // 先に、装置を使っている相手になる（登録にない装置には、決められない）
                if (await devices.HoldAsync(setting.Device, Holder, cancellationToken).ConfigureAwait(false) == RegistrationResult.NotFound)
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                try
                {
                    await repository.SaveDeviceSettingAsync(setting, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // 保存できなかった：使っている相手から外れて、もとに戻す（メモリの中だけなので、外れられる）
                    await devices.ReleaseAsync(setting.Device, Holder, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }

                return (WorkSettingChangeResult.Saved, current with { Devices = [.. current.Devices, setting] });
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> UpdateDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return ChangeCheckingWorksAsync(
            async (current, works) =>
            {
                if (current.Devices.FirstOrDefault(d => d.Device == setting.Device) is not { } before)
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                if (BreaksRecipes(setting, current))
                {
                    return (WorkSettingChangeResult.InUse, current);
                }

                // ワークが使っている装置は、形を変えない（持てる数は変えられる。ワークの記録のロックの中で確かめる）
                if ((before.Input != setting.Input || before.Output != setting.Output) && works.Uses(WorkAcceptor.Device(setting.Device)))
                {
                    return (WorkSettingChangeResult.UsedByWorks, current);
                }

                await repository.SaveDeviceSettingAsync(setting, cancellationToken).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { Devices = [.. current.Devices.Where(d => d.Device != setting.Device), setting] });
            },
            cancellationToken);
    }

    public Task<WorkSettingChangeResult> RemoveDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ChangeCheckingWorksAsync(
            async (current, works) =>
            {
                if (!current.Devices.Any(d => d.Device == device))
                {
                    return (WorkSettingChangeResult.NotFound, current);
                }

                if (current.Recipes.Any(r => r.Uses(device)))
                {
                    return (WorkSettingChangeResult.InUse, current);
                }

                // ワークが使っている装置は、ワークの設定を外さない（ワークの記録のロックの中で確かめ、外し終えるまで記録を変えさせない）
                if (works.Uses(WorkAcceptor.Device(device)))
                {
                    return (WorkSettingChangeResult.UsedByWorks, current);
                }

                await repository.DeleteDeviceSettingAsync(device, cancellationToken).ConfigureAwait(false);
                await devices.ReleaseAsync(device, Holder, CancellationToken.None).ConfigureAwait(false);
                return (WorkSettingChangeResult.Saved, current with { Devices = [.. current.Devices.Where(d => d.Device != device)] });
            },
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>設定を変える。1つずつ順に行い、保存できたときだけメモリを入れ替える。</summary>
    private Task<WorkSettingChangeResult> ChangeAsync(
        Func<WorkSettingsSnapshot, Task<(WorkSettingChangeResult Result, WorkSettingsSnapshot Next)>> change,
        CancellationToken cancellationToken) =>
        LockedAsync(async () => Apply(await change(_settings).ConfigureAwait(false)), cancellationToken);

    /// <summary>
    /// ワークが使っているかを確かめてから、設定を変える。ワークの記録のロックを取ったまま、確かめて、保存して、メモリを入れ替える
    /// （確かめてから変え終えるまでの入庫や指定を見落とさない。ワークの記録は、設定をロックを取らずに読むので、入れ替えたあとの設定で判断する）。
    /// </summary>
    private Task<WorkSettingChangeResult> ChangeCheckingWorksAsync(
        Func<WorkSettingsSnapshot, WorksInUse, Task<(WorkSettingChangeResult Result, WorkSettingsSnapshot Next)>> change,
        CancellationToken cancellationToken) =>
        LockedAsync(
            () => _works.WhileLockedAsync(async works => Apply(await change(_settings, works).ConfigureAwait(false)), cancellationToken),
            cancellationToken);

    /// <summary>決めた次の設定に入れ替え、結果を返す（ロックの中で呼ぶ）。</summary>
    private WorkSettingChangeResult Apply((WorkSettingChangeResult Result, WorkSettingsSnapshot Next) changed)
    {
        _settings = changed.Next.Sorted();
        return changed.Result;
    }

    /// <summary>設定のロックを取って行う（1つずつ順に）。</summary>
    private async Task<TResult> LockedAsync<TResult>(Func<Task<TResult>> body, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await body().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
