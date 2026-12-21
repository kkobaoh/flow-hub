using FlowHub.Map.Application;

namespace FlowHub.Map.Tests;

/// <summary>
/// 1つの処理役が、頼まれた仕事を1件ずつ順に行う仕組み（ロックを使わずに、状態の書き換えを1つずつにする）のテスト。
/// </summary>
public class MailboxTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 頼まれた順に1件ずつ行い結果を返す()
    {
        var mailbox = new Mailbox();
        var order = new List<int>();
        var running = 0;
        var overlapped = false;

        var tasks = Enumerable.Range(0, 50).Select(i => mailbox.PostAsync(() =>
        {
            overlapped |= Interlocked.Increment(ref running) > 1;
            order.Add(i);
            Thread.Sleep(1);
            Interlocked.Decrement(ref running);
            return i * 10;
        }, Token)).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.False(overlapped);
        Assert.Equal(Enumerable.Range(0, 50), order);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * 10), results);
    }

    [Fact]
    public async Task 仕事が失敗したら例外を頼んだ側へ返し次の仕事は続けて行う()
    {
        var mailbox = new Mailbox();

        var failing = mailbox.PostAsync<int>(() => throw new InvalidOperationException("残せない"), Token);
        var next = mailbox.PostAsync(() => 1, Token);

        Assert.Equal("残せない", (await Assert.ThrowsAsync<InvalidOperationException>(() => failing)).Message);
        Assert.Equal(1, await next);
    }

    [Fact]
    public async Task 始める前に取り消された仕事は行わない()
    {
        var mailbox = new Mailbox();
        using var gate = new ManualResetEventSlim();
        using var canceled = new CancellationTokenSource();
        var ran = false;

        var blocking = mailbox.PostAsync(() => gate.Wait(TimeSpan.FromSeconds(5)), Token);
        var skipped = mailbox.PostAsync(() => ran = true, canceled.Token);
        await canceled.CancelAsync();
        gate.Set();

        await blocking;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => skipped);
        await mailbox.PostAsync(() => 0, Token); // 後ろの仕事が済むまで待ってから確かめる
        Assert.False(ran);
    }
}
