using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using FlowHub.Identity.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Identity.Infrastructure;

/// <summary>利用者。</summary>
[Table("users")]
internal sealed class UserRow
{
    [Key]
    public required string Id { get; init; }
    public required string RoleId { get; init; }
    public string PasswordHash { get; set; } = string.Empty;
    public bool MustChangePassword { get; set; }
    public long? LastLoginTicks { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    public long LockGeneration { get; set; }

    /// <summary>本人が選んだ、画面の言語（0 はまだ選んでいない、1 は日本語、2 は英語）。</summary>
    public DisplayLanguage Language { get; set; }
    [ConcurrencyCheck]
    public long Version { get; set; }
}

/// <summary>サーバーに残したログイン。</summary>
[Table("sessions")]
[Index(nameof(UserId))]
internal sealed class SessionRow
{
    [Key]
    [MaxLength(32)]
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public long LastSeenTicks { get; set; }
}

/// <summary>ロール。</summary>
[Table("roles")]
[Index(nameof(Name), IsUnique = true)]
internal sealed class RoleRow
{
    [Key]
    public required string Id { get; init; }
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    public bool IdleTimeoutInitialized { get; set; }
    public long IdleTimeoutTicks { get; set; }
    public List<RolePermissionRow> Permissions { get; } = [];
}

/// <summary>ロールが持つパーミッション（1行に1つ）。</summary>
[Table("role_permissions")]
[PrimaryKey(nameof(RoleId), nameof(Permission))]
internal sealed class RolePermissionRow
{
    public required string RoleId { get; init; }
    public required string Permission { get; init; }
}

/// <summary>初期設定（最初の管理者の登録）が済んだしるし。行があれば済んでいる。</summary>
[Table("setup_completion")]
internal sealed class SetupCompletion
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }
}

/// <summary>初期設定のログインの失敗の数え方（1行だけ）。</summary>
[Table("setup_login")]
internal sealed class SetupLoginRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }
    public int Failures { get; set; }
    public long LockedUntilTicks { get; set; }
    [ConcurrencyCheck]
    public long Version { get; set; }
}

/// <summary>画面の操作の記録（だれが、いつ、何をしたか）。</summary>
[Table("operations")]
[Index(nameof(AtUtcTicks))]
[Index(nameof(UserId), nameof(Id))]
internal sealed class OperationRow
{
    [Key]
    public long Id { get; init; }
    public long AtUtcTicks { get; init; }
    public required string UserId { get; init; }
    public required string Operation { get; init; }
    public required string Target { get; init; }
    public required string Detail { get; init; }
    public bool Succeeded { get; init; }
    public required string Result { get; init; }
}

/// <summary>利用者とロールのコンテキストの DB。</summary>
internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    public DbSet<UserRow> Users => Set<UserRow>();
    public DbSet<RoleRow> Roles => Set<RoleRow>();
    public DbSet<SetupLoginRow> SetupLogin => Set<SetupLoginRow>();
    public DbSet<SetupCompletion> SetupCompletions => Set<SetupCompletion>();
    public DbSet<SessionRow> Sessions => Set<SessionRow>();
    public DbSet<OperationRow> Operations => Set<OperationRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(IdentityDatabase.Schema);
        var roles = modelBuilder.Entity<RoleRow>();
        var permissions = modelBuilder.Entity<RolePermissionRow>();
        roles.HasMany(r => r.Permissions).WithOne().HasForeignKey(p => p.RoleId);
        var login = modelBuilder.Entity<SetupLoginRow>();
        login.HasData(new SetupLoginRow { Id = 1 });
        var users = modelBuilder.Entity<UserRow>();
        var sessions = modelBuilder.Entity<SessionRow>();
        var completion = modelBuilder.Entity<SetupCompletion>();
    }
}
