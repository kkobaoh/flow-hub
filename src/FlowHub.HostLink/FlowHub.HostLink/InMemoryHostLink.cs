using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink;

/// <summary>
/// DB に残さない、報告の帳面と上位との連携の窓口を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="HostLinkDatabase"/> で開く。
/// </summary>
/// <remarks>報告の帳面（<see cref="HostReportChannel"/>）は、組み立てが1つだけ開き、窓口で分け合う。</remarks>
public static class InMemoryHostLink
{
    /// <summary>DB に残さない、報告の帳面を開く（開いたら、すぐ確かめを1回送る）。</summary>
    /// <param name="sink">上位へ報告を送るポート。</param>
    /// <param name="publisher">報告を捨てたこと、上位へ送れなくなったことを知らせる。</param>
    public static Task<HostReportChannel> CreateReportsAsync(
        IHostReportSink sink, IEventPublisher publisher, TimeProvider timeProvider, HostReportSettings reportSettings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(reportSettings);
        return HostReportChannel.OpenAsync(new InMemoryReportRepository(), sink, publisher, timeProvider, reportSettings, cancellationToken);
    }

    /// <summary>まだ何も受けていない、DB に残さない上位との連携の窓口（ワーク）。</summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="ledger">ワークの記録（所在を読み、知らない ID の記録を作り、外へ出たワークを外す）。</param>
    /// <param name="settings">ワークの設定（ワークの形と、運ぶキャリアの種類を決める）。</param>
    /// <param name="equipment">受け渡す相手の登録（受け渡しパネルを読む）。</param>
    /// <param name="dispatching">配車（搬送を頼む、取りやめる）。</param>
    /// <param name="approaches">配車の、寄せておく頼みの口（コネクテッドの先回りが使う）。</param>
    /// <param name="agvs">交通整理（AGV の一覧を読む）。</param>
    /// <param name="publisher">頼みを待たせたわけ、先回りの判断のわけを知らせる。</param>
    /// <param name="prepositionSettings">先回りの決めごと（コネクテッド）。</param>
    /// <param name="holdSettings">頼みを待たせる決めごと（待たせる期限。コネクテッド）。</param>
    /// <param name="workMode">ワークの搬送のモード（スタンダードかコネクテッド。コネクテッドなら、装置とローダーの知らせを受けて覚え、先回りする）。</param>
    public static Task<HostWorkLinkService> CreateAsync(
        HostReportChannel reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvApproaches approaches,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostPrepositionSettings prepositionSettings,
        HostHoldSettings holdSettings,
        HostLinkMode workMode,
        CancellationToken cancellationToken) =>
        OpenAsync(
            new HostLinkStores(new InMemoryCommandRepository(), new InMemoryEquipmentRepository(), new InMemoryProcessRepository()),
            reports, ledger, settings, equipment, dispatching, approaches, agvs, publisher, timeProvider, prepositionSettings, holdSettings, workMode, cancellationToken);

    /// <summary>保存先を渡して、上位との連携の窓口を開く（残してあるものを読む。報告の帳面は、分け合うもの）。</summary>
    internal static async Task<HostWorkLinkService> OpenAsync(
        HostLinkStores stores,
        HostReportChannel reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvApproaches approaches,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostPrepositionSettings prepositionSettings,
        HostHoldSettings holdSettings,
        HostLinkMode workMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stores);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(equipment);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(approaches);
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(prepositionSettings);
        ArgumentNullException.ThrowIfNull(holdSettings);

        var service = new HostWorkLinkService(
            stores.Commands,
            stores.Heard,
            stores.Processes,
            reports.Book,
            ledger,
            settings,
            equipment,
            dispatching,
            approaches,
            agvs,
            publisher,
            timeProvider,
            prepositionSettings,
            holdSettings,
            workMode)
        {
            SharesReports = true,
        };
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>
    /// DB を使わない、セルとしての窓口（上位とつなぐインテグレーテッド）を作る（受けた指定は、メモリーにだけ持つ）。
    /// </summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="operation">運転状態を切り替えるポート（上位からのスタートと停止）。</param>
    public static Task<HostCellLinkService> CreateCellAsync(
        HostReportChannel reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IHostOperationSwitch operation,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        CancellationToken cancellationToken) =>
        OpenCellAsync(new InMemoryDesignationRepository(), reports, ledger, settings, operation, agvs, publisher, timeProvider, cancellationToken);

