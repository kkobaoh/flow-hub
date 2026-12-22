using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.Tests.Shared;

/// <summary>公開されたイベントを捨てる（イベントを確かめないテストのため）。</summary>
internal sealed class IgnoringPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent => Task.CompletedTask;
}

/// <summary>公開されたイベントを、公開された順に覚える（届けない）。タイマーの処理は別のスレッドでも公開するので、ロックで守る。</summary>
internal sealed class RecordingPublisher : IEventPublisher
{
    private readonly Lock _lock = new();
    private readonly List<IIntegrationEvent> _published = [];

    /// <summary>公開されたイベントの、今の時点の写し（公開された順）。</summary>
    public IReadOnlyList<IIntegrationEvent> Published
    {
        get
        {
            lock (_lock)
            {
                return [.. _published];
            }
        }
    }

    /// <summary>公開されたイベントのうち、その種類のもの（公開された順）。</summary>
    public IEnumerable<TEvent> Of<TEvent>()
        where TEvent : IIntegrationEvent => Published.OfType<TEvent>();

    /// <summary>覚えたイベントを忘れる（ここから先に公開されたものだけを確かめるため）。</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _published.Clear();
        }
    }

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        lock (_lock)
        {
            _published.Add(integrationEvent);
        }

        return Task.CompletedTask;
    }
}

/// <summary>その種類のイベントを公開しようとすると失敗する（ほかは捨てる）。</summary>
internal sealed class FailingPublisher<TFailing> : IEventPublisher
    where TFailing : IIntegrationEvent
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent =>
        integrationEvent is TFailing ? throw new InvalidOperationException("公開に失敗しました（テスト）。") : Task.CompletedTask;
}
