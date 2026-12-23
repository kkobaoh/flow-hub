using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>
/// 装置の、消耗品の設定（ストッカー、プレートの置き場所）。受け渡しパネルと装置の種類は、装置の登録（Equipment）が持つ。
/// </summary>
[Table("devices")]
internal sealed class DeviceRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;

    /// <summary>ストッカーの設定をしたか（空の設定も「設定あり」）。</summary>
    public bool HasStockerSetting { get; set; }

    /// <summary>プレートの置き場所の枚数。</summary>
    public int PlatePlaces { get; set; }
}

/// <summary>プレートの置き場所の設定（設定した置き場所だけ。番号は 1 から）。</summary>
[Table("plate_place_settings")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place))]
internal sealed class PlatePlaceSettingRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    /// <summary>装置ごとの優先度の順位（1 が一番先）。設定していなければ null。</summary>
    public int? Priority { get; set; }
}

/// <summary>プレートの置き場所の設定の、品種ごとの個数。</summary>
[Table("plate_place_counts")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place), nameof(VarietyId))]
internal sealed class PlatePlaceCountRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>装置のストッカー（番号は 1 から）。</summary>
[Table("device_stockers")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(StockerNumber))]
internal sealed class DeviceStockerRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int StockerNumber { get; set; }

    public int SlotCount { get; set; }
}

/// <summary>入れるスロットの優先順位（順位を設定したスロットだけ）。</summary>
[Table("device_slot_ranks")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(StockerNumber), nameof(SlotNumber))]
internal sealed class DeviceSlotRankRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int StockerNumber { get; set; }

    public int SlotNumber { get; set; }

    public int Rank { get; set; }
}

/// <summary>ステーション。</summary>
[Table("stations")]
internal sealed class StationRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>消耗品の管理の設定（1行だけ。Id は 1）。</summary>
[Table("settings")]
internal sealed class ConsumablesSettingRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>ステーションの選び方（<c>Nearest</c>、<c>Oldest</c>）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSelection { get; set; } = string.Empty;

    /// <summary>プレートを運ぶキャリアの種類（まだ決めていなければ null）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? PlateCarrier { get; set; }
}

/// <summary>ステーションに頼んだプレート。中身と指名と載せたものは、文字（品種=個数、ID を , でつなぐ）で持つ。</summary>
[Table("plate_requests")]
internal sealed class PlateRequestRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public long Id { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string PlateTypeId { get; set; } = string.Empty;

    /// <summary>載せる品種と個数（<c>品種=個数</c> を改行でつなぐ）。</summary>
    public string Contents { get; set; } = string.Empty;

    /// <summary>指名した消耗品の ID（改行でつなぐ）。</summary>
    public string Designated { get; set; } = string.Empty;

    public long RequestedAtUtcTicks { get; set; }

    /// <summary>段階（<c>Requested</c>、<c>Accepted</c>、<c>Made</c>）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Stage { get; set; } = string.Empty;

    /// <summary>載せた消耗品の ID（改行でつなぐ）。</summary>
    public string Made { get; set; } = string.Empty;

    public bool UnansweredNoticed { get; set; }

    /// <summary>置き場所の装置ごとの優先度の順位（順位なしは null）。</summary>
    public int? Priority { get; set; }

    public long NeededByUtcTicks { get; set; }

    /// <summary>届ける搬送の番号（まだ頼んでいなければ null）。</summary>
    public long? TransportId { get; set; }
}

/// <summary>装置の置き場所にあるプレート。</summary>
[Table("placed_plates")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place))]
internal sealed class PlacedPlateRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string PlateTypeId { get; set; } = string.Empty;
}

/// <summary>ステーションの、あるプレートの種類の空のプレートの枚数。</summary>
[Table("empty_plates")]
[PrimaryKey(nameof(StationSerialNumber), nameof(PlateTypeId))]
internal sealed class EmptyPlateRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string PlateTypeId { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>消耗品1個の記録（届ける・回収する予約は残さない）。</summary>
[Table("consumables")]
internal sealed class ConsumableRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? VarietyId { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? Kind { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Condition { get; set; } = string.Empty;

