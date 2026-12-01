using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261130040000_MapEditAndPublishPermissions")]
public sealed class MapEditAndPublishPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('mapEdit'), ('mapPublish')) a(name)
        WHERE r."Permission" = 'configure' ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM identity.role_permissions r WHERE r."Permission" = 'configure'
        AND (SELECT COUNT(*) FROM identity.role_permissions a WHERE a."RoleId" = r."RoleId"
             AND a."Permission" IN ('mapEdit', 'mapPublish')) < 2;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('mapEdit', 'mapPublish');
        """);
}
