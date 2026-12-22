using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Application;

/// <summary>
/// ワークの搬送計画が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class WorkPlanningSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, WorkPlanningService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // ワークの管理から
        subscriptions.Subscribe(() => new WorkWaitingChangedSubscriber(service));
        subscriptions.Subscribe(() => new WorkRemovedSubscriber(service));

        // 配車から
        subscriptions.Subscribe(() => new WorkOperationStartedSubscriber(service));
        subscriptions.Subscribe(() => new WorkTransportCanceledSubscriber(service));
        subscriptions.Subscribe(() => new WorkTransportCanceledBeforeAssignmentSubscriber(service));
        subscriptions.Subscribe(() => new WorkTransportCompletedSubscriber(service));
    }
}

internal sealed class WorkTransportCanceledBeforeAssignmentSubscriber(WorkPlanningService service) : IEventSubscriber<TransportCanceledBeforeAssignment>
{
    public Task HandleAsync(TransportCanceledBeforeAssignment integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledBeforeAssignmentAsync(integrationEvent, cancellationToken);
}

internal sealed class WorkRemovedSubscriber(WorkPlanningService service) : IEventSubscriber<WorkRemoved>
{
    public Task HandleAsync(WorkRemoved integrationEvent, CancellationToken cancellationToken) =>
        service.OnWorkRemovedAsync(integrationEvent, cancellationToken);
}

internal sealed class WorkTransportCompletedSubscriber(WorkPlanningService service) : IEventSubscriber<TransportCompleted>
{
    public Task HandleAsync(TransportCompleted integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCompletedAsync(integrationEvent, cancellationToken);
}

internal sealed class WorkWaitingChangedSubscriber(WorkPlanningService service) : IEventSubscriber<WorkWaitingChanged>
{
    public Task HandleAsync(WorkWaitingChanged integrationEvent, CancellationToken cancellationToken) =>
        service.ReplanAsync(cancellationToken);
}

internal sealed class WorkOperationStartedSubscriber(WorkPlanningService service) : IEventSubscriber<OperationStarted>
{
    public Task HandleAsync(OperationStarted integrationEvent, CancellationToken cancellationToken) =>
        service.ReplanAsync(cancellationToken);
}

internal sealed class WorkTransportCanceledSubscriber(WorkPlanningService service) : IEventSubscriber<TransportCanceled>
{
    public Task HandleAsync(TransportCanceled integrationEvent, CancellationToken cancellationToken) =>
        service.OnTransportCanceledAsync(integrationEvent, cancellationToken);
}
