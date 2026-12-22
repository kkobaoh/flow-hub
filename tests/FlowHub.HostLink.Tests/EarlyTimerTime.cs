using Microsoft.Extensions.Time.Testing;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// タイマーが、頼んだ時刻よりわずかに早く鳴ることのある時計（本物のタイマーは、ミリ秒より細かい端数を切り捨てるので、早く鳴ることがある）。
/// </summary>
internal sealed class EarlyTimerTime(DateTimeOffset start) : FakeTimeProvider(start)
{
    /// <summary>これから掛けるタイマーを、どれだけ早く鳴らすか（初めは 0：頼んだ時刻ちょうど）。</summary>
    public TimeSpan EarlyBy { get; set; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime > EarlyBy ? dueTime - EarlyBy : dueTime, period);
}
