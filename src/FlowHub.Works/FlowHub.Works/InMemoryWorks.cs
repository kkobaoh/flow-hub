using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;

namespace FlowHub.Works;

/// <summary>
/// DB に残さない、ワークの設定を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="WorksDatabase"/>。
/// </summary>
public static class InMemoryWorks
{
    /// <summary>まだ何も登録していない、DB に残さないワークの設定。</summary>
    /// <param name="devices">受け渡す相手の登録（ワークの設定のある装置を、使っている相手にする。ローダーの登録も書く）。</param>
    /// <remarks>ローダーの登録と設定のずれは、知らせない（DB に残さないので、保存に失敗しない）。</remarks>
    public static IWorkSettings Create(IEquipmentRegistry devices) => Create(devices, new IgnoringPublisher(), TimeProvider.System);

    /// <param name="devices">受け渡す相手の登録。</param>
    /// <param name="publisher">ローダーの登録と設定がずれたまま残ったことを知らせる。</param>
    public static IWorkSettings Create(IEquipmentRegistry devices, IEventPublisher publisher, TimeProvider timeProvider) =>
        new WorkSettingsService(new InMemoryWorkSettingsRepository(), devices, publisher, timeProvider);

    /// <summary>まだ何も入庫していない、DB に残さないワークの記録。</summary>
    /// <param name="settings">ワークの設定。</param>
    /// <param name="publisher">仮の ID を付けたこと、ローダーに置ける数を超えたことを知らせる。</param>
    public static IWorkLedger CreateLedger(IWorkSettings settings, IEventPublisher publisher, TimeProvider timeProvider)
    {
        var ledger = new WorkLedger(new InMemoryWorkLedgerRepository(), settings, publisher, timeProvider);
        ledger.AttachToSettings();
        return ledger;
    }

    /// <summary>何も残さない、ワークの記録の保存先。</summary>
    private sealed class InMemoryWorkLedgerRepository : IWorkLedgerRepository
    {
        public Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkLedgerSnapshot.Empty);

        public Task SaveWorkAsync(WorkRecord work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveTemporaryNumberAsync(int number, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteWorkAsync(WorkId work, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RenameWorkAsync(WorkId before, WorkRecord after, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveAcceptanceAsync(AcceptanceSignal acceptance, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>何も残さない保存先（設定は、<see cref="WorkSettingsService"/> がメモリに持つ）。</summary>
    private sealed class InMemoryWorkSettingsRepository : IWorkSettingsRepository
    {
        public Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkSettingsSnapshot.Empty);

        public Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveDeviceSettingAsync(DeviceWorkSetting setting, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteDeviceSettingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveLoaderSettingAsync(LoaderSerialNumber loader, LoaderWorkSetting setting, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteLoaderSettingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveRecipeAsync(Recipe recipe, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteRecipeAsync(RecipeId recipe, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveCarrierAsync(WorkForm form, CarrierTypeId carrier, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
