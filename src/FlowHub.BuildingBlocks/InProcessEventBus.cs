using System.Collections.Concurrent;
using System.Diagnostics;
using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.BuildingBlocks;

/// <summary>
/// 購読の一覧。コンテキストごとの Subscriptions.cs から、明示的に登録する（DI の自動スキャンは使わない）。
/// </summary>
/// <remarks>
/// 組み立てたあとに足す購読（構成を比べるシミュレーションの数え上げなど）は、ほかのスレッドがイベントを届けている途中に足されることがある。
/// 一覧は、足すたびに作り直した写しで持ち、届ける側は、そのイベントを届けはじめたときの写しを使う（足した購読は、次に届けはじめるイベントから届く）。
/// </remarks>
internal sealed class EventSubscriptions : IEventSubscriptions
{
    private readonly Lock _adding = new();
    private volatile Registration[] _handlers = [];
    private volatile bool _frozen;

    /// <summary>固めたか（起動を終えて、もう購読を足せないか）。</summary>
    public bool IsFrozen => _frozen;

    /// <summary>
    /// 購読の登録を固める（起動を終えたら、組み立てが呼ぶ）。このあと <see cref="Subscribe{TEvent}"/> を呼ぶと例外にする
    /// （登録は起動のときだけ。届けている途中に一覧が変わらないように。R13。2026-12-21）。
    /// </summary>
    public void Freeze()
    {
        lock (_adding)
        {
            _frozen = true;
        }
    }

    /// <summary>
    /// イベントの購読を登録する。届けるときに、そのつどハンドラーを作る。起動のときだけ呼ぶ。
    /// </summary>
    /// <exception cref="InvalidOperationException">固めたあと（起動を終えたあと）に呼んだとき。</exception>
    public void Subscribe<TEvent>(Func<IEventSubscriber<TEvent>> createHandler)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(createHandler);

        var registration = new Registration(typeof(TEvent), $"IEventSubscriber<{typeof(TEvent).Name}>", () =>
        {
            var handler = createHandler();
            return new SubscriberEntry(
                handler.GetType().Name,
                (integrationEvent, cancellationToken) => handler.HandleAsync((TEvent)integrationEvent, cancellationToken));
        });
        lock (_adding)
        {
            if (_frozen)
            {
                throw new InvalidOperationException($"起動を終えたあとは、購読を足せません（{typeof(TEvent).Name}）。足したい購読は、起動の口に渡してください。");
            }

            _handlers = [.. _handlers, registration];
        }
    }

    /// <summary>
    /// 購読しているイベントの種類（登録した順、重複なし）。
    /// </summary>
    public IReadOnlyList<Type> SubscribedEventTypes => _handlers.Select(entry => entry.EventType).Distinct().ToArray();

    /// <summary>そのイベントの種類の購読（登録した順。今の一覧の写しから選ぶので、届けている途中に足されても崩れない）。</summary>
    internal IReadOnlyList<Registration> HandlersFor(Type eventType) =>
        [.. _handlers.Where(entry => entry.EventType == eventType)];

    /// <summary>購読の登録。届けるときに <see cref="Create"/> でハンドラーを作る。</summary>
    /// <param name="Name">ハンドラーを作れなかったときに、失敗に添える名前（作れたら、ハンドラーの型の名前を使う）。</param>
    internal sealed record Registration(Type EventType, string Name, Func<SubscriberEntry> Create);

    internal sealed record SubscriberEntry(string Name, Func<IIntegrationEvent, CancellationToken, Task> HandleAsync);
}

/// <summary>
/// プロセスの中でイベントを届ける。公開したイベントはためておき、<see cref="FlushAsync"/> で届ける。
/// 処理（DB のコミットなど）が終わったあとに FlushAsync を呼ぶことで、「コミット後に届ける」形にする。
/// </summary>
/// <remarks>
/// <para>プロセスが落ちると、まだ届けていないイベントは失われる。必要になったら、失われないアウトボックス方式に差し替える。</para>
/// <para>
/// 複数のスレッドから同時に公開しても、FlushAsync を呼んでもよい。届けるのは一度に1つの FlushAsync だけで、
/// 届けている途中に呼ばれた FlushAsync は何もせずに戻る（そのあいだに公開されたイベントは、届けている側が続けて届ける）。
/// </para>
/// </remarks>
internal sealed class InProcessEventBus(EventSubscriptions subscriptions) : IEventPublisher, IEventDelivery
{
    /// <summary>イベントを届けるときのトレースの発生元。</summary>
    public static readonly ActivitySource ActivitySource = new(InProcessEvents.ActivitySourceName);

