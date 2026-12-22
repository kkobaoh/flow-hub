using System.Data.Common;
using FlowHub.Api.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FlowHub.IntegrationTests;

/// <summary>
/// ローカルの PostgreSQL へのつなぎ先。接続文字列はユーザーシークレットから読み、環境変数があればそちらを優先する（README.md を参照）。
/// </summary>
internal static class LocalPostgres
{
    private const string ConnectionStringKey = "Postgres:ConnectionString";

    /// <summary>
    /// 本番と同じ PostgreSQL の設定。接続文字列が設定されていなければ、設定のしかたを添えて失敗させる。
    /// </summary>
    public static DatabaseOptions Options()
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(LocalPostgres).Assembly)
            .AddEnvironmentVariables()
            .Build();
        var connectionString = configuration[ConnectionStringKey];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"ローカルの PostgreSQL の接続文字列（{ConnectionStringKey}）が設定されていません。tests/FlowHub.IntegrationTests/README.md を参照して、ユーザーシークレットに設定してください。");
        }

        return new DatabaseOptions { Provider = DatabaseProvider.PostgreSql, ConnectionString = connectionString };
    }

    /// <summary>
    /// コンテキストのスキーマを消して、まっさらにする（前に流したテストの中身を残さないため）。マイグレーションの履歴もスキーマの中にあるので、一緒に消える。
    /// </summary>
    public static async Task DropSchemaAsync(DatabaseOptions options, string schema, CancellationToken cancellationToken)
    {
        EnsureName(schema);
        var builder = new DbContextOptionsBuilder();
        Databases.Configure(builder, options, schema);
        await using var context = new DbContext(builder.Options);
        await context.Database.ExecuteSqlRawAsync(string.Concat("DROP SCHEMA IF EXISTS ", schema, " CASCADE"), cancellationToken);
    }

    /// <summary>
    /// 専用の DB を、まっさらに作る（前に流したときのものがあれば、消してから）。ほかのテストのスキーマとぶつからないようにするとき使う。
    /// </summary>
    public static async Task<DatabaseOptions> CreateDatabaseAsync(string database, CancellationToken cancellationToken)
    {
        EnsureName(database);
        var shared = Options();
        var builder = new DbContextOptionsBuilder();
        Databases.Configure(builder, shared, "public");
        await using var context = new DbContext(builder.Options);
        await context.Database.ExecuteSqlRawAsync(string.Concat("DROP DATABASE IF EXISTS ", database, " WITH (FORCE)"), cancellationToken);
        await context.Database.ExecuteSqlRawAsync(string.Concat("CREATE DATABASE ", database), cancellationToken);
        var connection = new DbConnectionStringBuilder { ConnectionString = shared.ConnectionString };
        connection["Database"] = database;
        return new DatabaseOptions { Provider = DatabaseProvider.PostgreSql, ConnectionString = connection.ConnectionString };
    }

    /// <summary>スキーマと DB の名前は SQL のパラメーターにできないので、英小文字と下線だけであることを確かめてから埋め込む。</summary>
    private static void EnsureName(string name)
    {
        if (name.Length == 0 || !name.All(c => c is (>= 'a' and <= 'z') or '_'))
        {
            throw new ArgumentException($"名前として使えない文字があります：{name}", nameof(name));
        }
    }
}
