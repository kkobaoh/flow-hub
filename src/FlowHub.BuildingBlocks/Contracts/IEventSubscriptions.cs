namespace FlowHub.BuildingBlocks.Contracts;

/// <summary>
/// イベントの購読を登録する口。コンテキストごとの Subscriptions.cs が、起動のときに明示的に登録する（DI の自動スキャンは使わない）。
/// </summary>
public interface IEventSubscriptions
{
    /// <summary>
    /// イベントの購読を登録する。届けるときに、そのつどハンドラーを作る。起動のときだけ呼ぶ。
    /// </summary>
    /// <exception cref="InvalidOperationException">登録を固めたあと（起動を終えたあと）に呼んだとき。</exception>
    void Subscribe<TEvent>(Func<IEventSubscriber<TEvent>> createHandler)
        where TEvent : IIntegrationEvent;
}
