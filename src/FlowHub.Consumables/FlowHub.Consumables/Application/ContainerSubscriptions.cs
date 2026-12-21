using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 入れ物の記録（消耗品のスタンダード）が購読するイベントの一覧。消耗品のスタンダードのときだけ、組み立てが登録する。
/// 購読は、ここにだけ明示的に書く（消耗品の管理の購読は <see cref="ConsumablesSubscriptions"/>）。
/// </summary>
public static class ContainerSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, ContainerLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(ledger);

        // 配車から
        subscriptions.Subscribe(() => new ContainerPermissionRequestedSubscriber(ledger));

        // 受け渡す相手（Equipment）から
        subscriptions.Subscribe(() => new ContainerTransferReportedSubscriber(ledger));

        // 配車から（受け渡しの途中で取りやめた）
        subscriptions.Subscribe(() => new ContainerTransportCanceledSubscriber(ledger));
    }
}

internal sealed class ContainerPermissionRequestedSubscriber(ContainerLedger ledger) : IEventSubscriber<TransferPermissionRequested>
{
    public Task HandleAsync(TransferPermissionRequested integrationEvent, CancellationToken cancellationToken) =>
        ledger.OnTransferPermissionRequestedAsync(integrationEvent, cancellationToken);
}

internal sealed class ContainerTransferReportedSubscriber(ContainerLedger ledger) : IEventSubscriber<TransferReported>
{
    public Task HandleAsync(TransferReported integrationEvent, CancellationToken cancellationToken) =>
        ledger.OnTransferReportedAsync(integrationEvent, cancellationToken);
}

internal sealed class ContainerTransportCanceledSubscriber(ContainerLedger ledger) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        ledger.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}