    /// <summary>保存先を渡して、セルとしての窓口を開く（残してある指定を読む。報告の帳面は、分け合うもの）。</summary>
    internal static async Task<HostCellLinkService> OpenCellAsync(
        IHostDesignationRepository designations,
        HostReportChannel reports,
        IWorkLedger ledger,
        IWorkSettings settings,
        IHostOperationSwitch operation,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(designations);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var service = new HostCellLinkService(designations, reports.Book, ledger, settings, operation, agvs, publisher, timeProvider) { SharesReports = true };
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>DB を使わない、上位との連携の窓口（消耗品のスタンダード）を作る（受けた頼みは、メモリーにだけ持つ）。</summary>
    /// <param name="reports">報告の帳面（組み立てが開いて、窓口で分け合う）。</param>
    /// <param name="containers">消耗品の管理の、入れ物の記録。</param>
    /// <param name="systemReporting">AGV の警報と運転の状態を、この窓口が報告するか。</param>
    public static Task<HostConsumableLinkService> CreateConsumablesAsync(
        HostReportChannel reports,
        IContainerLedger containers,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        TimeProvider timeProvider,
        HostSystemReporting systemReporting,
        CancellationToken cancellationToken) =>
        OpenConsumablesAsync(new InMemoryContainerCommandRepository(), reports, containers, dispatching, agvs, timeProvider, systemReporting, cancellationToken);

    /// <summary>保存先を渡して、上位との連携の窓口（消耗品）を開く（残してある頼みを読む。報告の帳面は、分け合うもの）。</summary>
    internal static async Task<HostConsumableLinkService> OpenConsumablesAsync(
        IHostContainerCommandRepository commands,
        HostReportChannel reports,
        IContainerLedger containers,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        TimeProvider timeProvider,
        HostSystemReporting systemReporting,
        CancellationToken cancellationToken)
    {
        var service = new HostConsumableLinkService(commands, reports, containers, dispatching, agvs, timeProvider, systemReporting);
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }

    /// <summary>何も残さない、受けた指定の保存先（指定は、窓口がメモリーに持つ）。</summary>
    private sealed class InMemoryDesignationRepository : IHostDesignationRepository
    {
        public Task<IReadOnlyList<HostDesignation>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HostDesignation>>([]);

        public Task SaveAsync(HostDesignation designation, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>何も残さない、時間の実績の保存先（実績は、窓口がメモリーに持つ）。</summary>
    private sealed class InMemoryProcessRepository : IHostProcessRepository
    {
        public Task<HostProcessRecords> LoadAsync(DateTimeOffset waitsSince, CancellationToken cancellationToken) => Task.FromResult(HostProcessRecords.Empty);

        public Task SaveRunsAsync(DeviceSerialNumber device, IReadOnlyList<HostProcessRun> runs, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task AddWaitAsync(HostPickupWait wait, DateTimeOffset purgeBefore, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>何も残さない、装置とローダーの知らせの覚えの保存先（覚えは、窓口がメモリーに持つ）。</summary>
    private sealed class InMemoryEquipmentRepository : IHostEquipmentRepository
    {
        public Task<IReadOnlyList<HostHeardEquipment>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HostHeardEquipment>>([]);

        public Task SaveAsync(HostHeardEquipment heard, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>何も残さない、受けた頼みの保存先（頼みは、窓口がメモリーに持つ）。</summary>
    private sealed class InMemoryCommandRepository : IHostCommandRepository
    {
        public Task<IReadOnlyList<HostCommand>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HostCommand>>([]);

        public Task SaveAsync(HostCommand command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>何も残さない、受けた入れ物の頼みの保存先（頼みは、窓口がメモリーに持つ）。</summary>
    private sealed class InMemoryContainerCommandRepository : IHostContainerCommandRepository
    {
        public Task<IReadOnlyList<HostContainerCommand>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HostContainerCommand>>([]);

        public Task SaveAsync(HostContainerCommand command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>何も残さない、報告の帳面の保存先（報告は、帳面がメモリーに持つ）。</summary>
    private sealed class InMemoryReportRepository : IHostReportRepository
    {
        public Task<HostReportQueue> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(HostReportQueue.Empty);

        public Task SaveAsync(long lastSequence, IReadOnlyList<HostReport> added, IReadOnlyList<long> dropped, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(long sequence, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
