namespace FlowHub.LayoutSimulator;

/// <summary>
/// 仮の時刻。自分では進まず、<see cref="AdvanceTo"/> で進めたぶんだけ進む（早送りで流すため）。
/// タイマーは、期限の順に（同じ期限なら、期限を決めた順に）、その期限の時刻にして、進めた側のスレッドで呼ぶ。
/// </summary>
internal sealed class VirtualClock(DateTimeOffset start) : TimeProvider
{
    private readonly Lock _lock = new();
    private readonly List<VirtualTimer> _timers = [];
    private DateTimeOffset _now = start;
    private long _order;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
        {
            return _now;
        }
    }

    // 経過時間（GetElapsedTime）も、仮の時刻で測る
    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>次にタイマーを呼ぶ時刻（待っているタイマーがなければ null）。</summary>
    public DateTimeOffset? NextDue
    {
        get
        {
            lock (_lock)
            {
                return Earliest()?.Due;
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new VirtualTimer(this, callback, state);
        lock (_lock)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>時刻を進め、その時刻までに期限が来るタイマーを順に呼ぶ（呼んだ中で作られたタイマーも）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">今より前の時刻のとき。</exception>
    public void AdvanceTo(DateTimeOffset target)
    {
        while (true)
        {
            VirtualTimer timer;
            lock (_lock)
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(target, _now);
                if (Earliest() is not { } next || next.Due > target)
                {
                    _now = target;
                    return;
                }

                timer = next;
                if (timer.Due is { } due && due > _now)
                {
                    _now = due;
                }

                timer.Due = timer.Period is { } period ? _now + period : null;
                timer.Order = _order++;
            }

            timer.Fire(); // ロックの外で呼ぶ（中で時刻を読んだり、タイマーを作ったりするため）
        }
    }

    /// <summary>期限がいちばん早いタイマー（同じなら、期限を先に決めたもの）。ロックの中で呼ぶ。</summary>
    private VirtualTimer? Earliest() =>
        _timers.Where(t => t.Due is not null).OrderBy(t => t.Due).ThenBy(t => t.Order).FirstOrDefault();

    private sealed class VirtualTimer(VirtualClock clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset? Due { get; set; }

        public TimeSpan? Period { get; private set; }

        public long Order { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._lock)
            {
                if (!clock._timers.Contains(this))
                {
                    return false; // 捨てたあと
                }

                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                Period = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero ? null : period;
                Order = clock._order++;
                return true;
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock._lock)
            {
                clock._timers.Remove(this);
                Due = null;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