    private readonly ConcurrentQueue<IIntegrationEvent> _pending = new();

    /// <summary>届けている FlushAsync があるか（1 なら、ある）。</summary>
    private int _delivering;

    /// <summary>
    /// 手が空いているか（届けている FlushAsync がなく、たまっているイベントもない）。届けている途中に呼ばれた FlushAsync はすぐ戻るので、
    /// 戻ったあとに、それまでに公開したイベントが届いたかを確かめたいとき（テスト）に読む。
    /// </summary>
    public bool IsIdle => Volatile.Read(ref _delivering) == 0 && _pending.IsEmpty;

    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        _pending.Enqueue(integrationEvent);
        return Task.CompletedTask;
    }

    /// <summary>
    /// ためておいたイベントを、公開した順に、購読者へ登録した順に届ける。
    /// 失敗したハンドラーがあっても（ハンドラーを作れなかったときも）、ほかのハンドラーには届けてから、まとめて失敗を返す（<see cref="EventDeliveryException"/>。自動ではやり直さない）。
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        var failures = new List<EventHandlingFailure>();

        // 届け終えて手を離したあとに公開されたイベントがあれば、もう一度届ける（ほかに届けている側がいなければ）
        while (!_pending.IsEmpty && Interlocked.CompareExchange(ref _delivering, 1, 0) == 0)
        {
            try
            {
                await DeliverPendingAsync(failures, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _delivering, 0);
            }
        }

        if (failures.Count > 0)
        {
            throw new EventDeliveryException(failures);
        }
    }

    private async Task DeliverPendingAsync(List<EventHandlingFailure> failures, CancellationToken cancellationToken)
    {
        while (_pending.TryDequeue(out var integrationEvent))
        {
            foreach (var registration in subscriptions.HandlersFor(integrationEvent.GetType()))
            {
                // 作れなかったら、処理の失敗と同じに集め、残りの購読者には届ける（2026-12-10 に決定）
                EventSubscriptions.SubscriberEntry handler;
                try
                {
                    handler = registration.Create();
                }
                catch (Exception creationFailure) when (creationFailure is not OutOfMemoryException)
                {
                    failures.Add(new EventHandlingFailure(integrationEvent.GetType().Name, registration.Name, integrationEvent.Metadata.CorrelationId, creationFailure));
                    continue;
                }

                using var activity = StartActivity(integrationEvent, handler.Name);

                // 失敗しても次のハンドラーに届けるため、例外を投げない待ち方で待ち、あとで失敗を調べて集める
                var delivery = DeliverAsync(handler, integrationEvent, cancellationToken);
                await delivery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

                if (FailureOf(delivery) is { } failure)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, failure.Message);
                    failures.Add(new EventHandlingFailure(integrationEvent.GetType().Name, handler.Name, integrationEvent.Metadata.CorrelationId, failure));
                }
            }
        }
    }

    /// <summary>
    /// ハンドラーに届ける。ハンドラーが同期的に例外を投げても、返す Task の失敗として包む。
    /// </summary>
    private static async Task DeliverAsync(
        EventSubscriptions.SubscriberEntry handler,
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(integrationEvent, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 届けた結果の失敗。失敗していなければ null。
    /// </summary>
    private static Exception? FailureOf(Task delivery) =>
        delivery.IsFaulted ? delivery.Exception.InnerException
        : delivery.IsCanceled ? new TaskCanceledException(delivery)
        : null;

    private static Activity? StartActivity(IIntegrationEvent integrationEvent, string handlerName)
    {
        var activity = ActivitySource.StartActivity($"{integrationEvent.GetType().Name} -> {handlerName}");
        activity?.SetTag("flowhub.event_id", integrationEvent.Metadata.EventId);
        activity?.SetTag("flowhub.correlation_id", integrationEvent.Metadata.CorrelationId);
        activity?.SetTag("flowhub.causation_id", integrationEvent.Metadata.CausationId);
        return activity;
    }
}
