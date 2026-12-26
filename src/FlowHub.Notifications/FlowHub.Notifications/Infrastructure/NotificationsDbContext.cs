using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Notifications.Infrastructure;

/// <summary>残している知らせ。</summary>
[Table("notices")]
internal sealed class NoticeRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long Sequence { get; set; }

    /// <summary>知らせた時刻（UTC）。</summary>
    public DateTimeOffset At { get; set; }

    [MaxLength(Notice.MaxTitleLength)]
    public string Title { get; set; } = string.Empty;

    /// <summary>英語の見出し。</summary>
    [MaxLength(Notice.MaxTitleLength)]
    public string TitleEnglish { get; set; } = string.Empty;

    public string? RequiredPermission { get; set; }

    /// <summary>待ちの知らせか（そうでなければ、起きたこと）。残す件数は、この種類ごとに数える。</summary>
    public bool Waiting { get; set; }

    [MaxLength(Notice.MaxDetailLength)]
    public string Detail { get; set; } = string.Empty;

    /// <summary>英語の中身。</summary>
    [MaxLength(Notice.MaxDetailLength)]
    public string DetailEnglish { get; set; } = string.Empty;
}

/// <summary>見る人ごとの、どこまで見たか。</summary>
[Table("seen_marks")]
internal sealed class SeenMarkRow
{
    /// <summary>見る人（利用者の ID）。</summary>
    [Key]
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
    }
}
