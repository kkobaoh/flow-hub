using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>
/// 装置の、消耗品の設定（ストッカー、プレートの置き場所）。受け渡しパネルと装置の種類は、装置の登録（Equipment）が持つ。
/// </summary>
internal sealed class DeviceRow
{
    public string Id { get; set; } = string.Empty;

    /// <summary>ストッカーの設定をしたか（空の設定も「設定あり」）。</summary>
    public bool HasStockerSetting { get; set; }

    /// <summary>プレートの置き場所の枚数。</summary>
    public int PlatePlaces { get; set; }
}

/// <summary>プレートの置き場所の設定（設定した置き場所だけ。番号は 1 から）。</summary>
internal sealed class PlatePlaceSettingRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    /// <summary>装置ごとの優先度の順位（1 が一番先）。設定していなければ null。</summary>
    public int? Priority { get; set; }
}

/// <summary>プレートの置き場所の設定の、品種ごとの個数。</summary>
internal sealed class PlatePlaceCountRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>装置のストッカー（番号は 1 から）。</summary>
internal sealed class DeviceStockerRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int StockerNumber { get; set; }

    public int SlotCount { get; set; }
}

/// <summary>入れるスロットの優先順位（順位を設定したスロットだけ）。</summary>
internal sealed class DeviceSlotRankRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int StockerNumber { get; set; }

    public int SlotNumber { get; set; }

    public int Rank { get; set; }
}

/// <summary>ステーション。</summary>
internal sealed class StationRow
{
    public string Id { get; set; } = string.Empty;
}

/// <summary>消耗品の管理の設定（1行だけ。Id は 1）。</summary>
internal sealed class ConsumablesSettingRow
{
    public int Id { get; set; }

    /// <summary>ステーションの選び方（<c>Nearest</c>、<c>Oldest</c>）。</summary>
    public string StationSelection { get; set; } = string.Empty;

    /// <summary>プレートを運ぶキャリアの種類（まだ決めていなければ null）。</summary>
    public string? PlateCarrier { get; set; }
}

/// <summary>ステーションに頼んだプレート。中身と指名と載せたものは、文字（品種=個数、ID を , でつなぐ）で持つ。</summary>
internal sealed class PlateRequestRow
{
    public long Id { get; set; }

    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public string StationSerialNumber { get; set; } = string.Empty;

    public string PlateTypeId { get; set; } = string.Empty;

    /// <summary>載せる品種と個数（<c>品種=個数</c> を改行でつなぐ）。</summary>
    public string Contents { get; set; } = string.Empty;

    /// <summary>指名した消耗品の ID（改行でつなぐ）。</summary>
    public string Designated { get; set; } = string.Empty;

    public long RequestedAtUtcTicks { get; set; }

    /// <summary>段階（<c>Requested</c>、<c>Accepted</c>、<c>Made</c>）。</summary>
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
internal sealed class PlacedPlateRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public string PlateTypeId { get; set; } = string.Empty;
}

/// <summary>ステーションの、あるプレートの種類の空のプレートの枚数。</summary>
internal sealed class EmptyPlateRow
{
    public string StationSerialNumber { get; set; } = string.Empty;

    public string PlateTypeId { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>消耗品1個の記録（届ける・回収する予約は残さない）。</summary>
internal sealed class ConsumableRow
{
    public string Id { get; set; } = string.Empty;

    public string? VarietyId { get; set; }

    public string? Kind { get; set; }

    public string Condition { get; set; } = string.Empty;

    /// <summary>所在（これまでの動きと同じ JSON の形）。</summary>
    public string Location { get; set; } = string.Empty;

    public string Check { get; set; } = string.Empty;

    public long? ArrivalOrder { get; set; }

    public long? ArrivedAtUtcTicks { get; set; }

    public string? OriginStationSerialNumber { get; set; }

    public string? DiscardRequestedBy { get; set; }

    public bool ShippingRequested { get; set; }

    public string? DesignatedTo { get; set; }

    public bool ArrivedUnregistered { get; set; }
}

/// <summary>品種の、補充を頼んでまだ入庫されていない数。</summary>
internal sealed class OutstandingReplenishmentRow
{
    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }

    /// <summary>待ちはじめた時刻（UTC。0 から増えたとき。再起動のあとも、補充が来ないと知らせる期限をここから数える。2026-12-16）。</summary>
    public DateTimeOffset WaitingSince { get; set; }
}

/// <summary>回収すると決めた、装置の置き場所のプレート。</summary>
internal sealed class PlateRecoveryRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public long DecidedAtUtcTicks { get; set; }

