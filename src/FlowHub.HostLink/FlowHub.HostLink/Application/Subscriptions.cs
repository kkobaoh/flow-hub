using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>
/// 上位との連携が購読するイベントの一覧（上位への報告のもと）。購読は、ここにだけ明示的に書く。
/// </summary>
/// <remarks>
/// 警報として報告するのは、交通整理（AGV の異常、緊急停止、通信が切れているおそれ）と、配車とワークの管理が出すもの。
/// 警報が消えたこと（位置リセットが済んだ、アラームクリアが済んだ、また通信が来た）は報告しないので、購読しない。
/// </remarks>
public static class HostWorkLinkSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, HostWorkLinkService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // 配車から（搬送の進み具合、警報、運転のスタート）
        subscriptions.Subscribe(() => new HostTransportAssignedSubscriber(service));
        subscriptions.Subscribe(() => new HostTransportCompletedSubscriber(service));
        subscriptions.Subscribe(() => new HostTransportCanceledSubscriber(service));
        subscriptions.Subscribe(() => new HostTransportCanceledBeforeAssignmentSubscriber(service));
        subscriptions.Subscribe(() => new HostTransportInterruptedSubscriber(service));
        subscriptions.Subscribe(() => new HostTransportUnassignableSubscriber(service));
        subscriptions.Subscribe(() => new HostTransferOverdueSubscriber(service));
        subscriptions.Subscribe(() => new HostOperationStartedSubscriber(service));
        subscriptions.Subscribe(() => new HostApproachEndedSubscriber(service)); // 先回りで寄せた AGV を、配車が使えなくなった（コネクテッド）

        // 交通整理から（AGV の警報）
        subscriptions.Subscribe(() => new HostAgvFaultedSubscriber(service));
        subscriptions.Subscribe(() => new HostAgvStoppedSubscriber(service));
        subscriptions.Subscribe(() => new HostAgvContactLostSubscriber(service));

        // ワークの管理から（所在の変化、ID の照合の結果、警報）
        subscriptions.Subscribe(() => new HostWorkLocationChangedSubscriber(service));
        subscriptions.Subscribe(() => new HostWorkRemovedSubscriber(service));
        subscriptions.Subscribe(() => new HostWorkTemporaryIdReplacedSubscriber(service));
        subscriptions.Subscribe(() => new HostWorkTransferMismatchedSubscriber(service));
        subscriptions.Subscribe(() => new HostWorkTransferNotGrantedSubscriber(service));
        subscriptions.Subscribe(() => new HostWorkTransferGrantFailedSubscriber(service));
    }
}

