using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261129110000_ManualCommandPermissions")]
public sealed class ManualCommandPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('manualMove'), ('manualStep'), ('manualCarrier')) a(name)
        WHERE r."Permission" = 'manual' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" = 'manual';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'manual' FROM identity.role_permissions
        WHERE "Permission" IN ('manualMove', 'manualStep', 'manualCarrier')
        GROUP BY "RoleId" HAVING COUNT(*) = 3 ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('manualMove', 'manualStep', 'manualCarrier');
        """);
}
