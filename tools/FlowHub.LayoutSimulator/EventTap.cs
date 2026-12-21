using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 起動の口で登録しておき、処理はあとでつなぐ購読（数え上げの入れ物は、起動したあとに作るため）。購読の登録は起動のときだけなので
/// （<see cref="IEventSubscriptions.Freeze"/>。R13。2026-12-21）、購読そのものは起動の口で足し、届いたものを、つないだ処理へ渡す。つなぐ前に届いたものは捨てる。
/// </summary>
internal sealed class EventTap<TEvent>
    where TEvent : IIntegrationEvent
{
    private volatile Action<TEvent>? _handle;

    /// <summary>購読を登録する（起動の口で呼ぶ）。</summary>
    public void Subscribe(IEventSubscriptions subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        subscriptions.Subscribe(() => new Listener(this));
    }

    /// <summary>届いたイベントを渡す処理をつなぐ（起動のあとで呼ぶ）。</summary>
    public void On(Action<TEvent> handle) => _handle = handle;

    private sealed class Listener(EventTap<TEvent> tap) : IEventSubscriber<TEvent>
    {
        public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
        {
            tap._handle?.Invoke(integrationEvent);
            return Task.CompletedTask;
        }
    }
}
