using FlowHub.Notifications.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Tests;

/// <summary>
/// 知らせを DB に残す置き場のテスト。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。
/// </summary>
public sealed class NotificationsDatabaseTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public NotificationsDatabaseTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>置き場を開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<INoticeBoard> OpenAsync(int capacity) =>
        NotificationsDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            new FakeTimeProvider(T0),
            capacity,
            new HashSet<string> { "viewTransports" },
            Token);

    [Fact]
    public async Task 残した知らせは開き直しても残り番号は続きから付ける()
    {
        var board = await OpenAsync(capacity: 10);
        await board.PostAsync(new("搬送を中断しました", "搬送を中断しました"), new("搬送 #11", "Transport #11"), NoticeAudience.WithPermission("viewTransports"), Token);
        await board.PostAsync(new("行ける充電ポートがありません", "行ける充電ポートがありません"), new("AG0002", "AG0002"), NoticeAudience.Administrators, Token);

        var reopened = await OpenAsync(capacity: 10);
        var third = await reopened.PostAsync(new("予約が取れずに止まっています", "予約が取れずに止まっています"), new("AG0001", "AG0001"), NoticeAudience.Administrators, Token);

        Assert.Equal(3, third.Sequence);
        Assert.Equal(["予約が取れずに止まっています", "行ける充電ポートがありません", "搬送を中断しました"], reopened.Recent.Select(n => n.Title.Japanese));
        Assert.Equal(NoticeAudience.WithPermission("viewTransports"), reopened.Recent[2].Audience);
        Assert.Equal(NoticeAudience.Administrators, reopened.Recent[1].Audience);
        Assert.Equal(new LocalizedText("搬送 #11", "Transport #11"), reopened.Recent[2].Detail);
        Assert.Equal(T0, reopened.Recent[2].At);
    }

    [Fact]
    public async Task 決まった件数より古いものはDBからも消す()
    {
        var board = await OpenAsync(capacity: 2);
        for (var i = 1; i <= 3; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        // 件数を増やして開き直しても、消したものは戻らない
        var reopened = await OpenAsync(capacity: 10);

        Assert.Equal(["知らせ3", "知らせ2"], reopened.Recent.Select(n => n.Title.Japanese));
    }

    [Fact]
    public async Task 待ちの知らせは起きたことの知らせに押し出されずDBに残り開き直しても種類がわかる()
    {
        var board = await OpenAsync(capacity: 2);
        await board.PostWaitingAsync(new("待ち1", "待ち1"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        for (var i = 2; i <= 4; i++)
        {
            await board.PostAsync(new($"起きた{i}", $"起きた{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        var reopened = await OpenAsync(capacity: 2);
        await reopened.PostAsync(new("起きた5", "起きた5"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        await reopened.PostWaitingAsync(new("待ち6", "待ち6"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        await reopened.PostWaitingAsync(new("待ち7", "待ち7"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        // 件数を増やして開き直しても、消したもの（起きた2〜3、待ち1）は戻らない
        var widened = await OpenAsync(capacity: 10);
        Assert.Equal(
            [("待ち7", NoticeKind.Waiting), ("待ち6", NoticeKind.Waiting), ("起きた5", NoticeKind.Occurrence), ("起きた4", NoticeKind.Occurrence)],
            widened.Recent.Select(n => (n.Title.Japanese, n.Kind)));
    }

    [Fact]
    public async Task 残す件数を減らして開き直すと超えたぶんは次に知らせたときにDBからも消す()
    {
        var board = await OpenAsync(capacity: 10);
        for (var i = 1; i <= 4; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }

        var narrowed = await OpenAsync(capacity: 2);
        await narrowed.PostAsync(new("知らせ5", "知らせ5"), LocalizedText.Empty, NoticeAudience.Administrators, Token);

        Assert.Equal(["知らせ5", "知らせ4"], (await OpenAsync(capacity: 10)).Recent.Select(n => n.Title.Japanese));
    }
}
