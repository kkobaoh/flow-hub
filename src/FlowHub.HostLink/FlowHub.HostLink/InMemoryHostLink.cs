using FlowHub.BuildingBlocks.Contracts;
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
/// DB に残さない、上位との連携の窓口を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="HostLinkDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryHostLink
{
    /// <summary>まだ何も受けていない、DB に残さない上位との連携の窓口（ワーク）。</summary>
    /// <param name="sink">上位へ報告を送るポート。</param>
    /// <param name="ledger">ワークの記録（所在を読み、知らない ID の記録を作り、外へ出たワークを外す）。</param>
    /// <param name="settings">ワークの設定（ワークの形と、運ぶキャリアの種類を決める）。</param>
    /// <param name="equipment">受け渡す相手の登録（受け渡しパネルを読む）。</param>
    /// <param name="dispatching">配車（搬送を頼む、取りやめる）。</param>
    /// <param name="agvs">交通整理（AGV の一覧を読む）。</param>
    /// <param name="publisher">報告を捨てたこと、上位へ送れなくなったこと、頼みを待たせたわけを知らせる。</param>
    /// <param name="workMode">ワークの搬送のモード（段階1か段階2。段階2なら、装置とローダーの知らせを受けて覚える）。</param>
    public static Task<HostWorkLinkService> CreateAsync(
        IHostReportSink sink,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostReportSettings reportSettings,
        HostLinkMode workMode,
        CancellationToken cancellationToken) =>
        OpenAsync(
            new InMemoryCommandRepository(), new InMemoryReportRepository(), new InMemoryEquipmentRepository(), sink, ledger, settings, equipment, dispatching, agvs, publisher, timeProvider, reportSettings, workMode, cancellationToken);

    /// <summary>保存先を渡して、上位との連携の窓口を開く（残してあるものを読む）。</summary>
    internal static async Task<HostWorkLinkService> OpenAsync(
        IHostCommandRepository commands,
        IHostReportRepository reports,
        IHostEquipmentRepository heard,
        IHostReportSink sink,
        IWorkLedger ledger,
        IWorkSettings settings,
        IEquipmentDirectory equipment,
        IDispatchingService dispatching,
        IAgvDirectory agvs,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        HostReportSettings reportSettings,
        HostLinkMode workMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(equipment);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(agvs);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(reportSettings);

        var service = new HostWorkLinkService(
            commands, heard, new HostReportBook(reports, sink, publisher, timeProvider, reportSettings), ledger, settings, equipment, dispatching, agvs, publisher, timeProvider, workMode);
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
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
    }

    /// <summary>何も残さない、報告の帳面の保存先（報告は、帳面がメモリーに持つ）。</summary>
    private sealed class InMemoryReportRepository : IHostReportRepository
    {
        public Task<HostReportQueue> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(HostReportQueue.Empty);

        public Task SaveAsync(long lastSequence, IReadOnlyList<HostReport> added, IReadOnlyList<long> dropped, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(long sequence, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
