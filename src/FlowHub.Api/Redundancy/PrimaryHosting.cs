using FlowHub.Api.Database;
using FlowHub.Api.Hosting;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Redundancy;

/// <summary>
/// 主になってから動かし、終わったら主をやめる、起動の組み立て（docs/domain/system.md「2台が同時に主にならない守り」）。
/// SQLite（開発・テスト）では1台だけなので、何もしない。
/// </summary>
internal sealed class PrimaryHosting : IAsyncDisposable
{
    private readonly PrimaryServer? _primary;
    private readonly PrimaryFence? _fence;
    private readonly CancellationTokenRegistration _lost;
    private StandbyServer? _standby;

    private PrimaryHosting()
    {
    }

    private PrimaryHosting(PrimaryServer primary, PrimaryFence fence, StandbyServer? standby, ILoggerFactory loggers)
    {
        (_primary, _fence, _standby) = (primary, fence, standby);
        // もう DB には書けないので、片付けずにすぐ終わる。0 でない終わり方なので、Windows サービスは起動し直され、控えになる
        _lost = primary.Lost.Register(() =>
        {
            loggers.Dispose(); // ためたログを書き終える
            Environment.Exit(1);
        });
    }

    /// <summary>主になるまで待つ。待っているあいだは、控えの口を開く。</summary>
    public static async Task<PrimaryHosting> WaitForTurnAsync(
        WebApplication app, DatabaseOptions database, ServerCertificates? certificates, TimeProvider time, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(database);
        if (database.Provider == DatabaseProvider.Sqlite)
        {
            return new PrimaryHosting();
        }

        var loggers = app.Services.GetRequiredService<ILoggerFactory>();
        await DatabaseMigrations.EnsureUpToDateAsync(database, loggers.CreateLogger<PrimaryHosting>(), cancellationToken).ConfigureAwait(false);
        var fence = PrimaryFence.Around(database);
        StandbyServer? standby = null;
        try
        {
            var primary = await PrimaryServer.AcquireAsync(
                new DbPrimaryServerStore(database),
                Environment.MachineName,
                async () => standby = await StandbyServer.OpenAsync(app, certificates, cancellationToken).ConfigureAwait(false),
                PrimaryTimings.Default,
                time,
                loggers.CreateLogger<PrimaryServer>(),
                cancellationToken).ConfigureAwait(false);
            fence.Open(primary.Generation);
            return new PrimaryHosting(primary, fence, standby, loggers);
        }
        catch
        {
            if (standby is not null)
            {
                await standby.DisposeAsync().ConfigureAwait(false);
            }

            fence.Dispose();
            throw;
        }
    }

    /// <summary>主であることを確かめられないあいだは断る。ほかの処理より前に置く。</summary>
    public void Guard(IApplicationBuilder app)
    {
        if (_primary is { } primary)
        {
            ServingGate.Use(app, () => primary.IsConfirmed);
        }
    }

    /// <summary>主の口を開く前に、控えの口を閉じる。</summary>
    public async Task CloseStandbyAsync()
    {
        if (Interlocked.Exchange(ref _standby, null) is { } standby)
        {
            await standby.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>ほかの機械が主をやめずに止まり、このサーバーが替わったときに、画面の管理者へ知らせる。替わったのでなければ何もせず false。</summary>
    public async Task<bool> NoticeTakeoverAsync(INoticeBoard notices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (_primary is not { PreviousHolder: { Length: > 0 } previous } || previous == Environment.MachineName)
        {
            return false;
        }

        var (title, detail) = TakeoverNotice(previous, Environment.MachineName);
        await notices.PostAsync(title, detail, NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal static (LocalizedText Title, LocalizedText Detail) TakeoverNotice(string previous, string current) => (
        new("サーバーが切り替わりました", "The server has been switched"),
        new($"サーバー {previous} の動きが止まったので、{current} が替わって主になりました。走っていた搬送は取りやめた扱いです。現物を確かめてから、運転を始めてください。{previous} が止まったわけも調べてください。",
            $"Server {previous} stopped responding, so {current} has taken over as the primary. Transports that were in progress are treated as canceled. Check the actual items before starting operation, and find out why {previous} stopped."));

    /// <summary>主の処理をすべて片付けたあとに呼ぶ。DB とのつなぎを閉じてから、主をやめる。</summary>
    public async ValueTask DisposeAsync()
    {
        await _lost.DisposeAsync().ConfigureAwait(false);
        await CloseStandbyAsync().ConfigureAwait(false);
        _fence?.Dispose();
        if (_primary is not null)
        {
            await _primary.DisposeAsync().ConfigureAwait(false);
        }
    }
}
