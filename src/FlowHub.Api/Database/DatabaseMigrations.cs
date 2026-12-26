using FlowHub.Api.Redundancy;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Equipment.Infrastructure;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map.Infrastructure;
using FlowHub.Notifications.Infrastructure;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace FlowHub.Api.Database;

/// <summary>
/// 本番の DB（PostgreSQL）の作り替え（マイグレーション）。起動では当てず、別のコマンド（<see cref="Argument"/>）で、全部のコンテキストにまとめて当てる
/// （製品化の P5。docs/domain/system.md「版の更新と、DB の作り替え」）。
/// </summary>
internal static partial class DatabaseMigrations
{
    /// <summary>作り替えだけをして終える、起動の引数。</summary>
    public const string Argument = "--migrate";

    /// <summary>DB を持つコンテキスト。使っていないモードのもの（上位との連携など）も、いつも一緒に当てる。</summary>
    private static readonly (string Schema, Func<Action<DbContextOptionsBuilder>, DbContext> Open)[] Contexts =
    [
        (IdentityDatabase.Schema, IdentityDatabase.OpenSchema),
        (MapDatabase.Schema, MapDatabase.OpenSchema),
        (TrafficDatabase.Schema, TrafficDatabase.OpenSchema),
        (DispatchingDatabase.Schema, DispatchingDatabase.OpenSchema),
        (EquipmentDatabase.Schema, EquipmentDatabase.OpenSchema),
        (ConsumablesDatabase.Schema, ConsumablesDatabase.OpenSchema),
        (WorksDatabase.Schema, WorksDatabase.OpenSchema),
        (NotificationsDatabase.Schema, NotificationsDatabase.OpenSchema),
        (HostLinkDatabase.Schema, HostLinkDatabase.OpenSchema),
        (PrimaryServerDbContext.Schema, PrimaryServerDbContext.OpenSchema),
    ];

    public static IEnumerable<string> Schemas => Contexts.Select(context => context.Schema);

    /// <summary>
    /// 起動の前に、DB の作りがこのプログラムと合っているかを確かめる。DB は変えない。SQLite（開発用）は、マイグレーションがないので確かめない。
    /// </summary>
    /// <exception cref="InvalidOperationException">まだ当てていない、または DB のほうが新しいとき。</exception>
    public static async Task EnsureUpToDateAsync(DatabaseOptions options, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        if (options.Provider == DatabaseProvider.Sqlite)
        {
            return;
        }

        if (SchemaState.Problem(await ReadAsync(options, cancellationToken).ConfigureAwait(false)) is { } problem)
        {
            LogRefused(logger, problem);
            throw new InvalidOperationException(problem);
        }
    }

    /// <summary>
    /// まだ当てていないマイグレーションを、全部のコンテキストに当てる。DB がなければ作る。当てたか、もう当たっていれば true。
    /// 1つのコンテキストの分は、全部当たるか、1つも当たらないかのどちらか（トランザクション）。途中のコンテキストで失敗しても、もう一度流せば続きから当たる
    /// （それまでは、起動を断る）。
    /// </summary>
    public static async Task<bool> MigrateAsync(DatabaseOptions options, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        if (options.Provider == DatabaseProvider.Sqlite)
        {
            LogRefused(logger, "SQLite（開発用）には、作り替えはありません。モデルを変えたら、DB のファイルを消して作り直してください。");
            return false;
        }

        var states = await ReadAsync(options, cancellationToken).ConfigureAwait(false);
        if (SchemaState.Newer(states) is { } newer)
        {
            LogRefused(logger, newer);
            return false;
        }

        if (states.All(state => state.Pending.Count == 0))
        {
            LogNothingToDo(logger);
            return true;
        }

        if (!await ReadyToMigrateAsync(options, logger, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        foreach (var (schema, open) in Contexts)
        {
            var pending = states.Single(state => state.Schema == schema).Pending;
            if (pending.Count == 0)
            {
                continue;
            }

            await using var context = Open(options, schema, open);
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            LogMigrated(logger, schema, pending);
        }

        LogFinished(logger);
        return true;
    }

    /// <summary>コンテキストごとの、マイグレーションの当たり具合を読む。DB は変えない。</summary>
    public static async Task<IReadOnlyList<SchemaState>> ReadAsync(DatabaseOptions options, CancellationToken cancellationToken)
    {
        var states = new List<SchemaState>();
        foreach (var (schema, open) in Contexts)
        {
            await using var context = Open(options, schema, open);
            string[] applied = await ExistsAsync(context, cancellationToken).ConfigureAwait(false)
                ? [.. await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)]
                : []; // DB がまだない
            states.Add(SchemaState.Of(schema, [.. context.Database.GetMigrations()], applied));
        }

        return states;
    }

    /// <summary>
    /// ほかのつなぎ（動いたままの FlowHub など）がないことを確かめ、あとで戻すときに使う時刻を出す。
    /// </summary>
    private static async Task<bool> ReadyToMigrateAsync(DatabaseOptions options, ILogger logger, CancellationToken cancellationToken)
    {
        var (schema, open) = Contexts[0];
        await using var context = Open(options, schema, open);
        if (!await ExistsAsync(context, cancellationToken).ConfigureAwait(false))
        {
            return true; // DB がまだない（はじめて入れる）
        }

        var others = await context.Database
            .SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid()")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        if (others > 0)
        {
            LogRefused(logger, $"DB に、ほかのつなぎが {others} 件あります。FlowHub（と、開いている DB の道具）を止めてから、もう一度流してください。");
            return false;
        }

        // 戻す時刻は、DB の時計で出す（WAL の時刻と比べるため）
        var now = await context.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").SingleAsync(cancellationToken).ConfigureAwait(false);
        LogRestorePoint(logger, now);
        return true;
    }

    private static DbContext Open(DatabaseOptions options, string schema, Func<Action<DbContextOptionsBuilder>, DbContext> open) =>
        open(builder => Databases.Configure(builder, options, schema));

    private static Task<bool> ExistsAsync(DbContext context, CancellationToken cancellationToken) =>
        context.GetService<IRelationalDatabaseCreator>().ExistsAsync(cancellationToken);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "DB の作り替えは、もう済んでいます。")]
    private static partial void LogNothingToDo(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "DB の作り替えを始めます。作り替える前に戻すときは、この時刻を使います：-TargetTime '{RestorePoint:yyyy-MM-dd HH:mm:ss.ffffffzzz}'")]
    private static partial void LogRestorePoint(ILogger logger, DateTimeOffset restorePoint);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Schema} に当てました：{Migrations}")]
    private static partial void LogMigrated(ILogger logger, string schema, IReadOnlyList<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "DB の作り替えを終えました。FlowHub を起動できます。")]
    private static partial void LogFinished(ILogger logger);
}
