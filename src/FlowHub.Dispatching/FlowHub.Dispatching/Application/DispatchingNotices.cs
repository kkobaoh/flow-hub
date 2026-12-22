using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 配車のイベントを公開する。メタデータ（相関 ID と時刻）を付けて渡す。
/// </summary>
internal sealed class DispatchingNotices(IEventPublisher publisher, TimeProvider timeProvider)
{
    public Task PublishAsync(string correlationId, Func<EventMetadata, IIntegrationEvent> create, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        return publisher.PublishAsync(create(EventMetadata.CreateRoot(correlationId, timeProvider)), cancellationToken);
    }
}
