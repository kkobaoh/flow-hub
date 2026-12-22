using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlowHub.Equipment.Infrastructure;

/// <summary>
/// マイグレーションを作るとき（dotnet ef）にだけ使う。マイグレーションは PostgreSQL 用だけ作るので、PostgreSQL として設定する。
/// DB にはつながない（つなぎ先は使わない）。
/// </summary>
internal sealed class EquipmentDesignTimeDbContextFactory : IDesignTimeDbContextFactory<EquipmentDbContext>
{
    public EquipmentDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<EquipmentDbContext>();
        builder.UseNpgsql(
            "Host=localhost;Database=flowhub",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", EquipmentDatabase.Schema));
        return new EquipmentDbContext(builder.Options);
    }
}
