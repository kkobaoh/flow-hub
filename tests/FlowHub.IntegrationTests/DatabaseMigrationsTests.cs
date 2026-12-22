using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Map.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 本番の DB の作り替え（マイグレーション）を、別のコマンド（<c>--migrate</c>）で当て、当てていない DB では起動しないことを確かめる（製品化の P5）。
/// </summary>
public class DatabaseMigrationsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Task<bool> MigrateAsync(DatabaseOptions options) =>
        DatabaseMigrations.MigrateAsync(options, NullLogger.Instance, Token);

    private static async Task<FlowHubSystem> StartAsync(DatabaseOptions options)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "PostgreSql",
            ["Database:ConnectionString"] = options.ConnectionString,
            ["Identity:SetupPassword"] = "integration-tests-only",
        }).Build();
        return await FlowHubSystem.StartAsync(
            FlowHubSettings.Read(configuration, AppContext.BaseDirectory), TimeProvider.System, NullLoggerFactory.Instance, Token);
    }

    private static MapDbContext OpenMap(DatabaseOptions options)
    {
        var builder = new DbContextOptionsBuilder<MapDbContext>();
        Databases.Configure(builder, options, MapDatabase.Schema);
        return new MapDbContext(builder.Options);
    }

    [Fact]
    public async Task 当てるまでは起動を断り当てたら起動する()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_migrate_tests", Token);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(options));
        Assert.Contains("--migrate", refused.Message, StringComparison.Ordinal);
        await using (var map = OpenMap(options))
        {
            Assert.Empty(await map.Database.GetAppliedMigrationsAsync(Token)); // 断ったときは、DB を変えない
        }

        Assert.True(await MigrateAsync(options));
        Assert.True(await MigrateAsync(options)); // もう当たっていれば、何もせずに成功

        using var system = await StartAsync(options);
        Assert.NotNull(system);
    }

    [Fact]
    public async Task DBのほうが新しければ起動も当てるのも断る()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_migrate_newer_tests", Token);
        Assert.True(await MigrateAsync(options));
        await using (var map = OpenMap(options))
        {
            await map.Database.ExecuteSqlRawAsync("INSERT INTO map.\"__EFMigrationsHistory\" VALUES ('29990101000000_Future', '99.0.0')", Token);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(options));

        Assert.Contains("29990101000000_Future", refused.Message, StringComparison.Ordinal);
        Assert.False(await MigrateAsync(options));
    }

    [Fact]
    public async Task ほかのつなぎがあるあいだは当てない()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_migrate_busy_tests", Token);
        // 動いたままの FlowHub の代わり（つなぎの使い回しの集まりを分けるため、名前を付ける）
        await using var other = OpenMap(new DatabaseOptions { Provider = options.Provider, ConnectionString = options.ConnectionString + ";Application Name=other" });
        await other.Database.OpenConnectionAsync(Token);

        Assert.False(await MigrateAsync(options));

        await other.Database.CloseConnectionAsync();
        await using var map = OpenMap(options);
        Assert.Empty(await map.Database.GetAppliedMigrationsAsync(Token));
    }

    [Fact]
    public async Task DBがまだなければ作って当てる()
    {
        var existing = await LocalPostgres.CreateDatabaseAsync("flowhub_migrate_missing_tests", Token);
        await using (var map = OpenMap(existing))
        {
            await map.Database.EnsureDeletedAsync(Token);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(existing));
        Assert.True(await MigrateAsync(existing));

        await using var created = OpenMap(existing);
        Assert.NotEmpty(await created.Database.GetAppliedMigrationsAsync(Token));
    }
}