    public string Reason { get; set; } = string.Empty;
}

/// <summary>置き場所の、プレートが要るようになった時刻。</summary>
internal sealed class PlateNeededSinceRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }

    public long SinceUtcTicks { get; set; }
}

/// <summary>「確かめてください」の置き場所（プレートが所在不明になった。人が確かめて解くまで、プレートを頼まない）。</summary>
internal sealed class PlatePlaceToCheckRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public int Place { get; set; }
}

/// <summary>プレートを作れないと応答したステーション。</summary>
internal sealed class RefusedStationRow
{
    public string StationSerialNumber { get; set; } = string.Empty;
}

/// <summary>段取り替えのエラー（装置から頼まれたが、ストッカーの設定になかった品種）。品種は、登録していないものもあるので、品種の表とはつながない。</summary>
internal sealed class SetupErrorRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public string VarietyId { get; set; } = string.Empty;
}

/// <summary>ステーションから最後に受け入れた、空のプレートの知らせの番号。</summary>
internal sealed class EmptyPlatesReportNumberRow
{
    public string StationSerialNumber { get; set; } = string.Empty;

    public long Last { get; set; }
}

/// <summary>ステーションが扱える消耗品の種類。</summary>
internal sealed class StationKindRow
{
    public string StationSerialNumber { get; set; } = string.Empty;

    public string KindId { get; set; } = string.Empty;
}

/// <summary>加工の種類。</summary>
internal sealed class ProcessTypeRow
{
    public string Id { get; set; } = string.Empty;
}

/// <summary>プレートの種類。</summary>
internal sealed class PlateTypeRow
{
    public string Id { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>
/// 消耗品の種類の設定（決めたものだけ）。プレート搬送ならプレートの種類、専用 AGV 搬送ならキャリアの種類と個数を持つ。
/// </summary>
internal sealed class KindSettingRow
{
    public string KindId { get; set; } = string.Empty;

    public string ProcessTypeId { get; set; } = string.Empty;

    public string? PlateTypeId { get; set; }

    public string? CarrierType { get; set; }

    public int? CarrierCapacity { get; set; }
}

/// <summary>品種。</summary>
internal sealed class VarietyRow
{
    public string Id { get; set; } = string.Empty;

    public string KindId { get; set; } = string.Empty;
}

/// <summary>ストッカーの設定（装置ごと、品種ごとの個数と、装置ごとの優先度）。</summary>
internal sealed class StockerSettingRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public string VarietyId { get; set; } = string.Empty;

    public int Count { get; set; }

    /// <summary>装置ごとの優先度の順位（1 が一番先）。設定していなければ null。</summary>
    public int? Priority { get; set; }
}

/// <summary>入庫の予定（ID と品種の対応）。</summary>
internal sealed class ExpectedArrivalRow
{
    public string ConsumableId { get; set; } = string.Empty;

    public string VarietyId { get; set; } = string.Empty;
}

/// <summary>消耗品のこれまでの動きの1件。番号は足した順（新しい順に読むときに使う）。</summary>
internal sealed class ConsumableHistoryRow
{
    public long Id { get; set; }

    public string ConsumableId { get; set; } = string.Empty;

    /// <summary>起きた日時（UTC の tick。DB の種類によらず、そのまま比べられるように数で持つ）。</summary>
    public long AtUtcTicks { get; set; }

    public string Kind { get; set; } = string.Empty;

    /// <summary>中身（JSON。形は HistoryCodec が決める）。</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>入れ物の記録（消耗品のスタンダード。上位が付けた入れ物の ID ごと）。</summary>
internal sealed class ContainerRow
{
    public string Id { get; set; } = string.Empty;

    /// <summary>入れ物の種類（プレートの種類）。</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>所在の種類（<c>station</c>、<c>device</c>、<c>agv</c>、<c>lost</c>）。</summary>
    public string Location { get; set; } = string.Empty;

    /// <summary>ステーションか装置のシリアルナンバー（所在がステーションか装置のときだけ）。</summary>
    public string? Place { get; set; }

    /// <summary>積んだ搬送の番号（所在が AGV の中のときだけ）。</summary>
    public long? LoadedBy { get; set; }

    /// <summary>所在不明にしたわけ（所在不明のときだけ）。</summary>
    public string? LostReason { get; set; }

