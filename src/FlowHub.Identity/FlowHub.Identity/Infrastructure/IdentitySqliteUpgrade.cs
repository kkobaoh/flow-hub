using Microsoft.EntityFrameworkCore;

namespace FlowHub.Identity.Infrastructure;

/// <summary>
/// SQLite の開発用の DB を、今のモデルに合わせる。EnsureCreated は、すでにある DB にテーブルや列を足さないので、
/// 前の版で作った DB のファイルを、消さずに使い続けられるようにする（足りないテーブルと列を足し、パーミッションを細かく分けた版へ移す）。
/// どこまで移したかは、SQLite の user_version に残す。PostgreSQL は、マイグレーションで移す（ここは通らない）。
/// </summary>
internal static class IdentitySqliteUpgrade
{
    public static async Task ApplyAsync(IdentityDbContext context, CancellationToken cancellationToken)
    {
        // 足りないテーブルを足す（前の版で作った DB には、利用者とロールのテーブルがない）
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS users (Id TEXT NOT NULL PRIMARY KEY, RoleId TEXT NOT NULL, PasswordHash TEXT NOT NULL, MustChangePassword INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS setup_login (Id INTEGER NOT NULL PRIMARY KEY, Failures INTEGER NOT NULL, LockedUntilTicks INTEGER NOT NULL, Version INTEGER NOT NULL);
            INSERT OR IGNORE INTO setup_login (Id, Failures, LockedUntilTicks, Version) VALUES (1, 0, 0, 0);
            """, cancellationToken).ConfigureAwait(false);
        await using var upgrade = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS roles (Id TEXT NOT NULL PRIMARY KEY, Name TEXT NOT NULL, IsDefault INTEGER NOT NULL, IdleTimeoutTicks INTEGER NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_roles_Name ON roles (Name);
            CREATE TABLE IF NOT EXISTS role_permissions (RoleId TEXT NOT NULL REFERENCES roles(Id) ON DELETE CASCADE, Permission TEXT NOT NULL, PRIMARY KEY (RoleId, Permission));
            """, cancellationToken).ConfigureAwait(false);
        var columns = await context.Database.SqlQueryRaw<string>(
            """SELECT name AS Value FROM pragma_table_info('users')""")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var roleColumns = await context.Database.SqlQueryRaw<string>(
            """SELECT name AS Value FROM pragma_table_info('roles')""").ToListAsync(cancellationToken).ConfigureAwait(false);

        // 足りない列を足す
        if (!roleColumns.Contains("IdleTimeoutInitialized"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE roles ADD COLUMN IdleTimeoutInitialized INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
        }

        if (!columns.Contains("Version"))
        {
            await context.Database.ExecuteSqlRawAsync("""
                ALTER TABLE users ADD COLUMN Failures INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE users ADD COLUMN LockedUntilTicks INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE users ADD COLUMN Version INTEGER NOT NULL DEFAULT 0;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (!columns.Contains("LastLoginTicks"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN LastLoginTicks INTEGER NULL", cancellationToken).ConfigureAwait(false);
        }

        if (!columns.Contains("LockGeneration"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE users ADD COLUMN LockGeneration INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
        }

        // パーミッションを細かく分けた版へ、順に移す
        var versions = await context.Database.SqlQueryRaw<int>("PRAGMA user_version").ToListAsync(cancellationToken).ConfigureAwait(false);
        if (versions.Single() < 1)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH pages(name) AS (VALUES ('viewMap'), ('viewTransports'), ('viewDevices'), ('viewStation'), ('viewConsumables'), ('viewMapEdit'), ('viewAgvs'), ('viewConsumableConfig'), ('viewUsers'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission) SELECT roles.Id, pages.name FROM roles CROSS JOIN pages;
                PRAGMA user_version = 1;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 2)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('systemStart'), ('systemStop'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'operation';
                DELETE FROM role_permissions WHERE Permission = 'operation';
                PRAGMA user_version = 2;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 3)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('consumableShip'), ('consumableCorrect'), ('designate'), ('cancelDesignation'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'consumableOps';
                DELETE FROM role_permissions WHERE Permission = 'consumableOps';
                PRAGMA user_version = 3;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 4)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('stockCreate'), ('stockUpdate'), ('stockDelete'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'stockEdit';
                DELETE FROM role_permissions WHERE Permission = 'stockEdit';
                PRAGMA user_version = 4;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 5)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('manualMove'), ('manualStep'), ('manualCarrier'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'manual';
                DELETE FROM role_permissions WHERE Permission = 'manual';
                PRAGMA user_version = 5;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 6)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('alarmClear'), ('positionReset'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'recovery';
                DELETE FROM role_permissions WHERE Permission = 'recovery';
                PRAGMA user_version = 6;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 7)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('agvAdd'), ('agvEdit'), ('agvDelete'), ('agvAlign'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                PRAGMA user_version = 7;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 8)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('agvTypeAdd'), ('agvTypeEdit'), ('agvTypeDelete'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                PRAGMA user_version = 8;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 9)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('mapValidate'), ('carrierHeight'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                PRAGMA user_version = 9;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 10)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('mapEdit'), ('mapPublish'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                PRAGMA user_version = 10;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 11)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('processTypeAdd'), ('processTypeEdit'), ('processTypeDelete'), ('varietyAdd'), ('varietyEdit'), ('varietyDelete'), ('deviceAdd'), ('deviceEdit'), ('deviceDelete'), ('stationAdd'), ('stationEdit'), ('stationDelete'), ('arrivalAdd'), ('arrivalRemove'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                DELETE FROM role_permissions WHERE Permission = 'configure';
                PRAGMA user_version = 11;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 12)
        {
            await context.Database.ExecuteSqlRawAsync("""
                WITH actions(name) AS (VALUES ('kindEdit'), ('plateTypeAdd'), ('plateTypeEdit'), ('plateTypeDelete'))
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'processTypeEdit';
                DELETE FROM role_permissions WHERE Permission = 'processTypeEdit';
                PRAGMA user_version = 12;
                """, cancellationToken).ConfigureAwait(false);
        }

        if (versions.Single() < 13)
        {
            await context.Database.ExecuteSqlRawAsync("""
                INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                SELECT RoleId, 'stationSelection' FROM role_permissions WHERE Permission = 'stationEdit';
                PRAGMA user_version = 13;
                """, cancellationToken).ConfigureAwait(false);
        }

        await upgrade.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
