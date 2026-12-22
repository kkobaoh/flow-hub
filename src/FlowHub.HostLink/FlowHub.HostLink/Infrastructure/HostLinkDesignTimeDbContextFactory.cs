using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlowHub.HostLink.Infrastructure;

/// <summary>
/// マイグレーションを作るとき（dotnet ef）にだけ使う。マイグレーションは PostgreSQL 用だけ作るので、PostgreSQL として設定する。
/// DB にはつながない（つなぎ先は使わない）。
/// </summary>
internal sealed class HostLinkDesignTimeDbContextFactory : IDesignTimeDbContextFactory<HostLinkDbContext>
{
    public HostLinkDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<HostLinkDbContext>();
        builder.UseNpgsql(
            "Host=localhost;Database=flowhub",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", HostLinkDatabase.Schema));
        return new HostLinkDbContext(builder.Options);
    }
}
