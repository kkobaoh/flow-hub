using Microsoft.EntityFrameworkCore;

namespace FlowHub.Identity.Infrastructure;

/// <summary>利用者。</summary>
internal sealed class UserRow
{
    public required string Id { get; init; }
    public required string RoleId { get; init; }
    public string PasswordHash { get; set; } = string.Empty;
    public bool MustChangePassword { get; set; }
    public long? LastLoginTicks { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    public long LockGeneration { get; set; }
    public long Version { get; set; }
}

/// <summary>サーバーに残したログイン。</summary>
internal sealed class SessionRow
{
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public long LastSeenTicks { get; set; }
}

/// <summary>ロール。</summary>
internal sealed class RoleRow
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    public bool IdleTimeoutInitialized { get; set; }
    public long IdleTimeoutTicks { get; set; }
    public List<RolePermissionRow> Permissions { get; } = [];
}

/// <summary>ロールが持つパーミッション（1行に1つ）。</summary>
internal sealed class RolePermissionRow
{
    public required string RoleId { get; init; }
    public required string Permission { get; init; }
}

/// <summary>初期設定（最初の管理者の登録）が済んだしるし。行があれば済んでいる。</summary>
internal sealed class SetupCompletion
{
    public int Id { get; set; }
}

/// <summary>初期設定のログインの失敗の数え方（1行だけ）。</summary>
internal sealed class SetupLoginRow
{
    public int Id { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    public long Version { get; set; }
}

/// <summary>利用者とロールのコンテキストの DB。</summary>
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
