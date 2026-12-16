using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables;

/// <summary>
/// DB に残さない、入れ物の記録の窓口（消耗品のスタンダード）を作る（テストと、DB を使わない組み立てのため）。DB に残すものは
/// <see cref="Infrastructure.ConsumablesDatabase.OpenContainerLedgerAsync"/> で開く。
/// </summary>
public static class InMemoryContainers
{
    /// <param name="consumables">消耗品の管理（入れ物を運ぶために要る構成の写しを読む）。</param>
    /// <param name="requester">上位の頼みの搬送の要求元。</param>
    public static Task<ContainerLedger> CreateAsync(
        ConsumablesService consumables,
        IDispatchingService dispatching,
        ITransferDesk desk,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        string requester,
        CancellationToken cancellationToken) =>
        OpenAsync(new MemoryStore(), consumables, dispatching, desk, publisher, timeProvider, requester, TimeSpan.FromSeconds(10), cancellationToken);

    /// <summary>保存先を渡して、入れ物の記録の窓口を開く（残してある記録を読む。AGV の中だった入れ物は、所在不明にする）。</summary>
    internal static async Task<ContainerLedger> OpenAsync(
        IContainerStore store,
        ConsumablesService consumables,
        IDispatchingService dispatching,
        ITransferDesk desk,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        string requester,
        TimeSpan externalCallTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        var ledger = new ContainerLedger(store, consumables.ContainerSetup, dispatching, desk, publisher, timeProvider, requester) { ExternalCallTimeout = externalCallTimeout };
        ledger.LostOnRestart = await ledger.LoadAsync(cancellationToken).ConfigureAwait(false);
        return ledger;
    }

    /// <summary>メモリーにだけ持つ保存先（再起動すると消える）。</summary>
    private sealed class MemoryStore : IContainerStore
    {
        public Task<IReadOnlyList<ContainerRecord>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ContainerRecord>>([]);

        public Task SaveAsync(ContainerRecord record, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(ContainerId container, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
