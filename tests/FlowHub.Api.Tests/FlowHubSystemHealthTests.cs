using System.Net;
using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FlowHub.Api.Tests;

/// <summary>
/// 死活監視の口（<c>/health/live</c>・<c>/health/ready</c>）のテスト（docs/domain/system.md「死活監視の口」）。
/// </summary>
public sealed class FlowHubSystemHealthTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task 生きているかはログインなしで200とHealthyを返す()
    {
        var system = await StartAsync();
        var client = await ServeAsync(system);

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task 受け付けられるかは起動してDBにつながればログインなしで200とHealthyを返す()
    {
        var system = await StartAsync();
        var client = await ServeAsync(system);

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task 受け付けられるかは運転を停止していてもHealthy()
    {
        var system = await StartAsync();
        var client = await ServeAsync(system);

        Assert.False(system.Dispatching.IsRunning);
        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task 起動の読み込みが済む前は受け付けられない()
    {
        var readiness = new SystemReadiness(Database);

        var result = await readiness.CheckHealthAsync(new HealthCheckContext(), Token);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task 起動の読み込みが済んでもDBにつながらなければ受け付けられない()
    {
        // まだ作っていない DB（SQLite のファイルがない）は、つながらないものとして扱う
        var readiness = new SystemReadiness(new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = Path.Combine(_directory, "missing") });
        readiness.MarkStarted(["map"]);

        var result = await readiness.CheckHealthAsync(new HealthCheckContext(), Token);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task 起動の読み込みが済みDBにつながれば受け付けられる()
    {
        await StartAsync();
        var readiness = new SystemReadiness(Database);
        readiness.MarkStarted(["map", "traffic"]);

        var result = await readiness.CheckHealthAsync(new HealthCheckContext(), Token);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }
}
