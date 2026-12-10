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
/// <param name="runLocked">ロックを取って処理を行い、後始末を通す（交通整理の窓口が渡す）。</param>
internal sealed class TrafficTimers(TimeProvider timeProvider, Func<Func<TimerFollowUp>, Task> runLocked)
{
    /// <summary>決まった時間のあとに1回だけ、ロックの中で <paramref name="work"/> を行うタイマーをかける。</summary>
    /// <param name="work">ロックの中で行う処理。状態を変えて、あとにすることを返すだけにする（外部と通信しない）。</param>
    public ITimer Start(TimeSpan dueTime, Func<TimerFollowUp> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return timeProvider.CreateTimer(_ => _ = runLocked(work), null, dueTime, Timeout.InfiniteTimeSpan);
    }
}
