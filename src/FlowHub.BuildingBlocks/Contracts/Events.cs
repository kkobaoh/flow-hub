namespace FlowHub.BuildingBlocks.Contracts;

/// <summary>
/// コンテキストの間でやり取りするイベント。公開する側のコンテキストの公開インターフェースに、過去形の名前の record で定義する。
/// </summary>
public interface IIntegrationEvent
{
    EventMetadata Metadata { get; }
}

/// <summary>
/// イベントのメタデータ。ログやトレースで、一連の流れと因果をたどるために使う。
/// </summary>
/// <param name="EventId">そのイベント自身の ID。起きた時刻の順に並ぶ GUID v7（時刻は渡した <see cref="TimeProvider"/> から取る。2026-12-21）。</param>
/// <param name="CorrelationId">一連の流れの ID（例：搬送 ID）。</param>
/// <param name="CausationId">直接のきっかけになったイベントの ID。流れの始まりなら null。</param>
/// <param name="OccurredAt">起きた時刻。</param>
public sealed record EventMetadata(Guid EventId, string CorrelationId, Guid? CausationId, DateTimeOffset OccurredAt)
{
    /// <summary>
    /// 流れの始まり（根）のイベントのメタデータを作る。きっかけのイベントはない（<see cref="CausationId"/> は null）。
    /// </summary>
    public static EventMetadata CreateRoot(string correlationId, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var now = timeProvider.GetUtcNow();
        return new EventMetadata(Guid.CreateVersion7(now), correlationId, null, now);
    }

    /// <summary>
    /// きっかけのイベントのメタデータから、同じ流れの次のイベントのメタデータを作る（流れの ID を引き継ぎ、きっかけの ID にそのイベントの ID を入れる）。
    /// </summary>
    public static EventMetadata CreateFrom(EventMetadata cause, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(cause);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var now = timeProvider.GetUtcNow();
        return new EventMetadata(Guid.CreateVersion7(now), cause.CorrelationId, cause.EventId, now);
    }
}

/// <summary>
/// イベントの購読者。C# の event（デリゲート）は使わず、このインターフェースを実装したクラスで購読する。
/// 同じイベントが2回届いても結果が変わらないように（冪等に）作る。
/// </summary>
public interface IEventSubscriber<in TEvent>
    where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}

/// <summary>
/// イベントを公開する。公開できるのは Application の層だけ。
/// </summary>
/// <remarks>
/// 約束：<see cref="PublishAsync"/> は、イベントをためるだけで、購読者を呼ばない（届けるのは、組み立てが後始末で呼ぶ
/// <c>IEventDelivery.FlushAsync</c>）。そのため、公開する側は、自分のロックを持ったまま公開してよく、購読者から自分のロックを取り直されて
/// 止まることはない（実装の <c>InProcessEventBus</c> のテスト「公開したイベントはFlushするまで届けない」で確かめる）。
/// 実装を差し替えるとき（アウトボックスなど）も、この約束を守る。
/// </remarks>
public interface IEventPublisher
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent;
}
