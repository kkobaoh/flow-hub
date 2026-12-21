using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Equipment.Application;

/// <summary>
/// 受け渡す相手（Equipment）が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class EquipmentSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, TransferDesk desk)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(desk);

        // 配車から
        subscriptions.Subscribe(() => new TransferDeskCanceledSubscriber(desk));
    }
}

internal sealed class TransferDeskCanceledSubscriber(TransferDesk desk) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        desk.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}
