using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlowHub.Works.Infrastructure;

/// <summary>
/// マイグレーションを作るとき（dotnet ef）にだけ使う。マイグレーションは PostgreSQL 用だけ作るので、PostgreSQL として設定する。
/// DB にはつながない（つなぎ先は使わない）。
/// </summary>
internal sealed class WorksDesignTimeDbContextFactory : IDesignTimeDbContextFactory<WorksDbContext>
{
    public WorksDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<WorksDbContext>();
        builder.UseNpgsql(
            "Host=localhost;Database=flowhub",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", WorksDatabase.Schema));
        return new WorksDbContext(builder.Options);
    }
}
