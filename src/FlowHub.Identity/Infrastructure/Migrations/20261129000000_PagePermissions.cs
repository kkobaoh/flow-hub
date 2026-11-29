using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

[DbContext(typeof(IdentityDbContext))]
[Migration("20261129000000_PagePermissions")]
public sealed class PagePermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."Id", p.name FROM identity.roles r CROSS JOIN
        (VALUES ('viewMap'), ('viewTransports'), ('viewDevices'), ('viewStation'), ('viewConsumables'), ('viewMapEdit'), ('viewAgvs'), ('viewConsumableConfig'), ('viewUsers')) p(name)
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('viewMap', 'viewTransports', 'viewDevices', 'viewStation', 'viewConsumables', 'viewMapEdit', 'viewAgvs', 'viewConsumableConfig', 'viewUsers');
        """);
}
