using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261201000000_ConfigurationPermissions")]
public sealed class ConfigurationPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('processTypeAdd'), ('processTypeEdit'), ('processTypeDelete'), ('varietyAdd'), ('varietyEdit'), ('varietyDelete'), ('deviceAdd'), ('deviceEdit'), ('deviceDelete'), ('stationAdd'), ('stationEdit'), ('stationDelete'), ('arrivalAdd'), ('arrivalRemove')) a(name)
        WHERE r."Permission" = 'configure' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" = 'configure';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'configure' FROM identity.role_permissions
        WHERE "Permission" IN ('processTypeAdd', 'processTypeEdit', 'processTypeDelete', 'varietyAdd', 'varietyEdit', 'varietyDelete', 'deviceAdd', 'deviceEdit', 'deviceDelete', 'stationAdd', 'stationEdit', 'stationDelete', 'arrivalAdd', 'arrivalRemove')
        GROUP BY "RoleId" HAVING COUNT(*) = 14 ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('processTypeAdd', 'processTypeEdit', 'processTypeDelete', 'varietyAdd', 'varietyEdit', 'varietyDelete', 'deviceAdd', 'deviceEdit', 'deviceDelete', 'stationAdd', 'stationEdit', 'stationDelete', 'arrivalAdd', 'arrivalRemove');
        """);
}