    /// <summary>所在（これまでの動きと同じ JSON の形）。</summary>
    public string Location { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Check { get; set; } = string.Empty;

    public long? ArrivalOrder { get; set; }

    public long? ArrivedAtUtcTicks { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? OriginStationSerialNumber { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? DiscardRequestedBy { get; set; }

    /// <summary>出庫を頼んだ時刻（まだ出ていないものだけ。頼んでいなければ null）。</summary>
    public long? ShipmentRequestedAtUtcTicks { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? DesignatedTo { get; set; }

    public bool ArrivedUnregistered { get; set; }
}

/// <summary>品種の、補充を頼んでまだ入庫されていない数。</summary>
[Table("outstanding_replenishments")]
internal sealed class OutstandingReplenishmentRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }

    /// <summary>待ちはじめた時刻（UTC。0 から増えたとき。再起動のあとも、補充が来ないと知らせる期限をここから数える。2026-12-16）。</summary>
    public DateTimeOffset WaitingSince { get; set; }
}

/// <summary>回収すると決めた、装置の置き場所のプレート。</summary>
[Table("plate_recoveries")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place))]
internal sealed class PlateRecoveryRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public long DecidedAtUtcTicks { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Reason { get; set; } = string.Empty;
}

/// <summary>置き場所の、プレートが要るようになった時刻。</summary>
[Table("plate_needed_since")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place))]
internal sealed class PlateNeededSinceRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public long SinceUtcTicks { get; set; }
}

/// <summary>「確かめてください」の置き場所（プレートが所在不明になった。人が確かめて解くまで、プレートを頼まない）。</summary>
[Table("plate_places_to_check")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(Place))]
internal sealed class PlatePlaceToCheckRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }
}

/// <summary>プレートを作れないと応答したステーション。</summary>
[Table("refused_stations")]
internal sealed class RefusedStationRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;
}

/// <summary>段取り替えのエラー（装置から頼まれたが、ストッカーの設定になかった品種）。品種は、登録していないものもあるので、品種の表とはつながない。</summary>
[Table("setup_errors")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(VarietyId))]
internal sealed class SetupErrorRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string VarietyId { get; set; } = string.Empty;
}

/// <summary>ステーションから最後に受け入れた、空のプレートの知らせの番号。</summary>
[Table("empty_plates_report_numbers")]
internal sealed class EmptyPlatesReportNumberRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;

    public long Last { get; set; }
}

/// <summary>ステーションが扱える消耗品の種類。</summary>
[Table("station_kinds")]
[PrimaryKey(nameof(StationSerialNumber), nameof(KindId))]
internal sealed class StationKindRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string KindId { get; set; } = string.Empty;
}

/// <summary>加工の種類。</summary>
[Table("process_types")]
internal sealed class ProcessTypeRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>プレートの種類。</summary>
[Table("plate_types")]
internal sealed class PlateTypeRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>
/// 消耗品の種類の設定（決めたものだけ）。プレート搬送ならプレートの種類、専用 AGV 搬送ならキャリアの種類と個数を持つ。
/// </summary>
[Table("kind_settings")]
internal sealed class KindSettingRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string KindId { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string ProcessTypeId { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? PlateTypeId { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? CarrierType { get; set; }

    public int? CarrierCapacity { get; set; }
}

/// <summary>品種。</summary>
[Table("varieties")]
internal sealed class VarietyRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string KindId { get; set; } = string.Empty;
}

/// <summary>ストッカーの設定（装置ごと、品種ごとの個数と、装置ごとの優先度）。</summary>
[Table("stocker_settings")]
[PrimaryKey(nameof(DeviceSerialNumber), nameof(VarietyId))]
internal sealed class StockerSettingRow
{
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }

    /// <summary>装置ごとの優先度の順位（1 が一番先）。設定していなければ null。</summary>
    public int? Priority { get; set; }
}

/// <summary>入庫の予定（ID と品種の対応）。</summary>
[Table("expected_arrivals")]
internal sealed class ExpectedArrivalRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string ConsumableId { get; set; } = string.Empty;

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string VarietyId { get; set; } = string.Empty;
}

/// <summary>「廃棄した」消耗品の記録。</summary>
/// <remarks>消した品種やステーションを指すこともあるので、ほかの表とはつながない（外部キーを持たない）。</remarks>
[Table("discarded_consumables")]
[Index(nameof(AtUtcTicks))]
internal sealed class DiscardedConsumableRow
{
    [Key]
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Id { get; set; } = string.Empty;

