using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Application;

/// <summary>
/// ワークの管理が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class WorksSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, WorkTransferService transfers)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(transfers);

        // 配車から
        subscriptions.Subscribe(() => new WorkTransferPermissionRequestedSubscriber(transfers));
        subscriptions.Subscribe(() => new WorkTransferCanceledSubscriber(transfers));

        // 受け渡す相手（Equipment）から
        subscriptions.Subscribe(() => new WorkTransferReportedSubscriber(transfers));
    }
}

/// <summary>
/// 受け渡しの完了が届いた。ワークの管理が許可を出した受け渡しなら、所在を変えて配車に伝える。受け渡しの窓口は同じ完了を届け直すので、
/// 搬送と向きで重なりを捨てる。
/// </summary>
internal sealed class WorkTransferReportedSubscriber(WorkTransferService transfers) : IEventSubscriber<TransferReported>
{
    public Task HandleAsync(TransferReported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Requester != WorkTransportRequests.Requester)
        {
            return Task.CompletedTask; // ほかのコンテキストが許可を出した受け渡し
        }

        return integrationEvent.Transferred is WorkTransferred { Work: var work }
            ? transfers.ReportTransferCompletedAsync(integrationEvent.Transport, integrationEvent.Side, work, cancellationToken)
            : throw new InvalidOperationException($"ワークの受け渡しの完了に、ワークでない中身が届きました（{integrationEvent.Transferred}）。");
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
