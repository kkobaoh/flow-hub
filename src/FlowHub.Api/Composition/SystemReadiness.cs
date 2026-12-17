using FlowHub.Api.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FlowHub.Api.Composition;

/// <summary>
/// 受け付けられるか（<c>/health/ready</c>）の確かめ：起動の読み込みが済み、開いたコンテキストの DB にすべてつながるか
/// （docs/domain/system.md「死活監視の口」）。運転状態と、上位システムとの通信は問わない。
/// </summary>
/// <remarks>DB を確かめる時間は、外部との通信と同じく、呼び出す側（HealthChecks）の取り消しに従う。</remarks>
internal sealed class SystemReadiness(DatabaseOptions database) : IHealthCheck
{
    private volatile IReadOnlyList<string>? _schemas;

    /// <summary>起動の読み込みが済んだ。開いたコンテキストの DB（スキーマ名。SQLite ではファイル名）を覚える。</summary>
    public void MarkStarted(IReadOnlyList<string> schemas)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        _schemas = [.. schemas];
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (_schemas is not { } schemas)
        {
            return HealthCheckResult.Unhealthy("起動の読み込みが、まだ済んでいません。");
        }

        foreach (var schema in schemas)
        {
            if (!await CanConnectAsync(schema, cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy($"DB（{schema}）につながりません。");
            }
        }

        return HealthCheckResult.Healthy();
    }

    private async Task<bool> CanConnectAsync(string schema, CancellationToken cancellationToken)
    {
        var builder = new DbContextOptionsBuilder();
        Databases.Configure(builder, database, schema);
        using var context = new DbContext(builder.Options);
        return await context.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
    }
}
