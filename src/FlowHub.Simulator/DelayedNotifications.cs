namespace FlowHub.Simulator;

/// <summary>
/// 仮の相手（装置、ステーション、上位システム、ローダー）が、待ち時間のあとに知らせる仕組み。頼んだ側は待たせない。
/// 時刻を手で進めるとき（テスト、早送りのシミュレーション）は、進めたあとで <see cref="WhenIdleAsync"/> を待つ。
/// </summary>
/// <param name="onFailure">知らせに失敗したときに呼ぶ（何の知らせかと、その例外）。失敗しても、ほかの知らせは続ける。</param>
public sealed class DelayedNotifications(TimeProvider timeProvider, Action<string, Exception> onFailure) : IDisposable
{
    private readonly Lock _lock = new();

    /// <summary>終わっていない知らせと、知らせる時刻。</summary>
    private readonly Dictionary<Task, DateTimeOffset> _running = [];
    private readonly CancellationTokenSource _closing = new();
    private bool _closed;

    /// <summary>待ち時間のあとに知らせる。閉じていたら、何もしない。</summary>
    /// <param name="subject">何の知らせか（失敗したときに伝える）。</param>
    public void After(TimeSpan delay, string subject, Func<CancellationToken, Task> notify)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(notify);
        CancellationToken closing;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            closing = _closing.Token;
        }

        var due = timeProvider.GetUtcNow() + delay;
        var running = RunAsync(delay, subject, notify, closing);
        lock (_lock)
        {
            ForgetFinished();
            if (!running.IsCompleted)
            {
                _running[running] = due;
            }
        }
    }

    /// <summary>知らせる時刻が来た知らせが、すべて終わるまで待つ。まだ時刻が来ていない知らせは待たない。</summary>
    public async Task WhenIdleAsync()
    {
        // 知らせの中で次の知らせを足すことがあるので、時刻が来た知らせがなくなるまで繰り返す
        while (true)
        {
            Task[] due;
            lock (_lock)
            {
                ForgetFinished();
                var now = timeProvider.GetUtcNow();
                due = [.. _running.Where(r => r.Value <= now).Select(r => r.Key)];
            }

            if (due.Length == 0)
            {
                return;
            }

            await Task.WhenAll(due).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>待っている知らせを、出さずにやめる（知らせる先も閉じるため）。もう知らせ始めているものは止めない。</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
        }

        _closing.Cancel();
        _closing.Dispose();
    }

    private void ForgetFinished()
    {
        foreach (var finished in _running.Keys.Where(task => task.IsCompleted).ToArray())
        {
            _running.Remove(finished);
        }
    }

    private async Task RunAsync(TimeSpan delay, string subject, Func<CancellationToken, Task> notify, CancellationToken closing)
    {
        // 知らせの失敗で止まらないよう、例外を投げない待ち方で待ち、失敗は伝えて続ける
        var notifying = NotifyAfterAsync(delay, notify, closing);
        await notifying.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (notifying.Exception is { } failure)
        {
            onFailure(subject, failure.InnerException ?? failure);
        }
    }

    private async Task NotifyAfterAsync(TimeSpan delay, Func<CancellationToken, Task> notify, CancellationToken closing)
    {
        await Task.Delay(delay, timeProvider, closing).ConfigureAwait(false);
        await notify(CancellationToken.None).ConfigureAwait(false);
    }
}
