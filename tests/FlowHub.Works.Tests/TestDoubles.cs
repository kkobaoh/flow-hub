using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Tests;

/// <summary>公開されたイベントを、出た順に覚える。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    public List<IIntegrationEvent> Published { get; } = [];

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        Published.Add(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>公開されたイベントを捨てる。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>
/// 保存したものを覚えておく、ワークの記録の保存先（再起動で戻るかを確かめる）。1つの判断で書くものを、1回の保存（<see cref="Batches"/> の1つ）として覚える。
/// <see cref="FailSaves"/> なら、保存に失敗する（何も残さない）。
/// </summary>
internal sealed class RememberingRepository(WorkLedgerSnapshot initial) : IWorkLedgerRepository
{
    public WorkLedgerSnapshot Saved { get; private set; } = initial;

    /// <summary>保存を頼まれた、1つの判断で書くもの（頼まれた順）。</summary>
    public List<IReadOnlyList<LedgerWrite>> Batches { get; } = [];

    public bool FailSaves { get; set; }

    public Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

    public Task SaveAsync(IReadOnlyList<LedgerWrite> writes, CancellationToken cancellationToken)
    {
        if (FailSaves)
        {
            throw new IOException("保存できません。");
        }

        Batches.Add(writes);
        foreach (var write in writes)
        {
            Saved = write switch
            {
                LedgerWrite.SaveWork { Work: var work } => Saved with { Works = [.. Saved.Works.Where(w => w.Id != work.Id), work] },
                LedgerWrite.SaveTemporaryNumber { Number: var number } => Saved with { LastTemporaryNumber = number },
                LedgerWrite.SaveWorkNumber { Number: var number } => Saved with { LastWorkNumber = number },
                LedgerWrite.DeleteWork { Work: var work } => Saved with { Works = [.. Saved.Works.Where(w => w.Id != work)] },
                LedgerWrite.RenameWork { Before: var before, After: var after } => Saved with { Works = [.. Saved.Works.Where(w => w.Id != before), after] },
                LedgerWrite.SaveAcceptance { Acceptance: var acceptance } => Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptance.Acceptor), acceptance] },
                LedgerWrite.DeleteAcceptance { Acceptor: var acceptor } => Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptor)] },
                _ => throw new ArgumentOutOfRangeException(nameof(writes), write, "知らない保存です。"),
            };
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 何も残っていない、ワークの設定の保存先。ローダーの設定とサイズを消すとき、<see cref="ReleaseDeletes"/> まで待つ
/// （確かめてから消すまでのあいだに、ほかの頼みが届くところを作る）。
/// </summary>
internal sealed class HoldingSettingsRepository : IWorkSettingsRepository
{
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>消すのを待ちはじめた。</summary>
    public TaskCompletionSource DeleteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool HoldDeletes { get; set; }

    public void ReleaseDeletes() => _release.TrySetResult();

    public Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkSettingsSnapshot.Empty);

    public Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => HoldAsync();

    public Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveLoaderSettingAsync(LoaderSerialNumber loader, LoaderWorkSetting setting, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => HoldAsync();

    public Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken) => Task.CompletedTask;

    private Task HoldAsync()
    {
        if (!HoldDeletes)
        {
            return Task.CompletedTask;
        }

        DeleteStarted.TrySetResult();
        return _release.Task;
    }
}

/// <summary>何も残っていない、ワークの設定の保存先。決めた保存だけを失敗させる（取り消しと、ずれの知らせを確かめる）。</summary>
internal sealed class FailingSettingsRepository : IWorkSettingsRepository
{
    /// <summary>ローダーの設定を保存しようとすると失敗する。</summary>
    public bool FailLoaderSave { get; set; }

    /// <summary>装置のワークの設定を保存しようとすると失敗する。</summary>
    public bool FailDeviceSave { get; set; }

    public Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkSettingsSnapshot.Empty);

    public Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken) =>
        FailDeviceSave ? throw new IOException("保存できません。") : Task.CompletedTask;

    public Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveLoaderSettingAsync(LoaderSerialNumber loader, LoaderWorkSetting setting, CancellationToken cancellationToken) =>
        FailLoaderSave ? throw new IOException("保存できません。") : Task.CompletedTask;

    public Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>レシピを保存しようとすると失敗する。</summary>
    public bool FailRecipeSave { get; set; }

    /// <summary>保存できたレシピ（保存した順）。</summary>
    public List<RecipeId> SavedRecipes { get; } = [];

    public Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken)
    {
        if (FailRecipeSave)
        {
            throw new IOException("保存できません。");
        }

        SavedRecipes.Add(recipe.Id);
        return Task.CompletedTask;
    }

    public Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>装置の登録。<see cref="FailKindGroups"/> のあいだは、種類の組を置き換えられない（ほかは、中の登録へ渡す）。</summary>
internal sealed class KindGroupsFailingRegistry(IEquipmentRegistry inner) : IEquipmentRegistry
{
    public bool FailKindGroups { get; set; }

    public Task SetKindGroupsAsync(EquipmentHolder holder, IReadOnlyList<DeviceKindGroup> groups, CancellationToken cancellationToken) =>
        FailKindGroups ? throw new InvalidOperationException("種類の組を置き換えられません。") : inner.SetKindGroupsAsync(holder, groups, cancellationToken);

    public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind) => inner.KindConflicts(device, kind);

    public IReadOnlyList<DeviceRegistration> ListDevices() => inner.ListDevices();

    public DeviceLookup Find(DeviceSerialNumber device) => inner.Find(device);

    public IReadOnlyList<StationRegistration> ListStations() => inner.ListStations();

    public StationLookup Find(StationSerialNumber station) => inner.Find(station);

    public IReadOnlyList<LoaderRegistration> ListLoaders() => inner.ListLoaders();

    public LoaderLookup Find(LoaderSerialNumber loader) => inner.Find(loader);

    public Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(device, availablePanels, cancellationToken);

    public Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.UpdateAsync(device, availablePanels, cancellationToken);

    public Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => inner.RemoveAsync(device, cancellationToken);

    public Task<RegistrationResult> HoldAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) => inner.HoldAsync(device, holder, cancellationToken);

    public Task<RegistrationResult> ReleaseAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) => inner.ReleaseAsync(device, holder, cancellationToken);

    public Task<RegistrationResult> AddAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(station, availablePanels, cancellationToken);

    public Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.UpdateAsync(station, availablePanels, cancellationToken);

    public Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken) => inner.RemoveAsync(station, cancellationToken);

    public Task<RegistrationResult> AddAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(loader, availablePanels, cancellationToken);

    public Task<RegistrationResult> UpdateAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.UpdateAsync(loader, availablePanels, cancellationToken);

    public Task<RegistrationResult> RemoveAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => inner.RemoveAsync(loader, cancellationToken);
}
