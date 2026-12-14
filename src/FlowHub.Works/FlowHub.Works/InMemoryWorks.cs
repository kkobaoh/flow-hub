using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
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

    /// <summary>
    /// ワークの受け渡しの窓口を作る（出した許可はメモリーにだけ持つ。DB に残すワークの記録にも、DB に残さない記録にも使う）。
    /// </summary>
    /// <param name="ledger">ワークの記録（<see cref="CreateLedger"/> か、<see cref="WorksDatabase.OpenLedgerAsync"/> で作ったもの）。</param>
    /// <param name="desk">受け渡しの窓口（Equipment。装置とローダーに許可を出し、完了を届ける）。</param>
    /// <param name="processing">装置に、加工をリクエストするポート。</param>
    /// <param name="externalCallTimeout">装置やローダーへ許可を送るときに待つ時間（省けば 10 秒）。</param>
    /// <exception cref="ArgumentException">ワークの管理が作ったワークの記録でないとき。</exception>
    public static WorkTransferService CreateTransfers(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan? externalCallTimeout = null) =>
        Transfers(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout, hostRequester: null);

    private static WorkTransferService Transfers(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan? externalCallTimeout, string? hostRequester)
    {
        ArgumentNullException.ThrowIfNull(desk);
        ArgumentNullException.ThrowIfNull(processing);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ledger is WorkLedger own
            ? new WorkTransferService(own, desk, processing, dispatching, publisher, timeProvider) { ExternalCallTimeout = externalCallTimeout ?? TimeSpan.FromSeconds(10), HostRequester = hostRequester }
            : throw new ArgumentException("ワークの管理が作ったワークの記録を渡してください。", nameof(ledger));
    }

    /// <summary>
    /// ワークの受け渡しの窓口を作る。上位の頼みで運ぶ搬送（<paramref name="hostDirected"/> の要求元）の受け渡しも扱う
    /// （その搬送では、装置で降ろしたあとの加工のリクエストを出さず、装置の上のワークは加工中でも積ませる）。
    /// </summary>
    /// <exception cref="ArgumentException">ワークの管理が作ったワークの記録でないとき。</exception>
    public static WorkTransferService CreateTransfers(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, HostDirectedTransports hostDirected, TimeSpan? externalCallTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(hostDirected);
        return Transfers(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout, hostDirected.Requester);
    }

    /// <summary>何も残さない、ワークの記録の保存先。</summary>
    private sealed class InMemoryWorkLedgerRepository : IWorkLedgerRepository
    {
        public Task<WorkLedgerSnapshot> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(WorkLedgerSnapshot.Empty);

        public Task SaveAsync(IReadOnlyList<LedgerWrite> writes, CancellationToken cancellationToken) => Task.CompletedTask;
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

        public Task SaveDesignationSourceAsync(DesignationSource source, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
