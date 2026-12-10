using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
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

/// <summary>保存したものを覚えておく、ワークの記録の保存先（再起動で戻るかを確かめる）。</summary>
internal sealed class RememberingRepository(WorkLedgerSnapshot initial) : IWorkLedgerRepository
{
    public WorkLedgerSnapshot Saved { get; private set; } = initial;

    public Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Saved);

    public Task SaveWorkAsync(WorkRecord work, CancellationToken cancellationToken)
    {
        Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != work.Id), work] };
        return Task.CompletedTask;
    }

    public Task SaveTemporaryNumberAsync(int number, CancellationToken cancellationToken)
    {
        Saved = Saved with { LastTemporaryNumber = number };
        return Task.CompletedTask;
    }

    public Task DeleteWorkAsync(WorkId work, CancellationToken cancellationToken)
    {
        Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != work)] };
        return Task.CompletedTask;
    }

    public Task RenameWorkAsync(WorkId before, WorkRecord after, CancellationToken cancellationToken)
    {
        Saved = Saved with { Works = [.. Saved.Works.Where(w => w.Id != before), after] };
        return Task.CompletedTask;
    }

    public Task SaveAcceptanceAsync(AcceptanceSignal acceptance, CancellationToken cancellationToken)
    {
        Saved = Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptance.Acceptor), acceptance] };
        return Task.CompletedTask;
    }

    public Task DeleteAcceptanceAsync(WorkAcceptor acceptor, CancellationToken cancellationToken)
    {
        Saved = Saved with { Acceptances = [.. Saved.Acceptances.Where(a => a.Acceptor != acceptor)] };
        return Task.CompletedTask;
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

    public Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken) => Task.CompletedTask;
}