    /// <summary>品種。わからなければ null。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? VarietyId { get; set; }

    /// <summary>消耗品の種類。わからなければ null。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? Kind { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Condition { get; set; } = string.Empty;

    /// <summary>排出したステーション。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string StationSerialNumber { get; set; } = string.Empty;

    /// <summary>排出の知らせを受けた日時（UTC の tick。DB の種類によらず、そのまま比べられるように数で持つ）。</summary>
    public long AtUtcTicks { get; set; }
}

/// <summary>消耗品のこれまでの動きの1件。番号は足した順（新しい順に読むときに使う）。</summary>
[Table("consumable_history")]
[Index(nameof(ConsumableId), nameof(Id))]
[Index(nameof(AtUtcTicks))]
internal sealed class ConsumableHistoryRow
{
    [Key]
    public long Id { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string ConsumableId { get; set; } = string.Empty;

    /// <summary>起きた日時（UTC の tick。DB の種類によらず、そのまま比べられるように数で持つ）。</summary>
    public long AtUtcTicks { get; set; }

    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>中身（JSON。形は HistoryCodec が決める）。</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>入れ物の記録（消耗品のスタンダード。上位が付けた入れ物の ID ごと）。</summary>
/// <remarks>消した装置やステーションを指すこともあるので、ほかの表とはつながない（外部キーを持たない）。</remarks>
[Table("containers")]
internal sealed class ContainerRow
{
    [Key]
    [MaxLength(ContainerId.MaxLength)]
    public string Id { get; set; } = string.Empty;

    /// <summary>入れ物の種類（プレートの種類）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>所在の種類（<c>station</c>、<c>device</c>、<c>agv</c>、<c>lost</c>）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string Location { get; set; } = string.Empty;

    /// <summary>ステーションか装置のシリアルナンバー（所在がステーションか装置のときだけ）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? Place { get; set; }

    /// <summary>積んだ搬送の番号（所在が AGV の中のときだけ）。</summary>
    public long? LoadedBy { get; set; }

    /// <summary>所在不明にしたわけ（所在不明のときだけ）。</summary>
    [MaxLength(ConsumablesDbContext.IdLength)]
    public string? LostReason { get; set; }

    /// <summary>記録を作った時刻（UTC の tick）。</summary>
    public long RegisteredAtUtcTicks { get; set; }
}

/// <summary>
/// 消耗品の管理のコンテキストの DB。スキーマは <see cref="ConsumablesDatabase.Schema"/>。
/// </summary>
internal sealed class ConsumablesDbContext(DbContextOptions<ConsumablesDbContext> options) : DbContext(options)
{
    internal const int IdLength = 100;

    public DbSet<DeviceRow> Devices => Set<DeviceRow>();

    public DbSet<DeviceStockerRow> DeviceStockers => Set<DeviceStockerRow>();

    public DbSet<DeviceSlotRankRow> DeviceSlotRanks => Set<DeviceSlotRankRow>();

    public DbSet<StationRow> Stations => Set<StationRow>();

    public DbSet<StationKindRow> StationKinds => Set<StationKindRow>();

    public DbSet<ConsumablesSettingRow> Settings => Set<ConsumablesSettingRow>();

    public DbSet<EmptyPlateRow> EmptyPlates => Set<EmptyPlateRow>();

    public DbSet<EmptyPlatesReportNumberRow> EmptyPlatesReportNumbers => Set<EmptyPlatesReportNumberRow>();

    public DbSet<PlateRecoveryRow> PlateRecoveries => Set<PlateRecoveryRow>();

    public DbSet<ConsumableRow> Consumables => Set<ConsumableRow>();

    public DbSet<OutstandingReplenishmentRow> OutstandingReplenishments => Set<OutstandingReplenishmentRow>();

    public DbSet<PlateNeededSinceRow> PlateNeededSince => Set<PlateNeededSinceRow>();

    public DbSet<PlatePlaceToCheckRow> PlatePlacesToCheck => Set<PlatePlaceToCheckRow>();

    public DbSet<RefusedStationRow> RefusedStations => Set<RefusedStationRow>();

    public DbSet<SetupErrorRow> SetupErrors => Set<SetupErrorRow>();

    public DbSet<PlateRequestRow> PlateRequests => Set<PlateRequestRow>();

    public DbSet<PlacedPlateRow> PlacedPlates => Set<PlacedPlateRow>();

    public DbSet<ProcessTypeRow> ProcessTypes => Set<ProcessTypeRow>();

    public DbSet<PlateTypeRow> PlateTypes => Set<PlateTypeRow>();

    public DbSet<KindSettingRow> KindSettings => Set<KindSettingRow>();

    public DbSet<VarietyRow> Varieties => Set<VarietyRow>();

    public DbSet<StockerSettingRow> StockerSettings => Set<StockerSettingRow>();

    public DbSet<PlatePlaceSettingRow> PlatePlaceSettings => Set<PlatePlaceSettingRow>();

    public DbSet<PlatePlaceCountRow> PlatePlaceCounts => Set<PlatePlaceCountRow>();

    public DbSet<ExpectedArrivalRow> ExpectedArrivals => Set<ExpectedArrivalRow>();

    public DbSet<ConsumableHistoryRow> History => Set<ConsumableHistoryRow>();

    public DbSet<DiscardedConsumableRow> DiscardedConsumables => Set<DiscardedConsumableRow>();

    public DbSet<ContainerRow> Containers => Set<ContainerRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ConsumablesDatabase.Schema);

        modelBuilder.Entity<DeviceStockerRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeviceSlotRankRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlacedPlateRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(p => p.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlateRequestRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(r => r.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(r => r.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmptyPlateRow>(entity =>
        {
            entity.HasOne<StationRow>().WithMany().HasForeignKey(e => e.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<PlateTypeRow>().WithMany().HasForeignKey(e => e.PlateTypeId).OnDelete(DeleteBehavior.Cascade);
        });

        // 消耗品は、未登録の ID や品種のわからないもの、消した装置やステーションを指すものもあるので、ほかの表とはつながない

        modelBuilder.Entity<PlateRecoveryRow>(entity =>
        {
            // 置き場所のプレートがなくなったら、回収の決定も消える
            entity.HasOne<PlacedPlateRow>().WithMany().HasForeignKey(r => new { r.DeviceSerialNumber, r.Place }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlateNeededSinceRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(n => n.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlatePlaceToCheckRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(c => c.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RefusedStationRow>(entity =>
        {
            entity.HasOne<StationRow>().WithMany().HasForeignKey(r => r.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SetupErrorRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(e => e.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmptyPlatesReportNumberRow>(entity =>
        {
            entity.HasOne<StationRow>().WithMany().HasForeignKey(e => e.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StationKindRow>(entity =>
        {
            entity.HasOne<StationRow>().WithMany().HasForeignKey(k => k.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KindSettingRow>(entity =>
        {
            entity.HasOne<ProcessTypeRow>().WithMany().HasForeignKey(k => k.ProcessTypeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PlateTypeRow>().WithMany().HasForeignKey(k => k.PlateTypeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<VarietyRow>(entity =>
        {
            entity.HasOne<KindSettingRow>().WithMany().HasForeignKey(v => v.KindId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockerSettingRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(s => s.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlatePlaceSettingRow>(entity =>
        {
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(p => p.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlatePlaceCountRow>(entity =>
        {
            entity.HasOne<PlatePlaceSettingRow>().WithMany().HasForeignKey(c => new { c.DeviceSerialNumber, c.Place }).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(c => c.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExpectedArrivalRow>(entity =>
        {
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(e => e.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ConsumableHistoryRow>(entity =>
        {
            entity.Property(h => h.Id).ValueGeneratedOnAdd();
        });
    }
}

/// <summary>
/// マイグレーションを作るとき（dotnet ef）にだけ使う。マイグレーションは PostgreSQL 用だけ作るので、PostgreSQL として設定する。
/// </summary>
internal sealed class ConsumablesDesignTimeDbContextFactory : IDesignTimeDbContextFactory<ConsumablesDbContext>
{
    public ConsumablesDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<ConsumablesDbContext>();
        builder.UseNpgsql(
            "Host=localhost;Database=flowhub",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", ConsumablesDatabase.Schema));
        return new ConsumablesDbContext(builder.Options);
    }
}
