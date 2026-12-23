using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>
/// 上位との連携の窓口（消耗品のスタンダード）が購読するイベントの一覧（上位への報告のもと）。購読は、ここにだけ明示的に書く。
/// ワークの窓口の購読（<see cref="HostWorkLinkSubscriptions"/>）と同じ並びで、ワークの管理の代わりに、消耗品の管理の入れ物の記録から受ける。
/// </summary>
/// <remarks>
/// AGV の警報と運転のスタートは、ワークの窓口と帳面を分け合うときは、ワークの窓口が報告する（この窓口は、受けても報告しない：<see cref="HostSystemReporting"/>）。
/// </remarks>
public static class HostConsumableSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, HostConsumableLinkService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // 配車から（搬送の進み具合、警報、運転のスタート）
        subscriptions.Subscribe(() => new HostContainerTransportAssignedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransportCompletedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransportCanceledSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransportCanceledBeforeAssignmentSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransportInterruptedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransportUnassignableSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransferOverdueSubscriber(service));
        subscriptions.Subscribe(() => new HostConsumableOperationStartedSubscriber(service));

        // 交通整理から（AGV の警報）
        subscriptions.Subscribe(() => new HostConsumableAgvFaultedSubscriber(service));
        subscriptions.Subscribe(() => new HostConsumableAgvStoppedSubscriber(service));
        subscriptions.Subscribe(() => new HostConsumableAgvContactLostSubscriber(service));

        // 消耗品の管理から（入れ物の所在の変化、ID の照合の結果、警報）
        subscriptions.Subscribe(() => new HostContainerLocationChangedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerRemovedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransferMismatchedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransferNotGrantedSubscriber(service));
        subscriptions.Subscribe(() => new HostContainerTransferGrantFailedSubscriber(service));
    }
}

internal sealed class HostContainerTransportAssignedSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportAssigned>
{
    public Task HandleAsync(TransportAssigned integrationEvent, CancellationToken cancellationToken) => service.OnTransportAssignedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransportCompletedSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportCompleted>
{
    public Task HandleAsync(TransportCompleted integrationEvent, CancellationToken cancellationToken) => service.OnTransportCompletedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransportCanceledSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) => service.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransportCanceledBeforeAssignmentSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportCanceledBeforeAssignment>
{
    public Task HandleAsync(TransportCanceledBeforeAssignment integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledBeforeAssignmentAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransportInterruptedSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportInterrupted>
{
    public Task HandleAsync(TransportInterrupted integrationEvent, CancellationToken cancellationToken) => service.OnTransportInterruptedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransportUnassignableSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransportUnassignable>
{
    public Task HandleAsync(TransportUnassignable integrationEvent, CancellationToken cancellationToken) => service.OnTransportUnassignableAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransferOverdueSubscriber(HostConsumableLinkService service) : IEventSubscriber<TransferOverdue>
{
    public Task HandleAsync(TransferOverdue integrationEvent, CancellationToken cancellationToken) => service.OnTransferOverdueAsync(integrationEvent, cancellationToken);
}

internal sealed class HostConsumableOperationStartedSubscriber(HostConsumableLinkService service) : IEventSubscriber<OperationStarted>
{
    public Task HandleAsync(OperationStarted integrationEvent, CancellationToken cancellationToken) => service.OnOperationStartedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostConsumableAgvFaultedSubscriber(HostConsumableLinkService service) : IEventSubscriber<AgvFaulted>
{
    public Task HandleAsync(AgvFaulted integrationEvent, CancellationToken cancellationToken) => service.OnAgvFaultedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostConsumableAgvStoppedSubscriber(HostConsumableLinkService service) : IEventSubscriber<AgvStopped>
{
    public Task HandleAsync(AgvStopped integrationEvent, CancellationToken cancellationToken) => service.OnAgvStoppedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostConsumableAgvContactLostSubscriber(HostConsumableLinkService service) : IEventSubscriber<AgvContactLost>
{
    public Task HandleAsync(AgvContactLost integrationEvent, CancellationToken cancellationToken) => service.OnAgvContactLostAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerLocationChangedSubscriber(HostConsumableLinkService service) : IEventSubscriber<ContainerLocationChanged>
{
    public Task HandleAsync(ContainerLocationChanged integrationEvent, CancellationToken cancellationToken) => service.OnContainerLocationChangedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerRemovedSubscriber(HostConsumableLinkService service) : IEventSubscriber<ContainerRemoved>
{
    public Task HandleAsync(ContainerRemoved integrationEvent, CancellationToken cancellationToken) => service.OnContainerRemovedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransferMismatchedSubscriber(HostConsumableLinkService service) : IEventSubscriber<ContainerTransferMismatched>
{
    public Task HandleAsync(ContainerTransferMismatched integrationEvent, CancellationToken cancellationToken) => service.OnContainerTransferMismatchedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransferNotGrantedSubscriber(HostConsumableLinkService service) : IEventSubscriber<ContainerTransferNotGranted>
{
    public Task HandleAsync(ContainerTransferNotGranted integrationEvent, CancellationToken cancellationToken) => service.OnContainerTransferNotGrantedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostContainerTransferGrantFailedSubscriber(HostConsumableLinkService service) : IEventSubscriber<ContainerTransferGrantFailed>
{
    public Task HandleAsync(ContainerTransferGrantFailed integrationEvent, CancellationToken cancellationToken) => service.OnContainerTransferGrantFailedAsync(integrationEvent, cancellationToken);
}
