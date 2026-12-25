using FlowHub.Notifications.Contracts;
using FlowHub.Notifications.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Notifications.Tests;

/// <summary>
/// 画面のメッセージを、利用者ごとにどこまで見たか（メッセージの番号）を DB に残すテスト（docs/screens.md「メッセージの列」）。
/// メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。
/// </summary>
public sealed class NoticeSeenMarksTests : IDisposable
{
    private static readonly NoticeReader Alice = new("alice");
    private static readonly NoticeReader Bob = new("bob");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public NoticeSeenMarksTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>知らせの置き場と、どこまで見たかを開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private async Task<(INoticeBoard Board, INoticeSeenMarks Seen)> OpenAsync()
    {
        void Configure(DbContextOptionsBuilder builder) => builder.UseSqlite(_connection);
        var board = await NotificationsDatabase.OpenAsync(
            Configure,
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero)),
            capacity: 10,
            new HashSet<string>(),
            Token);
        return (board, NotificationsDatabase.OpenSeenMarks(Configure, board));
    }

    private static async Task PostAsync(INoticeBoard board, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            await board.PostAsync(new($"知らせ{i}", $"知らせ{i}"), LocalizedText.Empty, NoticeAudience.Administrators, Token);
        }
    }

    [Fact]
    public async Task まだ残していない利用者は何も見ていない()
    {
        var (board, seen) = await OpenAsync();
        await PostAsync(board, 2);

        Assert.Equal(0, await seen.SeenUpToAsync(Alice, Token)); // 残っているものは、すべて「まだ見ていない」
    }

    [Fact]
    public async Task 進めた番号は利用者ごとに残り開き直しても残る()
    {
        var (board, seen) = await OpenAsync();
        await PostAsync(board, 3);

        Assert.Equal(new SeenAdvanceResult.Advanced(2), await seen.AdvanceAsync(Alice, 2, Token));

        var (_, reopened) = await OpenAsync();
        Assert.Equal(2, await reopened.SeenUpToAsync(Alice, Token));
        Assert.Equal(0, await reopened.SeenUpToAsync(Bob, Token));
    }

    [Fact]
    public async Task 前より小さい番号が届いても戻さず大きいほうを残す()
    {
        var (board, seen) = await OpenAsync();
        await PostAsync(board, 3);
        await seen.AdvanceAsync(Alice, 3, Token);

        // ほかの端末の古い頼みが、あとから届いたとき
        Assert.Equal(new SeenAdvanceResult.Advanced(3), await seen.AdvanceAsync(Alice, 1, Token));
        Assert.Equal(3, await seen.SeenUpToAsync(Alice, Token));
    }

    [Fact]
    public async Task まだ知らせていない番号までは進めない()
    {
        var (board, seen) = await OpenAsync();
        await PostAsync(board, 2);

        Assert.Equal(new SeenAdvanceResult.NotYetPosted(), await seen.AdvanceAsync(Alice, 3, Token));
        Assert.Equal(0, await seen.SeenUpToAsync(Alice, Token));
        Assert.Equal(new SeenAdvanceResult.Advanced(0), await seen.AdvanceAsync(Alice, 0, Token)); // まだ何もないときの 0 は進めてよい（ちょうどの値）
    }

    [Fact]
    public async Task 負の番号は呼び出し側の誤り()
    {
        var (_, seen) = await OpenAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => seen.AdvanceAsync(Alice, -1, Token));
    }

    [Fact]
    public void 見る人のIDは空にできない()
    {
        Assert.Throws<ArgumentException>(() => new NoticeReader(" "));
        Assert.Equal("alice", Alice.Value);
    }
}
