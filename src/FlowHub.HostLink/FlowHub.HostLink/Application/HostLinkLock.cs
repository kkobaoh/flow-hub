using FlowHub.BuildingBlocks.Contracts;
using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Application;

/// <summary>
/// 上位との連携の窓口（ワークの搬送の頼みの窓口、セルとしての窓口、消耗品の搬送の頼みの窓口）が共通に使う、ロックの包み。
/// 窓口ごとに1つ持ち、ロックを取る入り口は、すべてここを通す。
/// </summary>
/// <remarks>
/// <para>
/// 中で決めた報告は、ロックを持ったまま報告の帳面（<see cref="HostReportBook"/>）に足す（進み具合と所在の変化の順番を、起きた順のまま残すため）。
/// 途中で失敗しても、そこまでに決めた報告は足す（起きたことは、報告する）。上位へ送るのは、帳面が裏で行う（このロックを持ったまま、上位との通信を待たない）。
/// </para>
/// <para>同じイベント（同じ EventId）がもう一度届いたら、何もしない（新しいほうから決まった件数だけ覚える）。</para>
/// </remarks>
/// <param name="reports">報告の帳面（ほかの窓口と同じ帳面を使うこともある。連番は、帳面で1つにつながる）。</param>
/// <param name="afterAction">中の処理のあと、報告を帳面に足す前に、毎回することがあれば（ワークのコネクテッドの先回りの見直し）。</param>
internal sealed class HostLinkLock(HostReportBook reports, Func<Task>? afterAction = null) : IDisposable
{
    /// <summary>扱ったイベントを、新しいほうから覚えておく件数（同じイベントが2回届いても、報告を重ねない）。</summary>
    private const int HandledEventsKept = 1000;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<Guid> _handled = [];
    private readonly Queue<Guid> _handledOrder = new();

    /// <summary>ロックを取って処理する。中で決めた報告を、ロックを持ったまま帳面に足す。</summary>
    public async Task LockedAsync(Func<List<HostReportContent>, Task> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<HostReportContent> added = [];
            try
            {
                await action(added).ConfigureAwait(false);
                if (afterAction is not null)
                {
                    await afterAction().ConfigureAwait(false);
                }
            }
            finally
            {
                await reports.AppendAsync(added, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>イベントを扱う（ロックを取って）。同じイベント（同じ EventId）がもう一度届いたら、何もしない。</summary>
    public Task OnEventAsync(EventMetadata metadata, Func<List<HostReportContent>, Task> handle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(handle);
        return LockedAsync(
            added =>
            {
                if (!_handled.Add(metadata.EventId))
                {
                    return Task.CompletedTask;
                }

                _handledOrder.Enqueue(metadata.EventId);
                if (_handledOrder.Count > HandledEventsKept)
                {
                    _handled.Remove(_handledOrder.Dequeue());
                }

                return handle(added);
            },
            cancellationToken);
    }

    public void Dispose() => _gate.Dispose();
}
