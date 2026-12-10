using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 受け渡しが終わらないと知らせるタイマーの1回ぶん。番号で、数え直す前の古いタイマーを見分ける。
/// </summary>
/// <param name="Stage">受け渡しを始めたときの搬送の段階（時間が過ぎたとき、まだこの段階なら知らせる）。</param>
internal sealed record TransferOverdueTicket(TransportId Transport, long Number, TransportStage Stage, RequestTransferPermission Permission);

/// <summary>
/// 受け渡しが終わらないと知らせるタイマー（搬送ごと。受け渡しを始めるたびに数え直す）。
/// </summary>
/// <remarks>
/// ロックは持たない。配車の窓口のロックの中で使う。時間が過ぎたときの処理（<c>onElapsed</c>）は、窓口がロックを取って行う。
/// </remarks>
internal sealed class TransferOverdueTimers(TimeProvider timeProvider) : IDisposable
{
    private readonly Dictionary<TransportId, (ITimer Timer, long Number)> _timers = [];
    private long _number;

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間（既定5分）。</summary>
    public TimeSpan After { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 受け渡しを始めた。その搬送のタイマーを作り直す（前のタイマーは捨てる）。
    /// </summary>
    /// <param name="onElapsed">時間が過ぎたときに呼ぶ（タイマーのスレッドから、待たずに呼ぶ）。</param>
    public void Start(Transport transport, RequestTransferPermission permission, Func<TransferOverdueTicket, Task> onElapsed)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(permission);
        ArgumentNullException.ThrowIfNull(onElapsed);
        if (_timers.Remove(transport.Id, out var old))
        {
            old.Timer.Dispose();
        }

        var ticket = new TransferOverdueTicket(transport.Id, ++_number, transport.Stage, permission);
        var timer = timeProvider.CreateTimer(_ => _ = onElapsed(ticket), null, After, Timeout.InfiniteTimeSpan);
        _timers[transport.Id] = (timer, ticket.Number);
    }

    /// <summary>
    /// 時間が過ぎたタイマーを片づける。もう数え直したか、片づけたタイマーなら false（何もしない）。
    /// </summary>
    public bool TryEnd(TransferOverdueTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!_timers.TryGetValue(ticket.Transport, out var entry) || entry.Number != ticket.Number)
        {
            return false;
        }

        _timers.Remove(ticket.Transport);
        entry.Timer.Dispose();
        return true;
    }

    public void Dispose()
    {
        foreach (var (timer, _) in _timers.Values)
        {
            timer.Dispose();
        }

        _timers.Clear();
    }
}
