using FlowHub.Api.Database;
using FlowHub.Api.Redundancy;
using FlowHub.Map.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 2台が同時に主にならない守り（docs/domain/system.md）を、本物の PostgreSQL で確かめる。
/// 前の主は、どの書き方（まとめて保存、直接の更新、途中のトランザクション）でも、新しい主が替わったあとに DB を変えられない。
/// </summary>
public class PrimaryServerDatabaseTests
{
    /// <summary>テストを短くするため、決めた時間より短くする。</summary>
    private static readonly PrimaryTimings Quick = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<DatabaseOptions> DatabaseAsync(string name)
    {
        var options = await LocalPostgres.CreateDatabaseAsync(name, Token);
        Assert.True(await DatabaseMigrations.MigrateAsync(options, NullLogger.Instance, Token));
        return options;
    }

    private static Task<PrimaryServer> AcquireAsync(IPrimaryServerStore store, string holder) =>
        PrimaryServer.AcquireAsync(store, holder, () => Task.CompletedTask, Quick, TimeProvider.System, NullLogger.Instance, Token);

    /// <summary>1台分のつなぎの設定（囲いを付けるので、台ごとに分ける）。</summary>
    private static DatabaseOptions Server(DatabaseOptions options) => new() { Provider = options.Provider, ConnectionString = options.ConnectionString };

    private static DbContext Open(DatabaseOptions options)
    {
        var builder = new DbContextOptionsBuilder();
        Databases.Configure(builder, options, MapDatabase.Schema);
        return new DbContext(builder.Options);
    }

    private static async Task<int> WriteAsync(DbContext db, string text) =>
        await db.Database.ExecuteSqlAsync($"INSERT INTO public.written VALUES ({text})", Token);

    private static async Task<List<string>> WrittenAsync(DatabaseOptions options)
    {
        await using var db = Open(options);
        return await db.Database.SqlQuery<string>($"SELECT text AS \"Value\" FROM public.written ORDER BY text").ToListAsync(Token);
    }

    [Fact]
    public async Task 主がいるあいだは待ち主をやめるとすぐに替わる()
    {
        var options = await DatabaseAsync("flowhub_primary_wait_tests");
        var first = await AcquireAsync(new DbPrimaryServerStore(options), "A");
        var second = AcquireAsync(new DbPrimaryServerStore(options), "B");
        await Task.Delay(TimeSpan.FromSeconds(2.5), Token);
        Assert.False(second.IsCompleted);
        Assert.True(first.IsConfirmed);

        await first.DisposeAsync();

        await using var taken = await second;
        Assert.Equal((2L, ""), (taken.Generation, taken.PreviousHolder));
    }

    [Fact]
    public async Task 止まった主から替わると前の主はもうDBを変えられない()
    {
        var options = await DatabaseAsync("flowhub_primary_fence_tests");
        await using (var setup = Open(options))
        {
            await setup.Database.ExecuteSqlRawAsync("CREATE TABLE public.written (text text)", Token);
        }

        // 前の主：DB にはつながるが、印を進められない（長い一時停止の代わり）
        var old = Server(options);
        using var oldFence = PrimaryFence.Around(old);
        var stuck = new StuckStore(new DbPrimaryServerStore(old));
        await using var first = await AcquireAsync(stuck, "A");
        oldFence.Open(first.Generation);
        await using var idle = Open(old);
        await idle.Database.OpenConnectionAsync(Token);
        Assert.Equal(1, await WriteAsync(idle, "前の主"));
        await using var halfway = Open(old);
        await using var transaction = await halfway.Database.BeginTransactionAsync(Token);
        Assert.Equal(1, await WriteAsync(halfway, "途中"));
        stuck.IsStuck = true;

        var now = Server(options);
        using var nowFence = PrimaryFence.Around(now);
        await using var second = await AcquireAsync(new DbPrimaryServerStore(now), "B");
        nowFence.Open(second.Generation);

        Assert.Equal((2L, "A"), (second.Generation, second.PreviousHolder));
        Assert.False(first.IsConfirmed);
        await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(idle, "開いたままのつなぎ"));
        await Assert.ThrowsAnyAsync<Exception>(() => transaction.CommitAsync(Token));
        await using (var again = Open(old))
        {
            var refused = await Assert.ThrowsAnyAsync<Exception>(() => WriteAsync(again, "つなぎ直し"));
            Assert.Contains("主ではない", refused.ToString(), StringComparison.Ordinal);
        }

        await using (var working = Open(now))
        {
            Assert.Equal(1, await WriteAsync(working, "今の主"));
        }

        Assert.Equal(["今の主", "前の主"], (await WrittenAsync(options)).Order(StringComparer.Ordinal));
        stuck.IsStuck = false;
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        Assert.True(first.Lost.IsCancellationRequested); // 動き出したら、替わられたと知る
    }

    [Fact]
    public async Task 同時に替わろうとしても主になるのは1台だけ()
    {
        var options = await DatabaseAsync("flowhub_primary_race_tests");
        var stores = Enumerable.Range(0, 8).Select(_ => new DbPrimaryServerStore(options)).ToArray();
        var seen = await stores[0].ReadAsync(Token);

        var taken = await Task.WhenAll(stores.Select((store, i) => store.TryTakeAsync(seen, $"S{i}", Token)));

        Assert.Single(taken, took => took);
        Assert.Equal(1, (await stores[0].ReadAsync(Token)).Generation);
    }

    [Fact]
    public async Task 主になる前はつなげない()
    {
        var options = await DatabaseAsync("flowhub_primary_early_tests");
        using var fence = PrimaryFence.Around(options);
        await using var db = Open(options);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.OpenConnectionAsync(Token));

        Assert.Contains("主ではない", refused.ToString(), StringComparison.Ordinal);
    }

    /// <summary>印を進めるところだけ、止められる。</summary>
    private sealed class StuckStore(IPrimaryServerStore inner) : IPrimaryServerStore
    {
        public volatile bool IsStuck;

        public Task<PrimaryServerState> ReadAsync(CancellationToken cancellationToken) => inner.ReadAsync(cancellationToken);

        public Task<bool> TryTakeAsync(PrimaryServerState seen, string holder, CancellationToken cancellationToken) => inner.TryTakeAsync(seen, holder, cancellationToken);

        public Task CutOffOthersAsync(CancellationToken cancellationToken) => inner.CutOffOthersAsync(cancellationToken);

        public Task<bool> BeatAsync(long generation, CancellationToken cancellationToken) =>
            IsStuck ? Task.FromException<bool>(new TimeoutException()) : inner.BeatAsync(generation, cancellationToken);

        public Task ReleaseAsync(long generation, CancellationToken cancellationToken) => inner.ReleaseAsync(generation, cancellationToken);
    }
}
