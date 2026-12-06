using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using FlowHub.Identity.Application;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Infrastructure;

internal sealed class SetupCompletion
{
    public int Id { get; set; }
}

internal sealed class SetupLoginRow
{
    public int Id { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    public long Version { get; set; }
}

internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<UserRow> Users => Set<UserRow>();
    public DbSet<RoleRow> Roles => Set<RoleRow>();
    public DbSet<SetupLoginRow> SetupLogin => Set<SetupLoginRow>();
    public DbSet<SetupCompletion> SetupCompletions => Set<SetupCompletion>();
    public DbSet<SessionRow> Sessions => Set<SessionRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(IdentityDatabase.Schema);
        var roles = modelBuilder.Entity<RoleRow>();
        roles.ToTable("roles");
        roles.HasKey(r => r.Id);
        roles.HasIndex(r => r.Name).IsUnique();
        var permissions = modelBuilder.Entity<RolePermissionRow>();
        permissions.ToTable("role_permissions");
        permissions.HasKey(p => new { p.RoleId, p.Permission });
        roles.HasMany(r => r.Permissions).WithOne().HasForeignKey(p => p.RoleId);
        var login = modelBuilder.Entity<SetupLoginRow>();
        login.ToTable("setup_login");
        login.HasKey(row => row.Id);
        login.Property(row => row.Id).ValueGeneratedNever();
        login.Property(row => row.Version).IsConcurrencyToken();
        login.HasData(new SetupLoginRow { Id = 1 });
        var users = modelBuilder.Entity<UserRow>();
        users.ToTable("users");
        users.HasKey(row => row.Id);
        users.Property(row => row.Version).IsConcurrencyToken();
        var sessions = modelBuilder.Entity<SessionRow>();
        sessions.ToTable("sessions");
        sessions.HasKey(row => row.Id);
        sessions.Property(row => row.Id).HasMaxLength(32);
        sessions.HasIndex(row => row.UserId);
        var completion = modelBuilder.Entity<SetupCompletion>();
        completion.ToTable("setup_completion");
        completion.HasKey(row => row.Id);
        completion.Property(row => row.Id).ValueGeneratedNever();
    }
}

internal sealed class IdentityDesignTimeDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        builder.UseNpgsql("Host=localhost;Database=flowhub",
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", IdentityDatabase.Schema));
        return new IdentityDbContext(builder.Options);
    }
}

public static class IdentityDatabase
{
    public const string Schema = "identity";

    public static IUserLogins OpenUserLogins(Action<DbContextOptionsBuilder> configure)
        => new UserLoginService(new DbIdentityStore(Options(configure)));

    public static IRoleDirectory OpenRoles(Action<DbContextOptionsBuilder> configure)
        => new RoleDirectoryService(new DbIdentityStore(Options(configure)));

    private static DbContextOptions<IdentityDbContext> Options(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<IdentityDbContext>();
        configure(builder);
        return builder.Options;
    }

    public static Task<IFirstAdministrator> OpenAsync(Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize, CancellationToken cancellationToken)
        => OpenAsync(configure, initialize, null, cancellationToken);

