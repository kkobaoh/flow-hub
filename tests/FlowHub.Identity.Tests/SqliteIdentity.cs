using FlowHub.Identity.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FlowHub.Identity.Tests;

/// <summary>
/// 利用者とロールを DB に残すテストの準備。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。
/// </summary>
internal sealed class SqliteIdentity : IDisposable
{
    private SqliteIdentity()
    {
        Connection = new SqliteConnection("Data Source=:memory:");
        Connection.Open();
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        Configure(builder);
        Options = builder.Options;
    }

    /// <summary>開いたままの接続（行を直に書き換えて、前の版の DB の形などを作るときに使う）。</summary>
    public SqliteConnection Connection { get; }

    /// <summary>この DB につなぐ設定。</summary>
    public DbContextOptions<IdentityDbContext> Options { get; }

    /// <summary>テーブルもまだない DB（<see cref="IdentityDatabase.OpenAsync"/> など、開くところから確かめるとき）。</summary>
    public static SqliteIdentity Open() => new();

    /// <summary>テーブルを作っただけの DB（初期ロールは入れない）。</summary>
    public static Task<SqliteIdentity> CreateAsync(CancellationToken token) => CreateAsync(withRoles: false, token);

    /// <summary>テーブルを作り、初期ロールを入れた DB。</summary>
    public static Task<SqliteIdentity> CreateWithRolesAsync(CancellationToken token) => CreateAsync(withRoles: true, token);

    /// <summary>この DB につなぐ設定をする。</summary>
    public void Configure(DbContextOptionsBuilder builder) =>
        builder.UseSqlite(Connection).ConfigureWarnings(warnings => warnings.Ignore(SqliteEventId.SchemaConfiguredWarning));

    /// <summary>同じ DB を、行のまま読み書きする。</summary>
    public IdentityDbContext NewContext() => new(Options);

    public void Dispose() => Connection.Dispose();

    private static async Task<SqliteIdentity> CreateAsync(bool withRoles, CancellationToken token)
    {
        var database = new SqliteIdentity();
        try
        {
            await using var db = database.NewContext();
            await db.Database.EnsureCreatedAsync(token);
            if (withRoles)
            {
                await IdentityDatabase.InitializeRolesAsync(db, token);
            }

            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }
}
