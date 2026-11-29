using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261129090000_ConsumableOperationPermissions")]
public sealed class ConsumableOperationPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('consumableShip'), ('consumableCorrect'), ('designate'), ('cancelDesignation')) a(name)
        WHERE r."Permission" = 'consumableOps' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" = 'consumableOps';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'consumableOps' FROM identity.role_permissions
        WHERE "Permission" IN ('consumableShip', 'consumableCorrect', 'designate', 'cancelDesignation')
        GROUP BY "RoleId" HAVING COUNT(*) = 4 ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('consumableShip', 'consumableCorrect', 'designate', 'cancelDesignation');
        """);
}
