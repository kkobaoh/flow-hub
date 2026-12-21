using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の管理が購読するイベントの一覧。購読は、ここにだけ明示的に書く。
/// </summary>
public static class ConsumablesSubscriptions
{
    public static void Register(IEventSubscriptions subscriptions, ConsumablesService service)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(service);

        // 配車から
        subscriptions.Subscribe(() => new TransferPermissionRequestedSubscriber(service));
        subscriptions.Subscribe(() => new TransportCanceledSubscriber(service));

        // 受け渡す相手（Equipment）から
        subscriptions.Subscribe(() => new TransferReportedSubscriber(service));
    }
}

/// <summary>
/// 受け渡しの完了が届いた。消耗品の管理が許可を出した受け渡しなら、所在を変えて配車に伝える。受け渡しの窓口は同じ完了を届け直すので、
/// 搬送と向きで重なりを捨てる。
/// </summary>
internal sealed class TransferReportedSubscriber(ConsumablesService service) : IEventSubscriber<TransferReported>
{
    public Task HandleAsync(TransferReported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Requester != ConsumablesTransports.Requester)
        {
            return Task.CompletedTask; // ほかのコンテキストが許可を出した受け渡し
        }

        return integrationEvent.Transferred is ConsumablesTransferred { Ids: var ids }
            ? service.ReportTransferCompletedAsync(integrationEvent.Transport, integrationEvent.Side, ids, cancellationToken)
            : throw new InvalidOperationException($"消耗品の受け渡しの完了に、消耗品でない中身が届きました（{integrationEvent.Transferred}）。");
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
