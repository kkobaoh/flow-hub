namespace FlowHub.LayoutSimulator.Tests;

public sealed class VirtualClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 時刻を進めると期限の順にタイマーを呼びそのときの時刻は期限の時刻()
    {
        var clock = new VirtualClock(Start);
        var fired = new List<string>();
        using var late = clock.CreateTimer(_ => fired.Add($"late {clock.GetUtcNow() - Start}"), null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
        using var early = clock.CreateTimer(_ => fired.Add($"early {clock.GetUtcNow() - Start}"), null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);

        Assert.Equal(Start.AddSeconds(10), clock.NextDue);
        clock.AdvanceTo(Start.AddSeconds(60));

        Assert.Equal(["early 00:00:10", "late 00:00:30"], fired);
        Assert.Equal(Start.AddSeconds(60), clock.GetUtcNow());
        Assert.Null(clock.NextDue);
    }

    [Fact]
    public void 同じ期限のタイマーは作った順に呼ぶ()
    {
        var clock = new VirtualClock(Start);
        var fired = new List<int>();
        using var first = clock.CreateTimer(_ => fired.Add(1), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        using var second = clock.CreateTimer(_ => fired.Add(2), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);

        clock.AdvanceTo(Start.AddSeconds(5));

        Assert.Equal([1, 2], fired);
    }

    [Fact]
    public void タイマーの中で作ったタイマーも期限が来ていれば同じ進め方の中で呼ぶ()
    {
        var clock = new VirtualClock(Start);
        var fired = new List<TimeSpan>();
        ITimer? inner = null;
        using var outer = clock.CreateTimer(
            _ => inner = clock.CreateTimer(_ => fired.Add(clock.GetUtcNow() - Start), null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan),
            null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);

        clock.AdvanceTo(Start.AddSeconds(10));

        Assert.Equal([TimeSpan.FromSeconds(5)], fired);
        inner?.Dispose();
    }

    [Fact]
    public void 繰り返すタイマーは間隔ごとに呼び捨てたタイマーは呼ばない()
    {
        var clock = new VirtualClock(Start);
        var count = 0;
        var periodic = clock.CreateTimer(_ => count++, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));

        clock.AdvanceTo(Start.AddSeconds(35));
        Assert.Equal(3, count);

        periodic.Dispose();
        clock.AdvanceTo(Start.AddSeconds(100));
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task 待ちはその時刻まで進めると終わる()
    {
        var clock = new VirtualClock(Start);
        var delay = Task.Delay(TimeSpan.FromMinutes(5), clock, TestContext.Current.CancellationToken);

        clock.AdvanceTo(Start.AddMinutes(4));
        Assert.False(delay.IsCompleted);
        clock.AdvanceTo(Start.AddMinutes(5));
        await delay;
    }

    [Fact]
    public void 時刻は戻せない()
    {
        var clock = new VirtualClock(Start);
        clock.AdvanceTo(Start.AddSeconds(10));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(Start.AddSeconds(5)));
    }
}
