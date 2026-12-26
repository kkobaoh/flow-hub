using FlowHub.Api.Composition;
using FlowHub.Map.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 起動のときに読み直した版のマップが、今の検証の決まりに合わないことを、ログと画面で知らせるテスト（docs/domain/traffic.md「パネルとマップ」）。
/// </summary>
public class OutdatedMapWarningTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 今の決まりに合わないところがあれば警告をログに残し画面で知らせる()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        MapValidationError[] problems = [new(default, "待機パネル B に、つながりが2本あります。", "Standby panel B has two connections."), new(default, "パネル X が、どこにもつながっていません。", "Panel X is not connected.")];

        await OutdatedMapWarning.WarnAsync(version: 3, problems, notices, factory.CreateLogger("test"), Token);

        var notice = Assert.Single(notices.Recent);
        Assert.Equal("公開中のマップが、今の決まりに合いません", notice.Title.Japanese);
        Assert.Equal(
            "マップの版 3 に、今の検証の決まりに合わないところがあります（待機パネル B に、つながりが2本あります。 / パネル X が、どこにもつながっていません。）。運転はスタートできません。マップの編集で直して、公開し直してください。",
            notice.Detail.Japanese);
        Assert.Equal(NoticeAudience.WithPermission("viewMap"), notice.Audience);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task 合わないところがなければ何も知らせない()
    {
        var notices = InMemoryNotices.Create(Time);
        var logs = new RecordingLoggerProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));

        await OutdatedMapWarning.WarnAsync(version: 3, [], notices, factory.CreateLogger("test"), Token);

        Assert.Empty(notices.Recent);
        Assert.Empty(logs.Entries);
    }
}
