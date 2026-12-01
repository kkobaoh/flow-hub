using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の管理が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class ConsumablesSubscriptions
{
    public static void Register(EventSubscriptions subscriptions, ConsumablesService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // 配車から
        subscriptions.Subscribe(() => new TransferPermissionRequestedSubscriber(service));
        subscriptions.Subscribe(() => new TransportCanceledSubscriber(service));
    }
}

internal sealed class TransferPermissionRequestedSubscriber(ConsumablesService service) : IEventSubscriber<TransferPermissionRequested>
{
    public Task HandleAsync(TransferPermissionRequested integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransferPermissionRequestedAsync(integrationEvent, cancellationToken);
}

internal sealed class TransportCanceledSubscriber(ConsumablesService service) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}
