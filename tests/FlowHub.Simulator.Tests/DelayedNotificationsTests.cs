using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Simulator.Tests;

/// <summary>仮の相手が、待ち時間のあとに知らせる仕組みのテスト。</summary>
public class DelayedNotificationsTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> _done = [];
    private readonly List<(string Subject, Exception Failure)> _failures = [];

    private DelayedNotifications Create() => new(_clock, (subject, failure) => _failures.Add((subject, failure)));

    private Func<CancellationToken, Task> Note(string what) => _ =>
    {
        _done.Add(what);
        return Task.CompletedTask;
    };

    [Fact]
    public async Task 待ち時間が過ぎたものだけを知らせ終えるまで待ちまだのものは待たない()
    {
        using var notifications = Create();
        notifications.After(Delay, "早い", Note("早い"));
        notifications.After(Delay * 2, "遅い", Note("遅い"));

        await notifications.WhenIdleAsync();
        Assert.Empty(_done);

        _clock.Advance(Delay);
        await notifications.WhenIdleAsync();
        Assert.Equal(["早い"], _done);
    }

    [Fact]
    public async Task 知らせの中で足した知らせも時刻が来ていれば待つ()
    {
        using var notifications = Create();
        notifications.After(Delay, "1つめ", async _ =>
        {
            await Task.Yield();
            notifications.After(TimeSpan.Zero, "2つめ", Note("2つめ"));
        });

        _clock.Advance(Delay);
        await notifications.WhenIdleAsync();

        Assert.Equal(["2つめ"], _done);
    }

    [Fact]
    public async Task 知らせに失敗したら何の知らせかを添えて伝えほかの知らせは続ける()
    {
        using var notifications = Create();
        var failure = new InvalidOperationException("届かない");
        notifications.After(Delay, "失敗", _ => throw failure);
        notifications.After(Delay, "成功", Note("成功"));

        _clock.Advance(Delay);
        await notifications.WhenIdleAsync();

        Assert.Equal([("失敗", failure)], _failures);
        Assert.Equal(["成功"], _done);
    }

    [Fact]
    public async Task 閉じたら待っていた知らせもあとから頼んだ知らせも出さない()
    {
        var notifications = Create();
        notifications.After(Delay, "待っていた", Note("待っていた"));

        notifications.Dispose();
        notifications.After(TimeSpan.Zero, "あとから", Note("あとから"));
        _clock.Advance(Delay);
        await notifications.WhenIdleAsync();

        Assert.Empty(_done);
        Assert.Empty(_failures); // 閉じて止めたのは、失敗ではない
    }
}
