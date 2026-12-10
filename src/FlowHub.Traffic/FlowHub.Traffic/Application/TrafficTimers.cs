namespace FlowHub.Traffic.Application;

/// <summary>タイマーの処理を終えたあとに、することの種類。</summary>
internal enum TimerFollowUp
{
    /// <summary>何もしない（確かめたら、もうすることがなかった）。後始末も、組み立てがつないだ後始末も呼ばない。</summary>
    Nothing,

    /// <summary>後始末をする。区間は渡さない（状態を確かめ直しただけのとき）。</summary>
    Complete,

    /// <summary>後始末をして、区間を渡せる AGV に渡す（計画を立て直したとき）。</summary>
    CompleteAndDispatch,
}

/// <summary>
/// 交通整理のタイマー（緊急停止が長引いた、充電ピンに止まって決まった時間がたった、待ちの輪が続いた）の包み。
/// どのタイマーの処理も、交通整理の窓口がロックを取り、処理の前の様子を覚えてから処理し、後始末（<c>CompleteChangeAsync</c>）を通す。
/// </summary>
/// <remarks>
/// タイマーの処理は、だれも待たずに走る（投げっぱなし）。処理で起きた例外は、組み立てがつないだ口（<see cref="AttachFailures"/>）へ、
/// どの処理かを添えて渡す（ログと画面で知らせるのは組み立て。自動ではやり直さない。docs/domain.md「イベントを受けた処理が失敗したとき」と同じ扱い）。
/// 口をつないでいなければ、例外はタイマーの処理のタスクに残す（<see cref="WhenIdleAsync"/> で待つと、例外になる）。
/// </remarks>
/// <param name="runLocked">ロックを取って処理を行い、後始末を通す（交通整理の窓口が渡す）。</param>
internal sealed class TrafficTimers(TimeProvider timeProvider, Func<Func<TimerFollowUp>, Task> runLocked)
{
    private readonly Lock _sync = new();

    /// <summary>走っている（終わっていないかもしれない）タイマーの処理。</summary>
    private readonly HashSet<Task> _running = [];

    private Func<string, Exception, Task>? _onFailure;

    /// <summary>タイマーの処理で起きた例外を渡す口をつなぐ（組み立てが、ログと画面で知らせる処理を渡す）。</summary>
    /// <param name="onFailure">どの処理か（人が読む名前）と、起きた例外を受け取る。</param>
    public void AttachFailures(Func<string, Exception, Task> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onFailure);
        _onFailure = onFailure;
    }

    /// <summary>決まった時間のあとに1回だけ、ロックの中で <paramref name="work"/> を行うタイマーをかける。</summary>
    /// <param name="name">どの処理か（失敗を知らせるときに添える、人が読む名前）。</param>
    /// <param name="work">ロックの中で行う処理。状態を変えて、あとにすることを返すだけにする（外部と通信しない）。</param>
    public ITimer Start(string name, TimeSpan dueTime, Func<TimerFollowUp> work)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(work);
        return timeProvider.CreateTimer(_ => Track(RunAsync(name, work)), null, dueTime, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 今走っているタイマーの処理が、すべて終わるまで待つ（テストや、時刻を手で進めるシミュレーションのため）。
    /// 待っている間に、処理がかけ直したタイマーの処理が始まっていれば、それも待つ。
    /// </summary>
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
    /// タイマーの処理を行う。例外が起きたら、つないだ口へ渡す（状態は戻さない。処理の中で変えたところまでのまま。やり直さない）。
    /// 口をつないでいなければ、例外をそのまま残す。
    /// </summary>
    private async Task RunAsync(string name, Func<TimerFollowUp> work)
    {
        try
        {
            await runLocked(work).ConfigureAwait(false);
        }
        catch (Exception exception) when (_onFailure is not null)
        {
            await _onFailure(name, exception).ConfigureAwait(false);
        }
    }
}
