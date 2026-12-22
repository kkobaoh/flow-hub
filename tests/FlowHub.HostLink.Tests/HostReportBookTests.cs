using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 報告の帳面（docs/domain/host-link.md「上位への報告」）。報告は DB にため、順番どおりに、届くまで送り直す。届いたら帳面から消す。
/// 上限を超えたら古いものから捨てて知らせる。上位へ送るのは、ロックの外。
/// </summary>
public class HostReportBookTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Check = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Fixture(HostReportBook Book, MemoryReportRepository Repository, RecordingSink Sink, RecordingPublisher Events, FakeTimeProvider Time) : IDisposable
    {
        public void Dispose() => Book.Dispose();
    }

    /// <param name="settle">起動してすぐ送る報告か確かめを、送り終えるまで待つか。</param>
    private static async Task<Fixture> SetupAsync(int capacity = 100, MemoryReportRepository? repository = null, RecordingSink? sink = null, FakeTimeProvider? time = null, bool settle = true)
    {
        time ??= new FakeTimeProvider(Start);
        repository ??= new MemoryReportRepository();
        sink ??= new RecordingSink();
        var events = new RecordingPublisher();
        var book = new HostReportBook(repository, sink, events, time, new HostReportSettings(capacity, Retry, SendTimeout, Check));
        await book.LoadAsync(Token);
        if (settle)
        {
            await book.WhenIdleAsync();
        }

        return new Fixture(book, repository, sink, events, time);
    }

    private static HostOperationReport Started => new(HostOperationState.Started);

    private static HostOperationReport Stopped => new(HostOperationState.Stopped);

    [Fact]
    public async Task 報告は連番と時刻を付けて順番どおりに送り届いたら帳面から消す()
    {
        using var f = await SetupAsync();

        await f.Book.AppendAsync([Started, Stopped], Token);
        f.Time.Advance(TimeSpan.FromSeconds(5));
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();

        Assert.Equal(
            [new HostReport(1, Start, Started), new HostReport(2, Start, Stopped), new HostReport(3, Start.AddSeconds(5), Started)],
            f.Sink.Received);
        Assert.Empty(f.Book.Pending);
        Assert.Empty(f.Repository.Saved.Pending);
        Assert.Equal(3, f.Repository.Saved.LastSequence); // 連番は、届いても戻さない
        Assert.Empty(f.Events.Published);
    }

    [Fact]
    public async Task 届かなければためておき決めた間隔で同じ連番から順に送り直す()
    {
        using var f = await SetupAsync();
        f.Sink.Fail = true;

        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();
        await f.Book.AppendAsync([Stopped], Token); // 送り直しを待っているあいだに足した報告は、順番を追い越さない
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L], f.Sink.Attempts);
        Assert.Equal([1L, 2L], f.Book.Pending.Select(r => r.Sequence));
        Assert.Equal([1L, 2L], f.Repository.Saved.Pending.Select(r => r.Sequence)); // 再起動しても失わない

        f.Time.Advance(Retry - TimeSpan.FromSeconds(1));
        await f.Book.WhenIdleAsync();
        Assert.Equal([1L], f.Sink.Attempts); // 間隔が来るまでは、送り直さない

        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.Book.WhenIdleAsync();
        Assert.Equal([1L, 1L], f.Sink.Attempts); // まだ届かない

        f.Sink.Fail = false;
        f.Time.Advance(Retry);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L, 1L, 1L, 2L], f.Sink.Attempts);
        Assert.Equal([1L, 2L], f.Sink.Received.Select(r => r.Sequence));
        Assert.Empty(f.Book.Pending);
    }

    [Fact]
    public async Task 送れなくなったときと送れるようになったときに一回ずつ知らせる()
    {
        using var f = await SetupAsync();
        f.Sink.Fail = true;
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();
        f.Time.Advance(Retry);
        await f.Book.WhenIdleAsync();

        var lost = Assert.Single(f.Events.Published.OfType<HostConnectionChanged>());
        Assert.False(lost.Connected);
        Assert.Contains("上位に届きません。", lost.Detail, StringComparison.Ordinal);
        Assert.Equal(HostReach.Unreachable, f.Book.Reach);

        f.Sink.Fail = false;
        f.Time.Advance(Retry);
        await f.Book.WhenIdleAsync();
        await f.Book.AppendAsync([Stopped], Token);
        await f.Book.WhenIdleAsync();

        Assert.Equal([false, true], f.Events.Published.OfType<HostConnectionChanged>().Select(e => e.Connected));
        Assert.Equal(HostReach.Reachable, f.Book.Reach);
    }

    [Fact]
    public async Task 上位が返事をしなければ待つ時間で切って送り直しを待つ()
    {
        using var f = await SetupAsync();
        f.Sink.Silent = true;
        await f.Book.AppendAsync([Started], Token);

        // 送っているあいだも、報告は足せる（ロックを持ったまま送らない）
        await f.Book.AppendAsync([Stopped], Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal([1L, 2L], f.Book.Pending.Select(r => r.Sequence));
        while (f.Sink.Attempts.Count == 0)
        {
            await Task.Delay(10, Token); // 送りはじめる（待つ時間のタイマーを掛ける）のを待つ
        }

        f.Time.Advance(SendTimeout);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L], f.Sink.Attempts);
        Assert.Equal(HostReach.Unreachable, f.Book.Reach);
        Assert.Equal([1L, 2L], f.Book.Pending.Select(r => r.Sequence));
    }

    [Fact]
    public async Task ためる上限を超えたら古いものから捨てて知らせる()
    {
        using var f = await SetupAsync(capacity: 3);
        f.Sink.Fail = true;
        await f.Book.AppendAsync([Started, Stopped, Started], Token);
        await f.Book.WhenIdleAsync();
        Assert.Empty(f.Events.Published.OfType<HostReportsDropped>());

        await f.Book.AppendAsync([Stopped, Started], Token);
        await f.Book.WhenIdleAsync();

        var dropped = Assert.Single(f.Events.Published.OfType<HostReportsDropped>());
        Assert.Equal((2, 1L, 2L), (dropped.Count, dropped.FirstSequence, dropped.LastSequence));
        Assert.Equal([3L, 4L, 5L], f.Book.Pending.Select(r => r.Sequence));
        Assert.Equal([3L, 4L, 5L], f.Repository.Saved.Pending.Select(r => r.Sequence));

        f.Sink.Fail = false;
        f.Time.Advance(Retry);
        await f.Book.WhenIdleAsync();
        Assert.Equal([3L, 4L, 5L], f.Sink.Received.Select(r => r.Sequence)); // 捨てた報告は送らない
    }

    [Fact]
    public async Task 再起動しても残っている報告を送り連番は続きから付ける()
    {
        var first = await SetupAsync();
        first.Sink.Fail = true;
        await first.Book.AppendAsync([Started, Stopped], Token);
        await first.Book.WhenIdleAsync();
        first.Dispose();
        first.Sink.Fail = false;

        using var f = await SetupAsync(repository: first.Repository, sink: first.Sink, time: first.Time);
        await f.Book.WhenIdleAsync();
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L, 2L, 3L], f.Sink.Received.Select(r => r.Sequence));
        Assert.Equal(Start, f.Sink.Received[0].At); // 時刻は、報告を作ったときのまま
    }

    [Fact]
    public async Task 届いたのに帳面から消せなければ同じ連番で送り直す()
    {
        using var f = await SetupAsync();
        f.Repository.FailDeletes = true;
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();
        Assert.Equal([1L], f.Book.Pending.Select(r => r.Sequence));

        f.Repository.FailDeletes = false;
        f.Time.Advance(Retry);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L, 1L], f.Sink.Received.Select(r => r.Sequence)); // 上位は、連番で重なりを捨てる
        Assert.Empty(f.Book.Pending);
    }

    [Fact]
    public async Task 送り終えたあとに後始末を呼ぶ()
    {
        using var f = await SetupAsync();
        var after = 0;
        f.Book.AttachAfterBackgroundWork(_ =>
        {
            Interlocked.Increment(ref after);
            return Task.CompletedTask;
        });

        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();

        Assert.Equal(1, after);
    }

    [Fact]
    public async Task 送る報告がないあいだは決まった間隔で中身のない確かめを送る()
    {
        using var f = await SetupAsync();
        Assert.Equal(1, f.Sink.Checks); // 起動してすぐの1回

        f.Time.Advance(Check - TimeSpan.FromSeconds(1));
        await f.Book.WhenIdleAsync();
        Assert.Equal(1, f.Sink.Checks); // 間隔が来るまでは、送らない

        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.Book.WhenIdleAsync();
        Assert.Equal(2, f.Sink.Checks);

        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();
        Assert.Equal(3, f.Sink.Checks);
        Assert.Empty(f.Sink.Attempts);
        Assert.Equal(0, f.Repository.Saved.LastSequence); // 確かめは、報告の帳面の連番を使わない
        Assert.Empty(f.Events.Published); // つながっているあいだは、何も知らせない
    }

    [Fact]
    public async Task 確かめが届かなければ切れていると知らせ届いたら戻ったと知らせる()
    {
        using var f = await SetupAsync();
        f.Sink.Fail = true;

        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();
        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();

        var lost = Assert.Single(f.Events.Published.OfType<HostConnectionChanged>());
        Assert.False(lost.Connected);
        Assert.Equal(HostReach.Unreachable, f.Book.Reach);
        Assert.Equal(3, f.Sink.Checks); // 届かなくても、同じ間隔で確かめ続ける（起動してすぐの1回と、間隔ごとの2回）

        f.Sink.Fail = false;
        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();

        Assert.Equal([false, true], f.Events.Published.OfType<HostConnectionChanged>().Select(e => e.Connected));
        Assert.Equal(HostReach.Reachable, f.Book.Reach);
    }

    [Fact]
    public async Task 報告を送ったら確かめの間隔はそこから数え直す()
    {
        using var f = await SetupAsync();
        f.Time.Advance(TimeSpan.FromSeconds(20));

        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();
        f.Time.Advance(TimeSpan.FromSeconds(20));
        await f.Book.WhenIdleAsync();
        Assert.Equal(1, f.Sink.Checks); // 起動してすぐの1回だけ。報告が届いたので、つながっているとわかっている

        f.Time.Advance(TimeSpan.FromSeconds(10));
        await f.Book.WhenIdleAsync();
        Assert.Equal(2, f.Sink.Checks);
    }

    [Fact]
    public async Task 確かめが届かないあいだに足した報告は確かめの間隔を待たずに送る()
    {
        using var f = await SetupAsync();
        f.Sink.Fail = true;
        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();
        Assert.Equal(HostReach.Unreachable, f.Book.Reach);

        f.Sink.Fail = false;
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L], f.Sink.Received.Select(r => r.Sequence));
        Assert.Equal(HostReach.Reachable, f.Book.Reach);
    }

    [Fact]
    public async Task 報告が届かず送り直しを待つあいだは確かめを送らない()
    {
        using var f = await SetupAsync();
        f.Sink.Fail = true;
        await f.Book.AppendAsync([Started], Token);
        await f.Book.WhenIdleAsync();

        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();

        Assert.Equal(1, f.Sink.Checks); // 起動してすぐの1回だけ。届いたかは、報告の送り直しでわかる
    }

    // ---- 起動してすぐ ----

    [Fact]
    public async Task 起動したら間隔を待たずにすぐ確かめを送り届けばつながっているにする()
    {
        using var f = await SetupAsync(settle: false);
        await f.Book.WhenIdleAsync();

        Assert.Equal(1, f.Sink.Checks);
        Assert.Equal(HostReach.Reachable, f.Book.Reach);
        Assert.Empty(f.Events.Published); // 戻ったのではないので、知らせない
    }

    [Fact]
    public async Task 起動したときに上位が止まっていれば間隔を待たずに切れているにして知らせる()
    {
        using var f = await SetupAsync(sink: new RecordingSink { Fail = true }, settle: false);
        await f.Book.WhenIdleAsync();

        Assert.Equal(HostReach.Unreachable, f.Book.Reach);
        var lost = Assert.Single(f.Events.Published.OfType<HostConnectionChanged>());
        Assert.False(lost.Connected);

        // そのあとは、決まった間隔で確かめ続ける
        f.Time.Advance(Check);
        await f.Book.WhenIdleAsync();
        Assert.Equal(2, f.Sink.Checks);
    }

    [Fact]
    public async Task 起動して最初の結果が出るまではまだわからないにする()
    {
        using var f = await SetupAsync(sink: new RecordingSink { Silent = true }, settle: false);
        for (var i = 0; f.Sink.Checks == 0 && i < 500; i++)
        {
            await Task.Delay(10, Token); // 確かめを送りはじめる（待つ時間のタイマーを掛ける）のを待つ（5秒まで）
        }

        Assert.Equal(1, f.Sink.Checks);
        Assert.Equal(HostReach.Unconfirmed, f.Book.Reach);
        Assert.Empty(f.Events.Published);

        f.Time.Advance(SendTimeout);
        await f.Book.WhenIdleAsync();
        Assert.Equal(HostReach.Unreachable, f.Book.Reach);
    }

    [Fact]
    public async Task 起動したときにたまっている報告があれば確かめの代わりに報告を送る()
    {
        var first = await SetupAsync();
        first.Sink.Fail = true;
        await first.Book.AppendAsync([Started], Token);
        await first.Book.WhenIdleAsync();
        first.Dispose();
        first.Sink.Fail = false;
        var checksBefore = first.Sink.Checks;

        using var f = await SetupAsync(repository: first.Repository, sink: first.Sink, time: first.Time, settle: false);
        await f.Book.WhenIdleAsync();

        Assert.Equal([1L], f.Sink.Received.Select(r => r.Sequence));
        Assert.Equal(checksBefore, f.Sink.Checks); // 報告が届いたので、確かめは送らない
        Assert.Equal(HostReach.Reachable, f.Book.Reach);
        Assert.Empty(f.Events.Published); // 起動してから初めて届いた：戻ったのではないので、知らせない
    }

    [Fact]
    public void 帳面の決めごとは作るときに確かめる()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostReportSettings(1, Retry, SendTimeout, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(30), HostReportSettings.Default.CheckInterval);
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostReportSettings(0, Retry, SendTimeout));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostReportSettings(1, TimeSpan.Zero, SendTimeout));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostReportSettings(1, Retry, TimeSpan.Zero));
        Assert.Equal((10_000, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)), (HostReportSettings.Default.Capacity, HostReportSettings.Default.RetryInterval, HostReportSettings.Default.SendTimeout));
    }
}
