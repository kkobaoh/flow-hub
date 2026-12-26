using FlowHub.Api.Database;
using FlowHub.Api.Redundancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace FlowHub.Api.Diagnostics;

/// <summary>表の1つ（行の数は、PostgreSQL が覚えているおよその数）。</summary>
internal sealed record TableDescription(string Schema, string Name, long ApproximateRows, long Bytes);

/// <summary>DB につないでいる相手の数。</summary>
internal sealed record ConnectionDescription(string Application, string State, int Count);

/// <summary>PostgreSQL の様子。行の中身は含まない。</summary>
internal sealed record PostgresDescription(
    string Version,
    DateTimeOffset Now,
    long Bytes,
    IReadOnlyList<SchemaState> Migrations,
    IReadOnlyList<TableDescription> Tables,
    IReadOnlyList<ConnectionDescription> Connections,
    PrimaryServerState? PrimaryServer);

/// <summary>診断の材料にする、DB の様子を読む。DB は変えない。</summary>
internal static class DatabaseDescription
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

    public static async Task<PostgresDescription> ReadPostgresAsync(DatabaseOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var own = new DatabaseOptions
        {
            Provider = DatabaseProvider.PostgreSql,
            // 読み終えたらすぐに閉じる（つなぎを残すと、--migrate が「ほかのつなぎがある」と断る）
            ConnectionString = new NpgsqlConnectionStringBuilder(options.ConnectionString) { ApplicationName = "FlowHub diagnostics", Pooling = false }.ConnectionString,
        };
        var builder = new DbContextOptionsBuilder();
        Databases.Configure(builder, own, "public");
        await using var db = new DbContext(builder.Options);
        db.Database.SetCommandTimeout(CommandTimeout);
        var version = await db.Database.SqlQueryRaw<string>("SELECT version() AS \"Value\"").SingleAsync(cancellationToken).ConfigureAwait(false);
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").SingleAsync(cancellationToken).ConfigureAwait(false);
        var bytes = await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(cancellationToken).ConfigureAwait(false);
        var tables = await db.Database.SqlQueryRaw<TableDescription>(
            """
            SELECT schemaname::text AS "Schema", relname::text AS "Name", n_live_tup AS "ApproximateRows", pg_total_relation_size(relid) AS "Bytes"
            FROM pg_stat_user_tables ORDER BY 1, 2
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        var connections = await db.Database.SqlQueryRaw<ConnectionDescription>(
            """
            SELECT coalesce(application_name, '') AS "Application", coalesce(state, '') AS "State", count(*)::int AS "Count"
            FROM pg_stat_activity WHERE datname = current_database() GROUP BY 1, 2 ORDER BY 1, 2
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        var migrations = await DatabaseMigrations.ReadAsync(own, cancellationToken).ConfigureAwait(false);
        // まだ作り替えを当てていなければ、主の行はない
        var primary = migrations.Any(state => state.Schema == PrimaryServerDbContext.Schema && state.Pending.Count > 0)
            ? null
            : await new DbPrimaryServerStore(own).ReadAsync(cancellationToken).ConfigureAwait(false);
        return new PostgresDescription(version, now, bytes, migrations, tables, connections, primary);
    }
}
