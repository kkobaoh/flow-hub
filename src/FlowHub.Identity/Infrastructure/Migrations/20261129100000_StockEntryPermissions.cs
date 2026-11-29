using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261129100000_StockEntryPermissions")]
public sealed class StockEntryPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('stockCreate'), ('stockUpdate'), ('stockDelete')) a(name)
        WHERE r."Permission" = 'stockEdit' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" = 'stockEdit';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'stockEdit' FROM identity.role_permissions
        WHERE "Permission" IN ('stockCreate', 'stockUpdate', 'stockDelete')
        GROUP BY "RoleId" HAVING COUNT(*) = 3 ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('stockCreate', 'stockUpdate', 'stockDelete');
        """);
}
