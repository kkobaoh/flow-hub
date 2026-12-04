using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FlowHub.Identity.Infrastructure.Migrations;

/// <summary>加工の種類の変更をやめ、消耗品の種類の変更とプレートの種類の追加・変更・削除にする（加工の種類の変更を持っていたロールに付ける）。</summary>
[DbContext(typeof(IdentityDbContext))]
[Migration("20261204000000_KindAndPlateTypePermissions")]
public sealed class KindAndPlateTypePermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT r."RoleId", a.name FROM identity.role_permissions r
        CROSS JOIN (VALUES ('kindEdit'), ('plateTypeAdd'), ('plateTypeEdit'), ('plateTypeDelete')) a(name)
        WHERE r."Permission" = 'processTypeEdit' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" = 'processTypeEdit';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO identity.role_permissions ("RoleId", "Permission")
        SELECT "RoleId", 'processTypeEdit' FROM identity.role_permissions
        WHERE "Permission" = 'kindEdit' ON CONFLICT DO NOTHING;
        DELETE FROM identity.role_permissions WHERE "Permission" IN ('kindEdit', 'plateTypeAdd', 'plateTypeEdit', 'plateTypeDelete');
        """);
}
