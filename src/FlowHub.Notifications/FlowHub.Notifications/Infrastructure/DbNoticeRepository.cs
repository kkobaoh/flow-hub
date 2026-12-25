using FlowHub.Notifications.Application;
using Microsoft.EntityFrameworkCore;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Infrastructure;

/// <summary>
/// 知らせの DB の入り口。DbContext は外に出さず、DB の設定を受け取って置き場を開く。
/// </summary>
public static class NotificationsDatabase
{
    /// <summary>知らせのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "notifications";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<NotificationsDbContext>();
        configure(builder);
        return new NotificationsDbContext(builder.Options);
    }

    /// <summary>
    /// DB に残す置き場を開く。DB を使える状態にしてから、種類ごとに新しいほうから決まった件数を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="capacity">残す件数（知らせの種類ごと）。</param>
    /// <param name="permissions">見せる相手に使えるパーミッションの名前（知らない名前で知らせたら、例外にする）。読み直した古い知らせは確かめない。</param>
    public static async Task<INoticeBoard> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        TimeProvider timeProvider,
        int capacity,
        IReadOnlySet<string> permissions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(permissions);

        var builder = new DbContextOptionsBuilder<NotificationsDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new NotificationsDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var board = new NoticeBoard(new DbNoticeRepository(() => new NotificationsDbContext(options)), timeProvider, capacity, permissions);
        await board.LoadAsync(cancellationToken).ConfigureAwait(false);
        return board;
    }

    /// <summary>
    /// どこまで見たかを DB に残す置き場を開く（<see cref="OpenAsync"/> で DB を使える状態にしてから呼ぶ）。
    /// </summary>
    /// <param name="configure">DB の設定（<see cref="OpenAsync"/> と同じもの）。</param>
    /// <param name="board">知らせの置き場（まだ知らせていない番号まで進めないため）。</param>
    public static INoticeSeenMarks OpenSeenMarks(Action<DbContextOptionsBuilder> configure, INoticeBoard board)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(board);

        var builder = new DbContextOptionsBuilder<NotificationsDbContext>();
        configure(builder);
        var options = builder.Options;
        return new NoticeSeenMarks(new DbSeenMarkRepository(() => new NotificationsDbContext(options)), board);
    }
}

/// <summary>知らせを残す先（DB）。</summary>
internal sealed class DbNoticeRepository(Func<NotificationsDbContext> createContext) : INoticeRepository
{
    public async Task<IReadOnlyList<Notice>> LoadRecentAsync(NoticeKind kind, int count, CancellationToken cancellationToken)
    {
        var waiting = IsWaiting(kind);
        await using var context = createContext();
        var rows = await context.Notices
            .Where(n => n.Waiting == waiting)
            .OrderByDescending(n => n.Sequence)
            .Take(count)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(row => new Notice(row.Sequence, row.At, new LocalizedText(row.Title, row.TitleEnglish), new LocalizedText(row.Detail, row.DetailEnglish)) { Audience = row.RequiredPermission is { } permission ? NoticeAudience.WithPermission(permission) : NoticeAudience.Administrators, Kind = kind })];
    }

    public async Task AddAsync(Notice notice, long dropUpTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var waiting = IsWaiting(notice.Kind);
        await using var context = createContext();
        context.Notices.Add(new NoticeRow { Sequence = notice.Sequence, At = notice.At.ToUniversalTime(), Title = notice.Title.Japanese, TitleEnglish = notice.Title.English, Detail = notice.Detail.Japanese, DetailEnglish = notice.Detail.English, RequiredPermission = notice.Audience.TryGetPermission(out var permission) ? permission : null, Waiting = waiting });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 同じ種類の、決まった件数より古いものを消す（DB に頼む検索は単純に保つ）
        await context.Notices.Where(n => n.Waiting == waiting && n.Sequence <= dropUpTo).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsWaiting(NoticeKind kind) => kind switch
    {
        NoticeKind.Occurrence => false,
        NoticeKind.Waiting => true,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らない知らせの種類です。"),
    };
}

/// <summary>どこまで見たかを残す先（DB）。</summary>
internal sealed class DbSeenMarkRepository(Func<NotificationsDbContext> createContext) : ISeenMarkRepository
{
    public async Task<long> LoadAsync(NoticeReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        await using var context = createContext();
        var row = await context.SeenMarks.AsNoTracking().SingleOrDefaultAsync(s => s.Reader == reader.Value, cancellationToken).ConfigureAwait(false);
        return row?.UpTo ?? 0; // まだ残していなければ、何も見ていない
    }

    public async Task<long> AdvanceAsync(NoticeReader reader, long upTo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        await using var context = createContext();

        // 前より大きいときだけ書く（同時に届いても、DB の1つの更新で大きいほうが残る）
        await context.SeenMarks.Where(s => s.Reader == reader.Value && s.UpTo < upTo)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.UpTo, upTo), cancellationToken).ConfigureAwait(false);
        if (!await context.SeenMarks.AnyAsync(s => s.Reader == reader.Value, cancellationToken).ConfigureAwait(false))
        {
            context.SeenMarks.Add(new SeenMarkRow { Reader = reader.Value, UpTo = upTo });
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // ほかの頼みが先に行を作ったときだけ、その行を前より大きいときだけ進め直す。行がなければ、ほかの失敗なので投げ直す
                context.ChangeTracker.Clear();
                if (!await context.SeenMarks.AnyAsync(s => s.Reader == reader.Value, cancellationToken).ConfigureAwait(false))
                {
                    throw;
                }

                await context.SeenMarks.Where(s => s.Reader == reader.Value && s.UpTo < upTo)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.UpTo, upTo), cancellationToken).ConfigureAwait(false);
            }
        }

        return await LoadAsync(reader, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>知らせを残す先（メモリーの中）。DB を使わないときに使う。残す件数は手元で決めるので、ここでは何も持たない。</summary>
internal sealed class InMemoryNoticeRepository : INoticeRepository
{
    public Task<IReadOnlyList<Notice>> LoadRecentAsync(NoticeKind kind, int count, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Notice>>([]);

    public Task AddAsync(Notice notice, long dropUpTo, CancellationToken cancellationToken) => Task.CompletedTask;
}
