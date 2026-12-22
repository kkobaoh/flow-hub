using FlowHub.Api.Database;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace FlowHub.Api.Composition;

/// <summary>
/// 死活監視の口（docs/domain/system.md「死活監視の口」）。ASP.NET の標準の HealthChecks を使う。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>GET /health/live</c>：プロセスが生きていて、HTTP に答えられるか。何も確かめない。</item>
/// <item><c>GET /health/ready</c>：起動の読み込みが済み、開いたコンテキストの DB にすべてつながるか（<see cref="SystemReadiness"/>）。</item>
/// </list>
/// 答えは 200（<c>Healthy</c>）か 503（<c>Unhealthy</c>）の1語だけ。監視の道具が読めるよう、ログインなしで読める（中身を最小限にしている）。
/// </remarks>
internal static class HealthEndpoints
{
    private const string ReadyTag = "ready";

    /// <summary>死活監視の口のサービスを登録する（<c>app.Build()</c> の前に呼ぶ）。</summary>
    public static void AddServices(IServiceCollection services, DatabaseOptions database)
    {
        services.AddSingleton(new SystemReadiness(database));
        services.AddHealthChecks().AddCheck<SystemReadiness>("ready", tags: [ReadyTag]);
    }

    /// <summary>死活監視の口を開き、起動の読み込みが済んだことを知らせる。</summary>
    /// <param name="openedSchemas">起動のときに開いたコンテキストの DB。</param>
    public static void Map(WebApplication app, IReadOnlyList<string> openedSchemas)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) }).AllowAnonymous();
        app.Services.GetRequiredService<SystemReadiness>().MarkStarted(openedSchemas);
    }

    /// <summary>死活監視の口へのリクエストか。</summary>
    public static bool IsHealthCheck(HttpRequest request) => request.Path.StartsWithSegments("/health", StringComparison.Ordinal);
}
