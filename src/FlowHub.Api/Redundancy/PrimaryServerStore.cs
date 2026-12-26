using FlowHub.Api.Database;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Api.Redundancy;

/// <summary>DB に残した、主の様子。</summary>
/// <param name="Generation">世代（主になるたびに1つ進む）。</param>
/// <param name="Holder">主のサーバー。まだだれも主になっていなければ空。</param>
/// <param name="Beat">主が動いている印の回数。</param>
/// <param name="Released">主をやめた（きちんと終わった）か。</param>
internal sealed record PrimaryServerState(long Generation, string Holder, long Beat, bool Released);

/// <summary>どのサーバーが主かの置き場。</summary>
internal interface IPrimaryServerStore
{
    Task<PrimaryServerState> ReadAsync(CancellationToken cancellationToken);

    /// <summary>見た様子のままなら、世代を1つ進めて主になる。そのあいだに主が動いたか、ほかのサーバーが主になっていたら、何も変えずに false。</summary>
    Task<bool> TryTakeAsync(PrimaryServerState seen, string holder, CancellationToken cancellationToken);

    /// <summary>前の主の、DB とのつなぎをすべて切る（途中のトランザクションも捨てる）。切り終えるまで待つ。</summary>
    Task CutOffOthersAsync(CancellationToken cancellationToken);

    /// <summary>主が動いている印を進める。もう自分の世代でなければ false。</summary>
    Task<bool> BeatAsync(long generation, CancellationToken cancellationToken);

    /// <summary>主をやめる。もう自分の世代でなければ、何もしない。</summary>
    Task ReleaseAsync(long generation, CancellationToken cancellationToken);
}

/// <summary>PostgreSQL に置く。主の処理が使うつなぎ（<see cref="PrimaryFence"/>）とは別のつなぎを使う。</summary>
internal sealed class DbPrimaryServerStore(DatabaseOptions options) : IPrimaryServerStore
{
    /// <summary>1回の問い合わせを待つ時間。主の確かめが止まったままにならないように、短く切る。</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);

    private const int CutOffAttempts = 3;

    private readonly DatabaseOptions _options = new()
    {
        Provider = options.Provider,
        ConnectionString = PrimaryFence.Named(options.ConnectionString, "FlowHub primary check"),
    };

    public async Task<PrimaryServerState> ReadAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        return await db.Servers.AsNoTracking().Select(s => new PrimaryServerState(s.Generation, s.Holder, s.Beat, s.Released))
            .SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TryTakeAsync(PrimaryServerState seen, string holder, CancellationToken cancellationToken)
    {
        await using var db = Open();
        return await db.Servers.Where(s => s.Generation == seen.Generation && s.Beat == seen.Beat && s.Released == seen.Released)
            .ExecuteUpdateAsync(
                set => set.SetProperty(s => s.Generation, s => s.Generation + 1).SetProperty(s => s.Holder, holder)
                    .SetProperty(s => s.Beat, s => s.Beat + 1).SetProperty(s => s.Released, false),
                cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task CutOffOthersAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(30));
        // 切る前に自分で閉じたつなぎも「切れなかった」と返るので、返り値ではなく、残っていないことを確かめる
        for (var attempt = 0; attempt < CutOffAttempts; attempt++)
        {
            await db.Database.SqlQueryRaw<bool>(
                "SELECT pg_terminate_backend(pid, 2000) AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND application_name = {0}",
                PrimaryFence.ApplicationName).ToListAsync(cancellationToken).ConfigureAwait(false);
            var left = await db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND application_name = {0}",
                PrimaryFence.ApplicationName).SingleAsync(cancellationToken).ConfigureAwait(false);
            if (left == 0)
            {
                return;
            }
        }

        throw new InvalidOperationException("前の主の、DB とのつなぎを切れませんでした。前の主が書き込むおそれがあるので、主になりません。");
    }

    public async Task<bool> BeatAsync(long generation, CancellationToken cancellationToken)
    {
        await using var db = Open();
        return await db.Servers.Where(s => s.Generation == generation)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Beat, s => s.Beat + 1), cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task ReleaseAsync(long generation, CancellationToken cancellationToken)
    {
        await using var db = Open();
        await db.Servers.Where(s => s.Generation == generation)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Released, true), cancellationToken).ConfigureAwait(false);
    }

    private PrimaryServerDbContext Open()
    {
        var db = PrimaryServerDbContext.OpenSchema(builder => Databases.Configure(builder, _options, PrimaryServerDbContext.Schema));
        db.Database.SetCommandTimeout(CommandTimeout);
        return db;
    }
}
