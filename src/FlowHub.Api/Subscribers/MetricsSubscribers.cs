using FlowHub.Api.Observability;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api;

/// <summary>搬送に AGV を割り当てた：割り当てまでの時間を記録する（P2）。</summary>
internal sealed class TransportAssignedMetric(FlowHubMetrics metrics) : IEventSubscriber<TransportAssigned>
{
    public Task HandleAsync(TransportAssigned integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordAssigned(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>消耗品の管理の、外との通信の失敗を数える（P2）。</summary>
internal sealed class ExternalCallFailedMetric(FlowHubMetrics metrics) : IEventSubscriber<ExternalCallFailed>
{
    public Task HandleAsync(ExternalCallFailed integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordFailure(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>ワークの受け渡しの許可を送れなかったことを数える（P2）。</summary>
internal sealed class WorkTransferGrantFailedMetric(FlowHubMetrics metrics) : IEventSubscriber<WorkTransferGrantFailed>
{
    public Task HandleAsync(WorkTransferGrantFailed integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordFailure(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>入れ物の受け渡しの許可を送れなかったことを数える（P2）。</summary>
internal sealed class ContainerTransferGrantFailedMetric(FlowHubMetrics metrics) : IEventSubscriber<ContainerTransferGrantFailed>
{
    public Task HandleAsync(ContainerTransferGrantFailed integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordFailure(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>加工のリクエストに返事がなかったことを数える（P2）。</summary>
internal sealed class ProcessingRequestFailedMetric(FlowHubMetrics metrics) : IEventSubscriber<ProcessingRequestFailed>
{
    public Task HandleAsync(ProcessingRequestFailed integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordFailure(integrationEvent);
        return Task.CompletedTask;
    }
}

/// <summary>上位へ報告が届かなくなったことを数える（P2）。</summary>
internal sealed class HostConnectionChangedMetric(FlowHubMetrics metrics) : IEventSubscriber<HostConnectionChanged>
{
    public Task HandleAsync(HostConnectionChanged integrationEvent, CancellationToken cancellationToken)
    {
        metrics.RecordFailure(integrationEvent);
        return Task.CompletedTask;
    }
}
