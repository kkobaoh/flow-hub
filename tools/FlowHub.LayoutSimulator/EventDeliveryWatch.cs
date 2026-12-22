using System.Reflection;
using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// イベントを届け終えたかの見張り。組み立ての後始末（<see cref="FlowHubSystem.AfterWorkAsync"/>）は、ほかのスレッドが届けている途中なら、何もせずに戻る。
/// それでも「ためたイベントを、すべて届け終えた」と言えるまで待てるように、目印のイベントを公開して、それが届くのを待つ
/// （上位への報告は、裏のスレッドが送り、送ったあとの後始末もそのスレッドがする。届け終える前に、仮の時刻だけが先へ飛ばないようにする）。
/// </summary>
/// <remarks>
/// イベントは、公開した順に、一度に1つのスレッドが届ける。目印が届いたなら、目印より前に公開されたイベントは、すべて届け終えている。
/// 届けた先が公開した次のイベントは、目印のあとに並ぶことがあるので、「前の目印から今の目印までに、ほかのイベントが1つも届かなかった」回まで、目印を出し直す
/// （その回のあいだに公開されたイベントがなかった、つまり、残っているイベントがない）。数えるために、すべての種類のイベントを購読する。
/// </remarks>
internal sealed class EventDeliveryWatch
{
    /// <summary>目印が届くのを待つ、実時間の上限（届ける側が止まったときに、流すのを止めないため）。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private FlowHubSystem? _system;
    private long _delivered;
    private TaskCompletionSource<long>? _mark;

    /// <summary>
    /// すべての種類のイベントと目印の購読を登録する（起動の口で呼ぶ。登録は起動のときだけ。2026-12-21）。
    /// </summary>
    public void Subscribe(IEventSubscriptions subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        var count = typeof(EventDeliveryWatch).GetMethod(nameof(Count), BindingFlags.Instance | BindingFlags.NonPublic)!;
        var assemblies = typeof(FlowHubSystem).Assembly.GetReferencedAssemblies()
            .Where(name => name.Name is { } assembly && assembly.StartsWith("FlowHub.", StringComparison.Ordinal))
            .Select(Assembly.Load)
            .Append(typeof(FlowHubSystem).Assembly);
        foreach (var type in assemblies.SelectMany(assembly => assembly.GetTypes()).Where(type => type is { IsAbstract: false, IsGenericTypeDefinition: false } && typeof(IIntegrationEvent).IsAssignableFrom(type)))
        {
            count.MakeGenericMethod(type).Invoke(this, [subscriptions]);
        }

        subscriptions.Subscribe(() => new Listener<DeliveryMark>(_ => Volatile.Read(ref _mark)?.TrySetResult(Interlocked.Read(ref _delivered))));
    }

    /// <summary>見張る組み立てをつなぐ（起動のあとで呼ぶ）。</summary>
    public void Attach(FlowHubSystem system) => _system = system ?? throw new ArgumentNullException(nameof(system));

    /// <summary>ためたイベントを、すべて届け終えるまで待つ。</summary>
    public async Task WhenDeliveredAsync(CancellationToken cancellationToken)
    {
        long? before = null;
        while (true)
        {
            var mark = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _mark, mark);
            var system = _system ?? throw new InvalidOperationException("見張る組み立てを、まだつないでいません。");
            await system.Events.PublishAsync(new DeliveryMark(EventMetadata.CreateRoot("delivery-mark", TimeProvider.System)), cancellationToken).ConfigureAwait(false);
            await system.AfterWorkAsync(cancellationToken).ConfigureAwait(false);
            var delivered = await mark.Task.WaitAsync(Limit, cancellationToken).ConfigureAwait(false);
            if (delivered == before)
            {
                return;
            }

            before = delivered;
        }
    }

    private void Count<TEvent>(IEventSubscriptions subscriptions)
        where TEvent : IIntegrationEvent => subscriptions.Subscribe(() => new Listener<TEvent>(_ => Interlocked.Increment(ref _delivered)));

    /// <summary>目印のイベント（だれにも意味がない。届いた順を知るためだけに出す）。</summary>
    private sealed record DeliveryMark(EventMetadata Metadata) : IIntegrationEvent;

    private sealed class Listener<TEvent>(Action<TEvent> handle) : IEventSubscriber<TEvent>
        where TEvent : IIntegrationEvent
    {
        public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
        {
            handle(integrationEvent);
            return Task.CompletedTask;
        }
    }
}