    /// <summary>記録を作った時刻（UTC の tick）。</summary>
    public long RegisteredAtUtcTicks { get; set; }
}

/// <summary>
/// 消耗品の管理のコンテキストの DB。スキーマは <see cref="ConsumablesDatabase.Schema"/>。
/// </summary>
internal sealed class ConsumablesDbContext(DbContextOptions<ConsumablesDbContext> options) : DbContext(options)
{
    private const int IdLength = 100;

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

    public DbSet<ContainerRow> Containers => Set<ContainerRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ConsumablesDatabase.Schema);

        // 入れ物は、消した装置やステーションを指すこともあるので、ほかの表とはつながない
        modelBuilder.Entity<ContainerRow>(entity =>
        {
            entity.ToTable("containers");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).HasMaxLength(ContainerId.MaxLength);
            entity.Property(c => c.Kind).HasMaxLength(IdLength);
            entity.Property(c => c.Location).HasMaxLength(IdLength);
            entity.Property(c => c.Place).HasMaxLength(IdLength);
            entity.Property(c => c.LostReason).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<DeviceRow>(entity =>
        {
            entity.ToTable("devices");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<DeviceStockerRow>(entity =>
        {
            entity.ToTable("device_stockers");
            entity.HasKey(s => new { s.DeviceSerialNumber, s.StockerNumber });
            entity.Property(s => s.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeviceSlotRankRow>(entity =>
        {
            entity.ToTable("device_slot_ranks");
            entity.HasKey(s => new { s.DeviceSerialNumber, s.StockerNumber, s.SlotNumber });
            entity.Property(s => s.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StationRow>(entity =>
        {
            entity.ToTable("stations");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<ConsumablesSettingRow>(entity =>
        {
            entity.ToTable("settings");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.Property(s => s.StationSelection).HasMaxLength(IdLength);
            entity.Property(s => s.PlateCarrier).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<PlacedPlateRow>(entity =>
        {
            entity.ToTable("placed_plates");
            entity.HasKey(p => new { p.DeviceSerialNumber, p.Place });
            entity.Property(p => p.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(p => p.PlateTypeId).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(p => p.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlateRequestRow>(entity =>
        {
            entity.ToTable("plate_requests");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id).ValueGeneratedNever();
            entity.Property(r => r.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(r => r.StationSerialNumber).HasMaxLength(IdLength);
            entity.Property(r => r.PlateTypeId).HasMaxLength(IdLength);
            entity.Property(r => r.Stage).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(r => r.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(r => r.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmptyPlateRow>(entity =>
        {
            entity.ToTable("empty_plates");
            entity.HasKey(e => new { e.StationSerialNumber, e.PlateTypeId });
            entity.Property(e => e.StationSerialNumber).HasMaxLength(IdLength);
            entity.Property(e => e.PlateTypeId).HasMaxLength(IdLength);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(e => e.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<PlateTypeRow>().WithMany().HasForeignKey(e => e.PlateTypeId).OnDelete(DeleteBehavior.Cascade);
        });

        // 消耗品は、未登録の ID や品種のわからないもの、消した装置やステーションを指すものもあるので、ほかの表とはつながない
        modelBuilder.Entity<ConsumableRow>(entity =>
        {
            entity.ToTable("consumables");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).HasMaxLength(IdLength);
            entity.Property(c => c.VarietyId).HasMaxLength(IdLength);
            entity.Property(c => c.Kind).HasMaxLength(IdLength);
            entity.Property(c => c.Condition).HasMaxLength(IdLength);
            entity.Property(c => c.Check).HasMaxLength(IdLength);
            entity.Property(c => c.OriginStationSerialNumber).HasMaxLength(IdLength);
            entity.Property(c => c.DiscardRequestedBy).HasMaxLength(IdLength);
            entity.Property(c => c.DesignatedTo).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<OutstandingReplenishmentRow>(entity =>
        {
            entity.ToTable("outstanding_replenishments");
            entity.HasKey(o => o.VarietyId);
            entity.Property(o => o.VarietyId).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<PlateRecoveryRow>(entity =>
        {
            entity.ToTable("plate_recoveries");
            entity.HasKey(r => new { r.DeviceSerialNumber, r.Place });
            entity.Property(r => r.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(r => r.Reason).HasMaxLength(IdLength);

            // 置き場所のプレートがなくなったら、回収の決定も消える
            entity.HasOne<PlacedPlateRow>().WithMany().HasForeignKey(r => new { r.DeviceSerialNumber, r.Place }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlateNeededSinceRow>(entity =>
        {
            entity.ToTable("plate_needed_since");
            entity.HasKey(n => new { n.DeviceSerialNumber, n.Place });
            entity.Property(n => n.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(n => n.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlatePlaceToCheckRow>(entity =>
        {
            entity.ToTable("plate_places_to_check");
            entity.HasKey(c => new { c.DeviceSerialNumber, c.Place });
            entity.Property(c => c.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(c => c.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RefusedStationRow>(entity =>
        {
            entity.ToTable("refused_stations");
            entity.HasKey(r => r.StationSerialNumber);
            entity.Property(r => r.StationSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(r => r.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SetupErrorRow>(entity =>
        {
            entity.ToTable("setup_errors");
            entity.HasKey(e => new { e.DeviceSerialNumber, e.VarietyId });
            entity.Property(e => e.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(e => e.VarietyId).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(e => e.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmptyPlatesReportNumberRow>(entity =>
        {
            entity.ToTable("empty_plates_report_numbers");
            entity.HasKey(e => e.StationSerialNumber);
            entity.Property(e => e.StationSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(e => e.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StationKindRow>(entity =>
        {
            entity.ToTable("station_kinds");
            entity.HasKey(k => new { k.StationSerialNumber, k.KindId });
            entity.Property(k => k.StationSerialNumber).HasMaxLength(IdLength);
            entity.Property(k => k.KindId).HasMaxLength(IdLength);
            entity.HasOne<StationRow>().WithMany().HasForeignKey(k => k.StationSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProcessTypeRow>(entity =>
        {
            entity.ToTable("process_types");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<PlateTypeRow>(entity =>
        {
            entity.ToTable("plate_types");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).HasMaxLength(IdLength);
        });

        modelBuilder.Entity<KindSettingRow>(entity =>
        {
            entity.ToTable("kind_settings");
            entity.HasKey(k => k.KindId);
            entity.Property(k => k.KindId).HasMaxLength(IdLength);
            entity.Property(k => k.ProcessTypeId).HasMaxLength(IdLength);
            entity.Property(k => k.PlateTypeId).HasMaxLength(IdLength);
            entity.Property(k => k.CarrierType).HasMaxLength(IdLength);
            entity.HasOne<ProcessTypeRow>().WithMany().HasForeignKey(k => k.ProcessTypeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PlateTypeRow>().WithMany().HasForeignKey(k => k.PlateTypeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<VarietyRow>(entity =>
        {
            entity.ToTable("varieties");
            entity.HasKey(v => v.Id);
            entity.Property(v => v.Id).HasMaxLength(IdLength);
            entity.Property(v => v.KindId).HasMaxLength(IdLength);
            entity.HasOne<KindSettingRow>().WithMany().HasForeignKey(v => v.KindId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockerSettingRow>(entity =>
        {
            entity.ToTable("stocker_settings");
            entity.HasKey(s => new { s.DeviceSerialNumber, s.VarietyId });
            entity.Property(s => s.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(s => s.VarietyId).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(s => s.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(s => s.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlatePlaceSettingRow>(entity =>
        {
            entity.ToTable("plate_place_settings");
            entity.HasKey(p => new { p.DeviceSerialNumber, p.Place });
            entity.Property(p => p.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.HasOne<DeviceRow>().WithMany().HasForeignKey(p => p.DeviceSerialNumber).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlatePlaceCountRow>(entity =>
        {
            entity.ToTable("plate_place_counts");
            entity.HasKey(c => new { c.DeviceSerialNumber, c.Place, c.VarietyId });
            entity.Property(c => c.DeviceSerialNumber).HasMaxLength(IdLength);
            entity.Property(c => c.VarietyId).HasMaxLength(IdLength);
            entity.HasOne<PlatePlaceSettingRow>().WithMany().HasForeignKey(c => new { c.DeviceSerialNumber, c.Place }).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(c => c.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ExpectedArrivalRow>(entity =>
        {
            entity.ToTable("expected_arrivals");
            entity.HasKey(e => e.ConsumableId);
            entity.Property(e => e.ConsumableId).HasMaxLength(IdLength);
            entity.Property(e => e.VarietyId).HasMaxLength(IdLength);
            entity.HasOne<VarietyRow>().WithMany().HasForeignKey(e => e.VarietyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ConsumableHistoryRow>(entity =>
        {
            entity.ToTable("consumable_history");
            entity.HasKey(h => h.Id);
            entity.Property(h => h.Id).ValueGeneratedOnAdd();
            entity.Property(h => h.ConsumableId).HasMaxLength(IdLength);
            entity.Property(h => h.Kind).HasMaxLength(IdLength);
            entity.HasIndex(h => new { h.ConsumableId, h.Id });
            entity.HasIndex(h => h.AtUtcTicks);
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
