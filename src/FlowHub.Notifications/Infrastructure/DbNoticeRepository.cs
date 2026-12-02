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
    /// DB に残す置き場を開く。DB を使える状態にしてから、新しいほうから決まった件数を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    /// <param name="capacity">残す件数。</param>
    public static async Task<INoticeBoard> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        TimeProvider timeProvider,
        int capacity,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var builder = new DbContextOptionsBuilder<NotificationsDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new NotificationsDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
            if (context.Database.IsSqlite())
            {
                await using var upgrade = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                var columns = await context.Database.SqlQueryRaw<string>("""SELECT name AS Value FROM pragma_table_info('notices')""").ToListAsync(cancellationToken).ConfigureAwait(false);
                if (!columns.Contains("RequiredPermission"))
                    await context.Database.ExecuteSqlRawAsync("ALTER TABLE notices ADD COLUMN RequiredPermission TEXT NULL", cancellationToken).ConfigureAwait(false);
                await upgrade.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var board = new NoticeBoard(new DbNoticeRepository(() => new NotificationsDbContext(options)), timeProvider, capacity);
        await board.LoadAsync(cancellationToken).ConfigureAwait(false);
        return board;
    }
}

/// <summary>知らせを残す先（DB）。</summary>
internal sealed class DbNoticeRepository(Func<NotificationsDbContext> createContext) : INoticeRepository
{
    public async Task<IReadOnlyList<Notice>> LoadRecentAsync(int count, CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.Notices
            .OrderByDescending(n => n.Sequence)
            .Take(count)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(row => new Notice(row.Sequence, row.At, row.Title, row.Detail) { Audience = row.RequiredPermission is { } permission ? NoticeAudience.WithPermission(permission) : NoticeAudience.Administrators })];
    }

    public async Task AddAsync(Notice notice, long oldestToDrop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        await using var context = createContext();
        context.Notices.Add(new NoticeRow { Sequence = notice.Sequence, At = notice.At, Title = notice.Title, Detail = notice.Detail, RequiredPermission = PermissionOf(notice.Audience) });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // 決まった件数より古いものを消す（DB に頼む検索は単純に保つ）
        await context.Notices.Where(n => n.Sequence <= oldestToDrop).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>DB に置く、見せるパーミッション（管理者だけなら、ない）。</summary>
    private static string? PermissionOf(NoticeAudience audience) => audience switch
    {
        PermissionAudience permission => permission.Permission,
        AdministratorsAudience => null,
        _ => throw new ArgumentOutOfRangeException(nameof(audience), audience, "知らない見せる相手です。"),
    };
}

/// <summary>知らせを残す先（メモリーの中）。DB を使わないときに使う。残す件数は手元で決めるので、ここでは何も持たない。</summary>
internal sealed class InMemoryNoticeRepository : INoticeRepository
{
    public Task<IReadOnlyList<Notice>> LoadRecentAsync(int count, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Notice>>([]);

    public Task AddAsync(Notice notice, long oldestToDrop, CancellationToken cancellationToken) => Task.CompletedTask;
}
