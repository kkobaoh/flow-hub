using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

/// <summary>ステーションの選び方の設定の権限を足す（ステーションの変更を持っていたロールに付ける）。</summary>
[DbContext(typeof(IdentityDbContext))]
[Migration("20261204100000_StationSelectionPermissions")]
public sealed class StationSelectionPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'stationSelection' FROM identity.role_permissions
        WHERE "Permission" = 'stationEdit' ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM identity.role_permissions WHERE "Permission" = 'stationSelection';
        """);
}
