using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Works.Application;

/// <summary>
/// ワークの管理が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class WorksSubscriptions
{
    public static void Register(EventSubscriptions subscriptions, WorkTransferService transfers)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(transfers);

        // 配車から
        subscriptions.Subscribe(() => new WorkTransferPermissionRequestedSubscriber(transfers));
        subscriptions.Subscribe(() => new WorkTransferCanceledSubscriber(transfers));
    }
}

internal sealed class WorkTransferPermissionRequestedSubscriber(WorkTransferService transfers) : IEventSubscriber<TransferPermissionRequested>
{
    public Task HandleAsync(TransferPermissionRequested integrationEvent, CancellationToken cancellationToken) =>
        transfers.OnTransferPermissionRequestedAsync(integrationEvent, cancellationToken);
}

internal sealed class WorkTransferCanceledSubscriber(WorkTransferService transfers) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        transfers.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}