internal sealed class HostTransportAssignedSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportAssigned>
{
    public Task HandleAsync(TransportAssigned integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportAssignedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransportCompletedSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportCompleted>
{
    public Task HandleAsync(TransportCompleted integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCompletedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransportCanceledSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransportCanceledBeforeAssignmentSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportCanceledBeforeAssignment>
{
    public Task HandleAsync(TransportCanceledBeforeAssignment integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledBeforeAssignmentAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransportInterruptedSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportInterrupted>
{
    public Task HandleAsync(TransportInterrupted integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportInterruptedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransportUnassignableSubscriber(HostWorkLinkService service) : IEventSubscriber<TransportUnassignable>
{
    public Task HandleAsync(TransportUnassignable integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportUnassignableAsync(integrationEvent, cancellationToken);
}

internal sealed class HostTransferOverdueSubscriber(HostWorkLinkService service) : IEventSubscriber<TransferOverdue>
{
    public Task HandleAsync(TransferOverdue integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransferOverdueAsync(integrationEvent, cancellationToken);
}

internal sealed class HostOperationStartedSubscriber(HostWorkLinkService service) : IEventSubscriber<OperationStarted>
{
    public Task HandleAsync(OperationStarted integrationEvent, CancellationToken cancellationToken) =>
        service.OnOperationStartedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostApproachEndedSubscriber(HostWorkLinkService service) : IEventSubscriber<ApproachEnded>
{
    public Task HandleAsync(ApproachEnded integrationEvent, CancellationToken cancellationToken) =>
        service.OnApproachEndedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostAgvFaultedSubscriber(HostWorkLinkService service) : IEventSubscriber<AgvFaulted>
{
    public Task HandleAsync(AgvFaulted integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvFaultedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostAgvStoppedSubscriber(HostWorkLinkService service) : IEventSubscriber<AgvStopped>
{
    public Task HandleAsync(AgvStopped integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvStoppedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostAgvContactLostSubscriber(HostWorkLinkService service) : IEventSubscriber<AgvContactLost>
{
    public Task HandleAsync(AgvContactLost integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvContactLostAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkLocationChangedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkLocationChanged>
{
    public Task HandleAsync(WorkLocationChanged integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkLocationChangedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkRemovedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkRemoved>
{
    public Task HandleAsync(WorkRemoved integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkRemovedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkTemporaryIdReplacedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkTemporaryIdReplaced>
{
    public Task HandleAsync(WorkTemporaryIdReplaced integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTemporaryIdReplacedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkTransferMismatchedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkTransferMismatched>
{
    public Task HandleAsync(WorkTransferMismatched integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTransferMismatchedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkTransferNotGrantedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkTransferNotGranted>
{
    public Task HandleAsync(WorkTransferNotGranted integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTransferNotGrantedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostWorkTransferGrantFailedSubscriber(HostWorkLinkService service) : IEventSubscriber<WorkTransferGrantFailed>
{
    public Task HandleAsync(WorkTransferGrantFailed integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTransferGrantFailedAsync(integrationEvent, cancellationToken);
}

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド）が購読するイベントの一覧（上位への報告のもと）。購読は、ここにだけ明示的に書く。
/// </summary>
/// <remarks>
/// 搬送の頼みの窓口（<see cref="HostWorkLinkSubscriptions"/>）とは、どちらか片方だけを登録する（モードで決まる）。
/// ワークの入庫は、イベントではなく、組み立てが、ローダーの知らせをワークの記録に渡したあとで伝える（<see cref="HostCellLinkService.OnWorkEnteredAsync"/>）。
/// </remarks>
public static class HostCellSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, HostCellLinkService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // 配車から（セルの中の搬送の終わり、警報、運転のスタート）
        subscriptions.Subscribe(() => new HostCellTransportCompletedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellTransportCanceledSubscriber(service));
        subscriptions.Subscribe(() => new HostCellTransportInterruptedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellTransferOverdueSubscriber(service));
        subscriptions.Subscribe(() => new HostCellOperationStartedSubscriber(service));

        // 交通整理から（AGV の警報）
        subscriptions.Subscribe(() => new HostCellAgvFaultedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellAgvStoppedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellAgvContactLostSubscriber(service));

        // ワークの管理から（所在と加工の段階の変化、記録から外した、警報）
        subscriptions.Subscribe(() => new HostCellWorkLocationChangedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellWorkRemovedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellWorkTemporaryIdReplacedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellWorkTransferNotGrantedSubscriber(service));
        subscriptions.Subscribe(() => new HostCellWorkTransferGrantFailedSubscriber(service));
    }
}

internal sealed class HostCellTransportCompletedSubscriber(HostCellLinkService service) : IEventSubscriber<TransportCompleted>
{
    public Task HandleAsync(TransportCompleted integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCompletedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellTransportCanceledSubscriber(HostCellLinkService service) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellTransportInterruptedSubscriber(HostCellLinkService service) : IEventSubscriber<TransportInterrupted>
{
    public Task HandleAsync(TransportInterrupted integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportInterruptedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellTransferOverdueSubscriber(HostCellLinkService service) : IEventSubscriber<TransferOverdue>
{
    public Task HandleAsync(TransferOverdue integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransferOverdueAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellOperationStartedSubscriber(HostCellLinkService service) : IEventSubscriber<OperationStarted>
{
    public Task HandleAsync(OperationStarted integrationEvent, CancellationToken cancellationToken) =>
        service.OnOperationStartedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellAgvFaultedSubscriber(HostCellLinkService service) : IEventSubscriber<AgvFaulted>
{
    public Task HandleAsync(AgvFaulted integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvFaultedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellAgvStoppedSubscriber(HostCellLinkService service) : IEventSubscriber<AgvStopped>
{
    public Task HandleAsync(AgvStopped integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvStoppedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellAgvContactLostSubscriber(HostCellLinkService service) : IEventSubscriber<AgvContactLost>
{
    public Task HandleAsync(AgvContactLost integrationEvent, CancellationToken cancellationToken) =>
        service.OnAgvContactLostAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellWorkLocationChangedSubscriber(HostCellLinkService service) : IEventSubscriber<WorkLocationChanged>
{
    public Task HandleAsync(WorkLocationChanged integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkLocationChangedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellWorkRemovedSubscriber(HostCellLinkService service) : IEventSubscriber<WorkRemoved>
{
    public Task HandleAsync(WorkRemoved integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkRemovedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellWorkTemporaryIdReplacedSubscriber(HostCellLinkService service) : IEventSubscriber<WorkTemporaryIdReplaced>
{
    public Task HandleAsync(WorkTemporaryIdReplaced integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTemporaryIdReplacedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellWorkTransferNotGrantedSubscriber(HostCellLinkService service) : IEventSubscriber<WorkTransferNotGranted>
{
    public Task HandleAsync(WorkTransferNotGranted integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTransferNotGrantedAsync(integrationEvent, cancellationToken);
}

internal sealed class HostCellWorkTransferGrantFailedSubscriber(HostCellLinkService service) : IEventSubscriber<WorkTransferGrantFailed>
{
    public Task HandleAsync(WorkTransferGrantFailed integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkTransferGrantFailedAsync(integrationEvent, cancellationToken);
}
