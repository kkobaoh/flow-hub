using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.BuildingBlocks;

/// <summary>
/// プロセスの中でイベントを届ける仕組みの入り口（組み立てとテストが作る）。購読の一覧と、公開する口・届ける口をまとめて持つ。
/// 中の型（購読の一覧 <c>EventSubscriptions</c>、届ける <c>InProcessEventBus</c>）は internal で、外には Contracts の口だけを見せる（2026-12-21）。
/// </summary>
/// <remarks>
/// コンテキストには、購読を登録する口 <see cref="Subscriptions"/> と、公開する口（<see cref="IEventPublisher"/> としてのこの入り口）を渡す。
/// 組み立ては、起動を終えたら <see cref="Freeze"/> で登録を固め、後始末で <see cref="FlushAsync"/> を呼んで届ける。
/// </remarks>
public sealed class InProcessEvents : IEventPublisher, IEventDelivery
{
    /// <summary>イベントを届けるときのトレースの発生元の名前（<see cref="System.Diagnostics.ActivitySource"/>）。</summary>
    public const string ActivitySourceName = "FlowHub.Events";

    private readonly EventSubscriptions _subscriptions = new();
    private readonly InProcessEventBus _bus;

    public InProcessEvents()
    {
        _bus = new InProcessEventBus(_subscriptions);
    }

    /// <summary>購読を登録する口（コンテキストの Subscriptions.cs に渡す）。</summary>
    public IEventSubscriptions Subscriptions => _subscriptions;

    /// <summary>登録を固めたか（起動を終えて、もう購読を足せないか）。</summary>
    public bool IsFrozen => _subscriptions.IsFrozen;

    /// <summary>購読しているイベントの種類（登録した順、重複なし）。</summary>
    public IReadOnlyList<Type> SubscribedEventTypes => _subscriptions.SubscribedEventTypes;

    /// <inheritdoc />
    public bool IsIdle => _bus.IsIdle;

    /// <summary>購読の登録を固める（起動を終えたら、組み立てが呼ぶ）。このあと購読を足すと例外にする。</summary>
    public void Freeze() => _subscriptions.Freeze();

    /// <inheritdoc />
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent =>
        _bus.PublishAsync(integrationEvent, cancellationToken);

    /// <inheritdoc />
    public Task FlushAsync(CancellationToken cancellationToken) => _bus.FlushAsync(cancellationToken);
}
