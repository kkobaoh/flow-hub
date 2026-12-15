namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の管理のタイマー（プレートの応答待ち、補充の待ち、出す ID の判断し直し）の、時間が過ぎたときの処理を走らせる包み。
/// </summary>
/// <remarks>
/// 交通整理と配車のタイマーと同じ扱いにする。処理は、だれも待たずに走る（投げっぱなし）。処理が何かをしたら、組み立てがつないだ後始末
/// （<see cref="AttachAfterBackgroundWork"/>。イベントを届ける）を呼ぶ。処理で起きた例外は、組み立てがつないだ口（<see cref="AttachFailures"/>）へ、
/// どの処理かを添えて渡し、そのあとで後始末を呼ぶ（それまでに公開したイベントを届けるため。ログと画面で知らせるのは組み立て。自動ではやり直さない。
/// docs/domain/system.md「イベントを受けた処理が失敗したとき」と同じ扱い）。状態は、処理の中で変えたところまでのまま。
/// 口をつないでいなければ、例外はタイマーの処理のタスクに残す（<see cref="WhenIdleAsync"/> で待つと、例外になる）。
/// 走っている処理の覚えだけは、タイマーのスレッドからも触るので、自前のロックで守る。
/// </remarks>
internal sealed class ConsumablesTimers(TimeProvider timeProvider)
{
    private readonly Lock _sync = new();

    /// <summary>走っている（終わっていないかもしれない）時間が過ぎたときの処理。</summary>
    private readonly HashSet<Task> _running = [];

    private Func<string, Exception, Task>? _onFailure;
    private Func<CancellationToken, Task>? _afterWork;

    /// <summary>時間が過ぎたときの処理で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す）。</summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachFailures(Func<string, Exception, Task> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        _onFailure = onFailure;
    }

    /// <summary>時間が過ぎたときの処理のあとに呼ぶ後始末をつなぐ（組み立てが、イベントを届ける処理を渡す）。</summary>
    public void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterWork)
    {
        ArgumentNullException.ThrowIfNull(afterWork);
        _afterWork = afterWork;
    }

    /// <summary>
    /// 1回きりのタイマーをかける。
    /// </summary>
    /// <param name="work">どの処理か（人が読む名前。失敗を知らせるときに使う）。</param>
    /// <param name="due">時間が過ぎるまで（負なら、すぐ）。</param>
    /// <param name="onElapsed">時間が過ぎたときの処理（タイマーのスレッドから、待たずに呼ぶ）。何かをしたら true（後始末を呼ぶ）。</param>
    public ITimer Start(string work, TimeSpan due, Func<Task<bool>> onElapsed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(work);
        ArgumentNullException.ThrowIfNull(onElapsed);
        return timeProvider.CreateTimer(_ => Track(RunAsync(work, onElapsed)), null, due < TimeSpan.Zero ? TimeSpan.Zero : due, Timeout.InfiniteTimeSpan);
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
    /// 時間が過ぎたときの処理を行う。何かをしたら、後始末を呼ぶ。例外が起きたら、つないだ口へ渡してから後始末を呼ぶ
    /// （状態は戻さない。処理の中で変えたところまでのまま。やり直さない）。口をつないでいなければ、例外をそのまま残す。
    /// </summary>
    private async Task RunAsync(string work, Func<Task<bool>> onElapsed)
    {
        bool changed;
        try
        {
            changed = await onElapsed().ConfigureAwait(false);
        }
        catch (Exception exception) when (_onFailure is not null)
        {
            await _onFailure(work, exception).ConfigureAwait(false);
            changed = true; // 失敗するまでに公開したイベントを届ける
        }

        if (changed && _afterWork is { } afterWork)
        {
            await afterWork(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
