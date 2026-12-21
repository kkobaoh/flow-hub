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

    /// <summary>配車に頼んだ搬送（配車へ頼んでいなければ null：待たせている、頼まないまま終わった）。</summary>
    public long? TransportId { get; set; }

    /// <summary>返した答えの、待っているわけ。</summary>
    public string AnswerWaiting { get; set; } = string.Empty;

    public string Progress { get; set; } = string.Empty;

    public string Waiting { get; set; } = string.Empty;

    public bool Ended { get; set; }

    /// <summary>進み具合を最後に変えた時刻（UTC）。終わった頼みなら、終わった時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset ProgressAt { get; set; }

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

    /// <summary>レシピの名前（指定を受けた、の報告だけ）。</summary>
    public string? Recipe { get; set; }

    /// <summary>何番めの工程か（工程の進み具合の報告だけ）。</summary>
    public int? Step { get; set; }

    /// <summary>このシステムの搬送の番号（セルの中の搬送の様子の報告だけ）。</summary>
    public long? TransportId { get; set; }
}

/// <summary>
/// 上位から受けた、入庫の指定（コマンド ID ごと。セルとしての窓口：上位とつなぐインテグレーテッド）。入庫を待って覚えている指定も、使い終えた指定も残す
/// （同じコマンド ID の指定に、前の答えを返すため）。断った指定は、残さない。
/// </summary>
internal sealed class HostDesignationRow
{
    public string CommandId { get; set; } = string.Empty;

    public string WorkId { get; set; } = string.Empty;

    public string Recipe { get; set; } = string.Empty;

    public string Size { get; set; } = string.Empty;

    /// <summary>優先度（順位なしなら null）。</summary>
    public int? Priority { get; set; }

    /// <summary>受けたときに返した答え（<see cref="HostDesignationState"/> の名前）。</summary>
    public string Answered { get; set; } = string.Empty;

    /// <summary>今の様子（入庫を待っている、当てた、取り消した、入庫のときに当てられなかった）。</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>受けた時刻（UTC）。</summary>
    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>今の様子にした時刻（UTC）。使い終えた指定なら、使い終えた時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset StatusAt { get; set; }
}

/// <summary>前の起動のときの、ワークの搬送のモードの印（1行だけ。モードを変えて再起動したかを決めるため）。</summary>
internal sealed class HostWorkModeMarkRow
{
    /// <summary>いつも <see cref="OnlyId"/>。</summary>
    public int Id { get; set; }

    /// <summary>前の起動のときの、ワークの搬送のモードの印（<c>WorkModeMark</c> の DB に残す形）。</summary>
    public string Code { get; set; } = string.Empty;

    public const int OnlyId = 1;
}

/// <summary>最後に付けた報告の連番（1行だけ。報告がすべて届いて消えても、続きから付けるため）。</summary>
internal sealed class HostReportCounterRow
{
    /// <summary>いつも <see cref="OnlyId"/>。</summary>
    public int Id { get; set; }

    public long LastSequence { get; set; }

    public const int OnlyId = 1;
}

/// <summary>知らせを受けたことのある相手（装置かローダー。コネクテッド）。行がなければ、知らせをまだ一度も受けていない。</summary>
internal sealed class HostHeardEquipmentRow
{
    /// <summary>相手の種類（device、loader）。</summary>
    public string Kind { get; set; } = string.Empty;

    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>まだ使っていない「受け入れできる」の知らせを受けた時刻（UTC。知らせがなければ null）。</summary>
    public DateTimeOffset? AcceptingSince { get; set; }

    /// <summary>
    /// 受けたことのある知らせの種類（acceptance：「受け入れできる」だけ、work：ワークの知らせだけ、both：どちらも）。
    /// 装置では、種類ごとに、待たせるかを決める。
    /// </summary>
    public string HeardSignals { get; set; } = string.Empty;
}

/// <summary>相手が知らせてきたワーク（装置では「加工が終わった」、ローダーでは「入庫した」。コネクテッド）。</summary>
internal sealed class HostSignaledWorkRow
{
    public string Kind { get; set; } = string.Empty;

    public string SerialNumber { get; set; } = string.Empty;

    public string WorkId { get; set; } = string.Empty;

    /// <summary>知らせの順（相手ごとに、0 から）。</summary>
    public int Position { get; set; }
}

/// <summary>
/// 装置の加工の時間の実績1回（AGV が降ろし終えてから、「加工が終わった」まで。コネクテッド）。装置ごとに、直近の数回だけを残す。
/// </summary>
internal sealed class HostProcessRunRow
{
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>実績の順（装置ごとに、古いほうから 0）。</summary>
    public int Position { get; set; }

    public long StartedAtUtcTicks { get; set; }

    public long FinishedAtUtcTicks { get; set; }
}

