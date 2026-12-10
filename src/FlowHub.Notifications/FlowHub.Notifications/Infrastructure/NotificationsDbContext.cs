using Microsoft.EntityFrameworkCore;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Infrastructure;

/// <summary>残している知らせ。</summary>
internal sealed class NoticeRow
{
    public long Sequence { get; set; }

    /// <summary>知らせた時刻（UTC）。</summary>
    public DateTimeOffset At { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? RequiredPermission { get; set; }
    public string Detail { get; set; } = string.Empty;
}

/// <summary>見る人ごとの、どこまで見たか。</summary>
internal sealed class SeenMarkRow
{
    /// <summary>見る人（利用者の ID）。</summary>
    public string Reader { get; set; } = string.Empty;

    /// <summary>どこまで見たか（メッセージの番号）。</summary>
    public long UpTo { get; set; }
}

/// <summary>
/// 知らせの DB。スキーマは <see cref="NotificationsDatabase.Schema"/>。
/// </summary>
internal sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public DbSet<NoticeRow> Notices => Set<NoticeRow>();

    public DbSet<SeenMarkRow> SeenMarks => Set<SeenMarkRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(NotificationsDatabase.Schema);

        modelBuilder.Entity<NoticeRow>(entity =>
        {
            entity.ToTable("notices");
            entity.HasKey(n => n.Sequence);
            entity.Property(n => n.Sequence).ValueGeneratedNever();
            entity.Property(n => n.Title).HasMaxLength(Notice.MaxTitleLength);
            entity.Property(n => n.Detail).HasMaxLength(Notice.MaxDetailLength);
        });

        modelBuilder.Entity<SeenMarkRow>(entity =>
        {
            entity.ToTable("seen_marks");
            entity.HasKey(s => s.Reader);
        });
    }
}
