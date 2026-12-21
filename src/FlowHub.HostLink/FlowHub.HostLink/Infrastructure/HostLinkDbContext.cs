using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using FlowHub.HostLink.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Infrastructure;

/// <summary>受けた頼み（コマンド ID ごと）。</summary>
[Table("commands")]
internal sealed class HostCommandRow
{
    [Key]
    [MaxLength(HostCommandId.MaxLength)]
    public string CommandId { get; set; } = string.Empty;

    /// <summary>運ぶワークの ID（頼みのときの ID）。</summary>
    [MaxLength(HostLinkDbContext.NameLength)]
    public string WorkId { get; set; } = string.Empty;

    /// <summary>運ぶワークの、変わらない内部の番号。</summary>
    public long WorkNumber { get; set; }

    /// <summary>搬送先の種類（device、loader）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string DestinationKind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string DestinationSerial { get; set; } = string.Empty;

    /// <summary>頼みに添えた搬送元の種類（添えていなければ null）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? RequestedSourceKind { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string? RequestedSourceSerial { get; set; }

    /// <summary>頼みに添えた優先度（添えていなければ null＝順位なし）。</summary>
    public int? Priority { get; set; }

    /// <summary>頼みに添えた必要時刻（添えていなければ null）。</summary>
    public DateTimeOffset? NeededBy { get; set; }

    /// <summary>搬送元の種類（頼みを受けたときの所在から決めたもの）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string SourceKind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string SourceSerial { get; set; } = string.Empty;

    /// <summary>配車に頼んだ搬送（配車へ頼んでいなければ null：待たせている、頼まないまま終わった）。</summary>
    public long? TransportId { get; set; }

    /// <summary>返した答えの、待っているわけ。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string AnswerWaiting { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Progress { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Waiting { get; set; } = string.Empty;

    public bool Ended { get; set; }

    /// <summary>進み具合を最後に変えた時刻（UTC）。終わった頼みなら、終わった時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset ProgressAt { get; set; }

    /// <summary>受けた時刻（UTC）。</summary>
    public DateTimeOffset AcceptedAt { get; set; }
}

