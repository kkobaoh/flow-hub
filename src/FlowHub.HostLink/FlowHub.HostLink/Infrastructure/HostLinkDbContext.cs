using FlowHub.HostLink.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Infrastructure;

/// <summary>受けた頼み（コマンド ID ごと）。</summary>
internal sealed class HostCommandRow
{
    public string CommandId { get; set; } = string.Empty;

    /// <summary>運ぶワークの ID（頼みのときの ID）。</summary>
    public string WorkId { get; set; } = string.Empty;

    /// <summary>運ぶワークの、変わらない内部の番号。</summary>
    public long WorkNumber { get; set; }

    /// <summary>搬送先の種類（device、loader）。</summary>
    public string DestinationKind { get; set; } = string.Empty;

    public string DestinationSerial { get; set; } = string.Empty;

    /// <summary>頼みに添えた搬送元の種類（添えていなければ null）。</summary>
    public string? RequestedSourceKind { get; set; }

    public string? RequestedSourceSerial { get; set; }

    /// <summary>頼みに添えた優先度（添えていなければ null＝順位なし）。</summary>
    public int? Priority { get; set; }

    /// <summary>頼みに添えた必要時刻（添えていなければ null）。</summary>
    public DateTimeOffset? NeededBy { get; set; }

    /// <summary>搬送元の種類（頼みを受けたときの所在から決めたもの）。</summary>
    public string SourceKind { get; set; } = string.Empty;

    public string SourceSerial { get; set; } = string.Empty;

    /// <summary>配車に頼んだ搬送。</summary>
    public long TransportId { get; set; }

    /// <summary>返した答えの、待っているわけ。</summary>
    public string AnswerWaiting { get; set; } = string.Empty;

    public string Progress { get; set; } = string.Empty;

    public string Waiting { get; set; } = string.Empty;

    public bool Ended { get; set; }

    /// <summary>受けた時刻（UTC）。</summary>
    public DateTimeOffset AcceptedAt { get; set; }
}

/// <summary>上位へ届く前の報告。中身は、種類（<see cref="Kind"/>）ごとに、要る列だけを使う。</summary>
internal sealed class HostReportRow
{
    public long Sequence { get; set; }

    /// <summary>報告を作った時刻（UTC）。</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>中身の種類（progress、location、idMismatch、alarm、operation）。</summary>
    public string Kind { get; set; } = string.Empty;

    public string? CommandId { get; set; }

    public string? WorkId { get; set; }

    /// <summary>進み具合、警報の種類、運転状態（種類ごとの enum の名前）。</summary>
    public string? Code { get; set; }

    /// <summary>待っているわけ。</summary>
    public string? Waiting { get; set; }

    public string? BeforeKind { get; set; }

    public string? BeforeSerial { get; set; }

    public string? AfterKind { get; set; }

    public string? AfterSerial { get; set; }

    /// <summary>ID の照合で、届いた ID。</summary>
    public string? ReportedWorkId { get; set; }

    public string? Detail { get; set; }
}

/// <summary>最後に付けた報告の連番（1行だけ。報告がすべて届いて消えても、続きから付けるため）。</summary>
internal sealed class HostReportCounterRow
{
    /// <summary>いつも <see cref="OnlyId"/>。</summary>
    public int Id { get; set; }

    public long LastSequence { get; set; }

    public const int OnlyId = 1;
}

/// <summary>
/// 上位との連携の DB。スキーマは <see cref="HostLinkDatabase.Schema"/>。
/// </summary>
internal sealed class HostLinkDbContext(DbContextOptions<HostLinkDbContext> options) : DbContext(options)
{
    /// <summary>シリアルナンバーとワークの ID の長さの上限（ワークの管理の DB と同じ）。</summary>
    private const int NameLength = 100;

    private const int CodeLength = 40;

    /// <summary>警報のくわしいわけの長さの上限。</summary>
    public const int DetailLength = 1000;

    public DbSet<HostCommandRow> Commands => Set<HostCommandRow>();

    public DbSet<HostReportRow> Reports => Set<HostReportRow>();

    public DbSet<HostReportCounterRow> ReportCounters => Set<HostReportCounterRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(HostLinkDatabase.Schema);

        modelBuilder.Entity<HostCommandRow>(entity =>
        {
            entity.ToTable("commands");
            entity.HasKey(c => c.CommandId);
            entity.Property(c => c.CommandId).HasMaxLength(HostCommandId.MaxLength);
            entity.Property(c => c.WorkId).HasMaxLength(NameLength);
            entity.Property(c => c.DestinationKind).HasMaxLength(CodeLength);
            entity.Property(c => c.DestinationSerial).HasMaxLength(NameLength);
            entity.Property(c => c.RequestedSourceKind).HasMaxLength(CodeLength);
            entity.Property(c => c.RequestedSourceSerial).HasMaxLength(NameLength);
            entity.Property(c => c.SourceKind).HasMaxLength(CodeLength);
            entity.Property(c => c.SourceSerial).HasMaxLength(NameLength);
            entity.Property(c => c.AnswerWaiting).HasMaxLength(CodeLength);
            entity.Property(c => c.Progress).HasMaxLength(CodeLength);
            entity.Property(c => c.Waiting).HasMaxLength(CodeLength);
        });

        modelBuilder.Entity<HostReportRow>(entity =>
        {
            entity.ToTable("reports");
            entity.HasKey(r => r.Sequence);
            entity.Property(r => r.Sequence).ValueGeneratedNever();
            entity.Property(r => r.Kind).HasMaxLength(CodeLength);
            entity.Property(r => r.CommandId).HasMaxLength(HostCommandId.MaxLength);
            entity.Property(r => r.WorkId).HasMaxLength(NameLength);
            entity.Property(r => r.Code).HasMaxLength(CodeLength);
            entity.Property(r => r.Waiting).HasMaxLength(CodeLength);
            entity.Property(r => r.BeforeKind).HasMaxLength(CodeLength);
            entity.Property(r => r.BeforeSerial).HasMaxLength(NameLength);
            entity.Property(r => r.AfterKind).HasMaxLength(CodeLength);
            entity.Property(r => r.AfterSerial).HasMaxLength(NameLength);
            entity.Property(r => r.ReportedWorkId).HasMaxLength(NameLength);
            entity.Property(r => r.Detail).HasMaxLength(DetailLength);
        });

        modelBuilder.Entity<HostReportCounterRow>(entity =>
        {
            entity.ToTable("report_counters");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
        });
    }
}
