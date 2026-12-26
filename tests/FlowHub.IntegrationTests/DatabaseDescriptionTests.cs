using FlowHub.Api.Database;
using FlowHub.Api.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.IntegrationTests;

/// <summary>診断の材料にする DB の様子を、本物の PostgreSQL から読む。</summary>
public class DatabaseDescriptionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 作り替えの前でもあとでも様子を読める()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_diagnostics_tests", Token);

        var before = await DatabaseDescription.ReadPostgresAsync(options, Token);
        Assert.All(before.Migrations, state => Assert.NotEmpty(state.Pending));
        Assert.Empty(before.Tables);
        Assert.Null(before.PrimaryServer);

        Assert.True(await DatabaseMigrations.MigrateAsync(LocalCopy(options), NullLogger.Instance, Token));
        var after = await DatabaseDescription.ReadPostgresAsync(options, Token);
        Assert.All(after.Migrations, state => Assert.Empty(state.Pending));
        Assert.Contains(after.Tables, table => table is { Schema: "server", Name: "primary_server" });
        Assert.Contains(after.Connections, connection => connection.Application == "FlowHub diagnostics");
        Assert.NotNull(after.PrimaryServer);
        Assert.StartsWith("PostgreSQL", after.Version, StringComparison.Ordinal);
        Assert.True(after.Bytes > 0);
    }

    private static DatabaseOptions LocalCopy(DatabaseOptions options) => new() { Provider = options.Provider, ConnectionString = options.ConnectionString };
}
