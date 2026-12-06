using FlowHub.Api.Composition;
using FlowHub.Notifications;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>後始末の失敗を、ログと画面で知らせるテスト（plan.md PR-18）。</summary>
public class AfterWorkFailuresTests
{
    private static readonly ManualTimeProvider Time = new(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task 後始末が失敗したらエラーをログに残し画面で知らせて例外は外へ出さない()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        await AfterWorkFailures.RunAsync(_ => throw new AggregateException(new InvalidOperationException("届けられない")), notices, factory.CreateLogger("test"), CancellationToken.None);

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("操作のあとの処理に失敗しました", notice.Title);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task 後始末が成功したら何も知らせない()
    {
        var notices = InMemoryNotices.Create(Time);
        using var factory = LoggerFactory.Create(_ => { });

        await AfterWorkFailures.RunAsync(_ => Task.CompletedTask, notices, factory.CreateLogger("test"), CancellationToken.None);

        Assert.Empty(notices.Recent);
    }

    [Fact]
    public async Task 止めるように頼まれたときは外へ出す()
    {
        var notices = InMemoryNotices.Create(Time);
        using var factory = LoggerFactory.Create(_ => { });
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AfterWorkFailures.RunAsync(ct => Task.FromCanceled(ct), notices, factory.CreateLogger("test"), stop.Token));
        Assert.Empty(notices.Recent);
    }
}
