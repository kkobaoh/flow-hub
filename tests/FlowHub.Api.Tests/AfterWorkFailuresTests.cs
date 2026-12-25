using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Notifications.Contracts;
using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks;
using FlowHub.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>後始末の失敗を、ログと画面で知らせるテスト（plan.md PR-18）。</summary>
public class AfterWorkFailuresTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task 後始末が失敗したらエラーをログに残し画面で知らせて例外は外へ出さない()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        await AfterWorkFailures.RunAsync(_ => throw new AggregateException(new InvalidOperationException("届けられない")), notices, factory.CreateLogger("test"), CancellationToken.None);

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("操作のあとの処理に失敗しました", notice.Title.Japanese);
        Assert.Equal(NoticeAudience.Administrators, notice.Audience); // 物を決められないシステムの故障は、管理者へ（2026-12-16）
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task イベントを受けた処理が失敗したらどの流れのどの処理かを1つずつ画面で知らせる()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var failure = new EventDeliveryException(
        [
            new EventHandlingFailure("TransportCompleted", "ConsumablesTransportSubscriber", "transport:3", new InvalidOperationException("保存できない")),
            new EventHandlingFailure("StockChanged", "ToolPlanningSubscriber", "configuration:device:DR0001", new InvalidOperationException("保存できない")),
        ]);

        await AfterWorkFailures.RunAsync(_ => throw failure, notices, factory.CreateLogger("test"), CancellationToken.None);

        Assert.Equal(2, notices.Recent.Count);
        Assert.All(notices.Recent, n => Assert.Equal("知らせを受けた処理に失敗しました", n.Title.Japanese));
        Assert.All(notices.Recent, n => Assert.Equal(NoticeAudience.Administrators, n.Audience));
        Assert.Contains(notices.Recent, n => n.Detail.Japanese.Contains("transport:3", StringComparison.Ordinal) && n.Detail.Japanese.Contains("ConsumablesTransportSubscriber", StringComparison.Ordinal));
        Assert.Contains(notices.Recent, n => n.Detail.Japanese.Contains("自動ではやり直しません", StringComparison.Ordinal));
        Assert.Equal(2, logs.Entries.Count(e => e.Level == LogLevel.Error));
    }

    [Fact]
    public async Task 受け付けたあとの割り当てが失敗したらどの搬送かをログに残し管理者へ知らせる()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        await AfterWorkFailures.ReportAssignmentFailureAsync("搬送 transport:7 を受け付けたあとの AGV の割り当て", new InvalidOperationException("知らせられない"), notices, factory.CreateLogger("test"));

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("搬送の割り当てに失敗しました", notice.Title.Japanese);
        Assert.Equal(NoticeAudience.Administrators, notice.Audience);
        Assert.Contains("transport:7", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Single(logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("transport:7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task タイマーの処理が失敗したらどの処理かをログに残し画面で知らせる()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        await AfterWorkFailures.ReportTimerFailureAsync("受け渡しが終わらないかの確かめ（transport:3）", new InvalidOperationException("公開できない"), notices, factory.CreateLogger("test"));

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("タイマーの処理に失敗しました", notice.Title.Japanese);
        Assert.Equal(NoticeAudience.Administrators, notice.Audience);
        Assert.Contains("受け渡しが終わらないかの確かめ（transport:3）", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("自動ではやり直しません", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Single(logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("transport:3", StringComparison.Ordinal));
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