    public static async Task<IFirstAdministrator> OpenAsync(Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize, TimeSpan? administratorIdleTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);
        var options = Options(configure);
        await using var context = new IdentityDbContext(options);
        await initialize(context, cancellationToken).ConfigureAwait(false);
        if (context.Database.IsSqlite())
        {
            // EnsureCreated は既存の開発用 DB にテーブルを追加しない。CN-17b/c の DB を更新する。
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
            if (!roleColumns.Contains("IdleTimeoutInitialized"))
                await context.Database.ExecuteSqlRawAsync("ALTER TABLE roles ADD COLUMN IdleTimeoutInitialized INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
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
            var versions = await context.Database.SqlQueryRaw<int>("PRAGMA user_version").ToListAsync(cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 1)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH pages(name) AS (VALUES ('viewMap'), ('viewTransports'), ('viewDevices'), ('viewStation'), ('viewConsumables'), ('viewMapEdit'), ('viewAgvs'), ('viewConsumableConfig'), ('viewUsers'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission) SELECT roles.Id, pages.name FROM roles CROSS JOIN pages;
                    PRAGMA user_version = 1;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 2)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('systemStart'), ('systemStop'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'operation';
                    DELETE FROM role_permissions WHERE Permission = 'operation';
                    PRAGMA user_version = 2;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 3)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('consumableShip'), ('consumableCorrect'), ('designate'), ('cancelDesignation'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'consumableOps';
                    DELETE FROM role_permissions WHERE Permission = 'consumableOps';
                    PRAGMA user_version = 3;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 4)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('stockCreate'), ('stockUpdate'), ('stockDelete'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'stockEdit';
                    DELETE FROM role_permissions WHERE Permission = 'stockEdit';
                    PRAGMA user_version = 4;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 5)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('manualMove'), ('manualStep'), ('manualCarrier'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'manual';
                    DELETE FROM role_permissions WHERE Permission = 'manual';
                    PRAGMA user_version = 5;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 6)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('alarmClear'), ('positionReset'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'recovery';
                    DELETE FROM role_permissions WHERE Permission = 'recovery';
                    PRAGMA user_version = 6;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 7)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('agvAdd'), ('agvEdit'), ('agvDelete'), ('agvAlign'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                    PRAGMA user_version = 7;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 8)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('agvTypeAdd'), ('agvTypeEdit'), ('agvTypeDelete'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                    PRAGMA user_version = 8;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 9)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('mapValidate'), ('carrierHeight'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                    PRAGMA user_version = 9;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 10)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('mapEdit'), ('mapPublish'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                    PRAGMA user_version = 10;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 11)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('processTypeAdd'), ('processTypeEdit'), ('processTypeDelete'), ('varietyAdd'), ('varietyEdit'), ('varietyDelete'), ('deviceAdd'), ('deviceEdit'), ('deviceDelete'), ('stationAdd'), ('stationEdit'), ('stationDelete'), ('arrivalAdd'), ('arrivalRemove'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'configure';
                    DELETE FROM role_permissions WHERE Permission = 'configure';
                    PRAGMA user_version = 11;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 12)
                await context.Database.ExecuteSqlRawAsync("""
                    WITH actions(name) AS (VALUES ('kindEdit'), ('plateTypeAdd'), ('plateTypeEdit'), ('plateTypeDelete'))
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, name FROM role_permissions CROSS JOIN actions WHERE Permission = 'processTypeEdit';
                    DELETE FROM role_permissions WHERE Permission = 'processTypeEdit';
                    PRAGMA user_version = 12;
                    """, cancellationToken).ConfigureAwait(false);
            if (versions.Single() < 13)
                await context.Database.ExecuteSqlRawAsync("""
                    INSERT OR IGNORE INTO role_permissions (RoleId, Permission)
                    SELECT RoleId, 'stationSelection' FROM role_permissions WHERE Permission = 'stationEdit';
                    PRAGMA user_version = 13;
                    """, cancellationToken).ConfigureAwait(false);
            await upgrade.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        await InitializeRolesAsync(context, cancellationToken).ConfigureAwait(false);
        var adminId = Domain.InitialRoles.Administrator.Id;
        var initialTimeout = administratorIdleTimeout ?? Domain.InitialRoles.Administrator.IdleTimeout;
        await context.Roles.Where(r => r.Id == adminId && !r.IdleTimeoutInitialized).ExecuteUpdateAsync(update =>
            update.SetProperty(r => r.IdleTimeoutInitialized, true).SetProperty(r => r.IdleTimeoutTicks, initialTimeout.Ticks), cancellationToken).ConfigureAwait(false);
        return new FirstAdministratorService(new DbIdentityStore(options));
    }

    /// <summary>ロールがまだなければ、初期のロールを入れる。</summary>
    internal static async Task InitializeRolesAsync(IdentityDbContext db, CancellationToken token)
    {
        if (await db.Roles.AnyAsync(token).ConfigureAwait(false)) return;
        foreach (var role in new[] { Domain.InitialRoles.Viewer, Domain.InitialRoles.Operator, Domain.InitialRoles.Maintainer, Domain.InitialRoles.Administrator })
        {
            var row = new RoleRow { Id = role.Id, Name = role.Name, IsDefault = role.IsDefault, IdleTimeoutTicks = role.IdleTimeout.Ticks };
            foreach (var permission in role.Permissions)
            {
                row.Permissions.Add(new RolePermissionRow { RoleId = role.Id, Permission = Domain.PermissionNames.Name(permission) });
            }

            db.Roles.Add(row);
        }

        try
        {
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // 別プロセスが先に初期化をコミットした場合だけ、その状態を使う
            if (!await db.Roles.AnyAsync(r => r.Id == Domain.InitialRoles.Administrator.Id, token).ConfigureAwait(false)) throw;
        }
    }
}