/// <summary>上位へ届く前の報告。中身は、種類（<see cref="Kind"/>）ごとに、要る列だけを使う。</summary>
[Table("reports")]
internal sealed class HostReportRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long Sequence { get; set; }

    /// <summary>報告を作った時刻（UTC）。</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>中身の種類（progress、location、idMismatch、alarm、operation）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Kind { get; set; } = string.Empty;

    [MaxLength(HostCommandId.MaxLength)]
    public string? CommandId { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string? WorkId { get; set; }

    /// <summary>進み具合、警報の種類、運転状態（種類ごとの enum の名前）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? Code { get; set; }

    /// <summary>待っているわけ。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? Waiting { get; set; }

    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? BeforeKind { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string? BeforeSerial { get; set; }

    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? AfterKind { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string? AfterSerial { get; set; }

    /// <summary>ID の照合で、届いた ID。</summary>
    [MaxLength(HostLinkDbContext.NameLength)]
    public string? ReportedWorkId { get; set; }

    [MaxLength(HostLinkDbContext.DetailLength)]
    public string? Detail { get; set; }

    /// <summary>レシピの名前（指定を受けた、の報告だけ）。</summary>
    [MaxLength(HostLinkDbContext.NameLength)]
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
[Table("designations")]
internal sealed class HostDesignationRow
{
    [Key]
    [MaxLength(HostCommandId.MaxLength)]
    public string CommandId { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string WorkId { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string Recipe { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string Size { get; set; } = string.Empty;

    /// <summary>優先度（順位なしなら null）。</summary>
    public int? Priority { get; set; }

    /// <summary>受けたときに返した答え（<see cref="HostDesignationState"/> の名前）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Answered { get; set; } = string.Empty;

    /// <summary>今の様子（入庫を待っている、当てた、取り消した、入庫のときに当てられなかった）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Status { get; set; } = string.Empty;

    /// <summary>受けた時刻（UTC）。</summary>
    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>今の様子にした時刻（UTC）。使い終えた指定なら、使い終えた時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset StatusAt { get; set; }
}

/// <summary>前の起動のときの、ワークの搬送のモードの印（1行だけ。モードを変えて再起動したかを決めるため）。</summary>
[Table("work_mode_marks")]
internal sealed class HostWorkModeMarkRow
{
    /// <summary>いつも <see cref="OnlyId"/>。</summary>
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>前の起動のときの、ワークの搬送のモードの印（<c>WorkModeMark</c> の DB に残す形）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Code { get; set; } = string.Empty;

    public const int OnlyId = 1;
}

/// <summary>最後に付けた報告の連番（1行だけ。報告がすべて届いて消えても、続きから付けるため）。</summary>
[Table("report_counters")]
internal sealed class HostReportCounterRow
{
    /// <summary>いつも <see cref="OnlyId"/>。</summary>
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    public long LastSequence { get; set; }

    public const int OnlyId = 1;
}

/// <summary>知らせを受けたことのある相手（装置かローダー。コネクテッド）。行がなければ、知らせをまだ一度も受けていない。</summary>
[Table("heard_equipment")]
[PrimaryKey(nameof(Kind), nameof(SerialNumber))]
internal sealed class HostHeardEquipmentRow
{
    /// <summary>相手の種類（device、loader）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Kind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>まだ使っていない「受け入れできる」の知らせを受けた時刻（UTC。知らせがなければ null）。</summary>
    public DateTimeOffset? AcceptingSince { get; set; }

    /// <summary>
    /// 受けたことのある知らせの種類（acceptance：「受け入れできる」だけ、work：ワークの知らせだけ、both：どちらも）。
    /// 装置では、種類ごとに、待たせるかを決める。
    /// </summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string HeardSignals { get; set; } = string.Empty;
}

/// <summary>相手が知らせてきたワーク（装置では「加工が終わった」、ローダーでは「入庫した」。コネクテッド）。</summary>
[Table("signaled_works")]
[PrimaryKey(nameof(Kind), nameof(SerialNumber), nameof(WorkId))]
internal sealed class HostSignaledWorkRow
{
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Kind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string SerialNumber { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string WorkId { get; set; } = string.Empty;

    /// <summary>知らせの順（相手ごとに、0 から）。</summary>
    public int Position { get; set; }
}

/// <summary>
/// 装置の加工の時間の実績1回（AGV が降ろし終えてから、「加工が終わった」まで。コネクテッド）。装置ごとに、直近の数回だけを残す。
/// </summary>
[Table("process_runs")]
[PrimaryKey(nameof(SerialNumber), nameof(Position))]
internal sealed class HostProcessRunRow
{
    [MaxLength(HostLinkDbContext.NameLength)]
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>実績の順（装置ごとに、古いほうから 0）。</summary>
    public int Position { get; set; }

    public long StartedAtUtcTicks { get; set; }

    public long FinishedAtUtcTicks { get; set; }
}

/// <summary>
/// 装置から取りに来るまで待った実績1回（「加工が終わった」から、AGV が積み終えるまで。コネクテッド）。決めた日数だけ残す。
/// </summary>
[Table("pickup_waits")]
[Index(nameof(LoadedAtUtcTicks))]
[Index(nameof(SerialNumber), nameof(LoadedAtUtcTicks))]
internal sealed class HostPickupWaitRow
{
    [Key]
    public long Id { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string SerialNumber { get; set; } = string.Empty;

    public long FinishedAtUtcTicks { get; set; }

    public long LoadedAtUtcTicks { get; set; }
}

/// <summary>受けた入れ物の頼み（コマンド ID ごと。消耗品のスタンダード）。ワークの頼み（<see cref="HostCommandRow"/>）とは、別の表に残す。</summary>
[Table("container_commands")]
internal sealed class HostContainerCommandRow
{
    [Key]
    [MaxLength(HostCommandId.MaxLength)]
    public string CommandId { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string ContainerId { get; set; } = string.Empty;

    /// <summary>入れ物の種類（プレートの種類）。</summary>
    [MaxLength(HostLinkDbContext.NameLength)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>搬送先の種類（station、device）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string DestinationKind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string DestinationSerial { get; set; } = string.Empty;

    /// <summary>頼みに添えた搬送元の種類（添えていなければ null）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string? RequestedSourceKind { get; set; }

    [MaxLength(HostLinkDbContext.NameLength)]
    public string? RequestedSourceSerial { get; set; }

    /// <summary>頼みに添えた優先度（添えていなければ null＝順位なし）。</summary>
    public int? Priority { get; set; }

    /// <summary>頼みに添えた必要時刻（添えていなければ null）。</summary>
    public DateTimeOffset? NeededBy { get; set; }

    /// <summary>搬送元の種類（頼みを受けたときの所在から決めたもの）。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string SourceKind { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.NameLength)]
    public string SourceSerial { get; set; } = string.Empty;

    /// <summary>配車に頼んだ搬送。</summary>
    public long TransportId { get; set; }

    /// <summary>返した答えの、待っているわけ。</summary>
    [MaxLength(HostLinkDbContext.CodeLength)]
    public string AnswerWaiting { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.CodeLength)]
    public string Progress { get; set; } = string.Empty;

    [MaxLength(HostLinkDbContext.CodeLength)]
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
    internal const int NameLength = 100;

    internal const int CodeLength = 40;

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
    }
}