/// <summary>
/// 装置から取りに来るまで待った実績1回（「加工が終わった」から、AGV が積み終えるまで。コネクテッド）。決めた日数だけ残す。
/// </summary>
internal sealed class HostPickupWaitRow
{
    public long Id { get; set; }

    public string SerialNumber { get; set; } = string.Empty;

    public long FinishedAtUtcTicks { get; set; }

    public long LoadedAtUtcTicks { get; set; }
}

/// <summary>受けた入れ物の頼み（コマンド ID ごと。消耗品のスタンダード）。ワークの頼み（<see cref="HostCommandRow"/>）とは、別の表に残す。</summary>
internal sealed class HostContainerCommandRow
{
    public string CommandId { get; set; } = string.Empty;

    public string ContainerId { get; set; } = string.Empty;

    /// <summary>入れ物の種類（プレートの種類）。</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>搬送先の種類（station、device）。</summary>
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

    /// <summary>進み具合を最後に変えた時刻（UTC）。終わった頼みなら、終わった時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset ProgressAt { get; set; }

    /// <summary>受けた時刻（UTC）。</summary>
    public DateTimeOffset AcceptedAt { get; set; }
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

    public DbSet<HostHeardEquipmentRow> HeardEquipment => Set<HostHeardEquipmentRow>();

    public DbSet<HostWorkModeMarkRow> WorkModeMarks => Set<HostWorkModeMarkRow>();

    public DbSet<HostSignaledWorkRow> SignaledWorks => Set<HostSignaledWorkRow>();

    public DbSet<HostProcessRunRow> ProcessRuns => Set<HostProcessRunRow>();

    public DbSet<HostPickupWaitRow> PickupWaits => Set<HostPickupWaitRow>();

    public DbSet<HostDesignationRow> Designations => Set<HostDesignationRow>();

    public DbSet<HostContainerCommandRow> ContainerCommands => Set<HostContainerCommandRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(HostLinkDatabase.Schema);

        modelBuilder.Entity<HostContainerCommandRow>(entity =>
        {
            entity.ToTable("container_commands");
            entity.HasKey(c => c.CommandId);
            entity.Property(c => c.CommandId).HasMaxLength(HostCommandId.MaxLength);
            entity.Property(c => c.ContainerId).HasMaxLength(NameLength);
            entity.Property(c => c.Kind).HasMaxLength(NameLength);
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

        modelBuilder.Entity<HostDesignationRow>(entity =>
        {
            entity.ToTable("designations");
            entity.HasKey(d => d.CommandId);
            entity.Property(d => d.CommandId).HasMaxLength(HostCommandId.MaxLength);
            entity.Property(d => d.WorkId).HasMaxLength(NameLength);
            entity.Property(d => d.Recipe).HasMaxLength(NameLength);
            entity.Property(d => d.Size).HasMaxLength(NameLength);
            entity.Property(d => d.Answered).HasMaxLength(CodeLength);
            entity.Property(d => d.Status).HasMaxLength(CodeLength);
        });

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
            entity.Property(r => r.Recipe).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<HostReportCounterRow>(entity =>
        {
            entity.ToTable("report_counters");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<HostWorkModeMarkRow>(entity =>
        {
            entity.ToTable("work_mode_marks");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id).ValueGeneratedNever();
            entity.Property(m => m.Code).HasMaxLength(CodeLength);
        });

        modelBuilder.Entity<HostHeardEquipmentRow>(entity =>
        {
            entity.ToTable("heard_equipment");
            entity.HasKey(e => new { e.Kind, e.SerialNumber });
            entity.Property(e => e.Kind).HasMaxLength(CodeLength);
            entity.Property(e => e.SerialNumber).HasMaxLength(NameLength);
            entity.Property(e => e.HeardSignals).HasMaxLength(CodeLength);
        });

        modelBuilder.Entity<HostSignaledWorkRow>(entity =>
        {
            entity.ToTable("signaled_works");
            entity.HasKey(w => new { w.Kind, w.SerialNumber, w.WorkId });
            entity.Property(w => w.Kind).HasMaxLength(CodeLength);
            entity.Property(w => w.SerialNumber).HasMaxLength(NameLength);
            entity.Property(w => w.WorkId).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<HostProcessRunRow>(entity =>
        {
            entity.ToTable("process_runs");
            entity.HasKey(r => new { r.SerialNumber, r.Position });
            entity.Property(r => r.SerialNumber).HasMaxLength(NameLength);
        });

        modelBuilder.Entity<HostPickupWaitRow>(entity =>
        {
            entity.ToTable("pickup_waits");
            entity.HasKey(w => w.Id);
            entity.Property(w => w.SerialNumber).HasMaxLength(NameLength);
            entity.HasIndex(w => w.LoadedAtUtcTicks);
            entity.HasIndex(w => new { w.SerialNumber, w.LoadedAtUtcTicks });
        });
    }
}
