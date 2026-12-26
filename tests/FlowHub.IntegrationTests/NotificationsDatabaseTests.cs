using FlowHub.Api.Database;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Notifications.Infrastructure;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 画面で知らせるメッセージの DB を、ローカルの PostgreSQL で確かめる（マイグレーションを当て、残して読み直す）。
/// </summary>
public class NotificationsDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>決まった時刻（PostgreSQL の日時の列は UTC しか受け付けないので、UTC 以外の時刻で確かめる）。</summary>
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 18, 0, 0, TimeSpan.FromHours(9));

    private static Task<INoticeBoard> OpenAsync(DatabaseOptions options, int capacity) =>
        NotificationsDatabase.OpenAsync(
            builder => Databases.Configure(builder, options, NotificationsDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, options, cancellationToken),
            new FakeTimeProvider(Now),
            capacity,
            FlowHub.Identity.Contracts.PermissionName.All.ToHashSet(),
            Token);

    [Fact]
    public async Task マイグレーションを当ててメッセージを残し決まった件数だけ読み直せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, NotificationsDatabase.Schema, Token);

        var board = await OpenAsync(options, capacity: 2);
        for (var i = 1; i <= 3; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), new($"中身{i}", $"中身{i}"), NoticeAudience.Administrators, Token);
        }

        var reopened = await OpenAsync(options, capacity: 10);

        Assert.Equal([3L, 2L], reopened.Recent.Select(n => n.Sequence));
        Assert.Equal("中身3", reopened.Recent[0].Detail.Japanese);
        Assert.Equal(new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero), reopened.Recent[0].At);
    }

    [Fact]
    public async Task 待ちの知らせは起きたことの知らせに押し出されずDBに残り開き直しても種類がわかる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, NotificationsDatabase.Schema, Token);
        var board = await OpenAsync(options, capacity: 2);
        await board.PostWaitingAsync(new("待ち1", "待ち1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        for (var i = 2; i <= 4; i++)
        {
            await board.PostAsync(new($"起きた{i}", $"起きた{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        var reopened = await OpenAsync(options, capacity: 2);
        await reopened.PostAsync(new("起きた5", "起きた5"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        await reopened.PostWaitingAsync(new("待ち6", "待ち6"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        await reopened.PostWaitingAsync(new("待ち7", "待ち7"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        // 件数を増やして開き直しても、消したもの（起きた2〜3、待ち1）は戻らない
        var widened = await OpenAsync(options, capacity: 10);
        Assert.Equal(
            [("待ち7", NoticeKind.Waiting), ("待ち6", NoticeKind.Waiting), ("起きた5", NoticeKind.Occurrence), ("起きた4", NoticeKind.Occurrence)],
            widened.Recent.Select(n => (n.Title.Japanese, n.Kind)));
    }

    [Fact]
    public async Task どこまで見たかを利用者ごとに残し戻さず読み直せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, NotificationsDatabase.Schema, Token);
        var board = await OpenAsync(options, capacity: 10);
        for (var i = 1; i <= 3; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        var seen = NotificationsDatabase.OpenSeenMarks(builder => Databases.Configure(builder, options, NotificationsDatabase.Schema), board);
        Assert.Equal(new SeenAdvanceResult.Advanced(3), await seen.AdvanceAsync(new NoticeReader("alice"), 3, Token));
        Assert.Equal(new SeenAdvanceResult.Advanced(3), await seen.AdvanceAsync(new NoticeReader("alice"), 1, Token));

        var reopened = NotificationsDatabase.OpenSeenMarks(builder => Databases.Configure(builder, options, NotificationsDatabase.Schema), await OpenAsync(options, capacity: 10));
        Assert.Equal(3, await reopened.SeenUpToAsync(new NoticeReader("alice"), Token));
        Assert.Equal(0, await reopened.SeenUpToAsync(new NoticeReader("bob"), Token));
    }
}
