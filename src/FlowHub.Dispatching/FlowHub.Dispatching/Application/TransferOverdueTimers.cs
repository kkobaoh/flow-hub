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
/// タイマーの登録（<see cref="Start"/>、<see cref="TryEnd"/>）は、配車の窓口のロックの中で使う。時間が過ぎたときの処理（<c>onElapsed</c>）は、
/// 窓口がロックを取って行う。その処理は、だれも待たずに走る（投げっぱなし）。処理で起きた例外は、組み立てがつないだ口
/// （<see cref="AttachFailures"/>）へ、どの処理かを添えて渡す（ログと画面で知らせるのは組み立て。自動ではやり直さない。
/// docs/domain/system.md「イベントを受けた処理が失敗したとき」と同じ扱い）。口をつないでいなければ、例外はタイマーの処理のタスクに残す。
/// 走っている処理の覚え（<see cref="WhenIdleAsync"/> のため）だけは、タイマーのスレッドからも触るので、自前のロックで守る。
/// </remarks>
internal sealed class TransferOverdueTimers(TimeProvider timeProvider) : IDisposable
{
    private readonly Dictionary<TransportId, (ITimer Timer, long Number)> _timers = [];
    private long _number;

    private readonly Lock _sync = new();

    /// <summary>走っている（終わっていないかもしれない）時間が過ぎたときの処理。</summary>
    private readonly HashSet<Task> _running = [];

    private Func<string, Exception, Task>? _onFailure;

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間（既定5分）。</summary>
    public TimeSpan After { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>時間が過ぎたときの処理で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す）。</summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachFailures(Func<string, Exception, Task> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        _onFailure = onFailure;
    }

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
        var timer = timeProvider.CreateTimer(_ => Track(RunAsync(ticket, onElapsed)), null, After, Timeout.InfiniteTimeSpan);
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

    /// <summary>今走っている、時間が過ぎたときの処理が、すべて終わるまで待つ（テストや、時刻を手で進めるシミュレーションのため）。</summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_sync)
            {
                _running.RemoveWhere(task => task.IsCompleted);
                pending = [.. _running];
            }

            if (pending.Length == 0)
            {
                return;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        foreach (var (timer, _) in _timers.Values)
        {
            timer.Dispose();
        }

        _timers.Clear();
    }

    private void Track(Task task)
    {
        lock (_sync)
        {
            _running.RemoveWhere(running => running.IsCompleted);
            if (!task.IsCompleted)
            {
                _running.Add(task);
            }
        }
    }

    /// <summary>
    /// 時間が過ぎたときの処理を行う。例外が起きたら、つないだ口へ渡す（状態は戻さない。処理の中で変えたところまでのまま。やり直さない）。
    /// 口をつないでいなければ、例外をそのまま残す。
    /// </summary>
    private async Task RunAsync(TransferOverdueTicket ticket, Func<TransferOverdueTicket, Task> onElapsed)
    {
        try
        {
            await onElapsed(ticket).ConfigureAwait(false);
        }
        catch (Exception exception) when (_onFailure is not null)
        {
            await _onFailure($"受け渡しが終わらないかの確かめ（transport:{ticket.Transport}）", exception).ConfigureAwait(false);
        }
    }
}
