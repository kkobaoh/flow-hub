using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Infrastructure;

/// <summary>公開したマップの版。</summary>
[Table("versions")]
internal sealed class MapVersionRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Version { get; set; }

    /// <summary>パネルの一辺の長さ（mm）。</summary>
    public int PanelSizeMm { get; set; }
}

/// <summary>版ごとのパネル。</summary>
[Table("panels")]
[PrimaryKey(nameof(Version), nameof(PanelId))]
internal sealed class PanelRow
{
    public int Version { get; set; }

    /// <summary>版の中での並び順。</summary>
    public int Order { get; set; }

    [MaxLength(100)]
    public string PanelId { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Type { get; set; } = string.Empty;

    public bool HasChargingPin { get; set; }

    /// <summary>キャリアを下ろす角度（特殊消耗品受け渡しパネルだけ）。</summary>
    public int? CarrierLoweringHeading { get; set; }

    /// <summary>格子の列（東へ増える）。</summary>
    public int Column { get; set; }

    /// <summary>格子の行（南へ増える）。</summary>
    public int Row { get; set; }

    /// <summary>十字のずれ（mm、東が正）。</summary>
    public int CrossOffsetEastMm { get; set; }

    /// <summary>十字のずれ（mm、南が正）。</summary>
    public int CrossOffsetSouthMm { get; set; }

    /// <summary>下にあるものの外形（受け渡しパネルだけ。なければ 4 つとも null）。</summary>
    public int? OutlineXMm { get; set; }

    public int? OutlineYMm { get; set; }

    public int? OutlineWidthMm { get; set; }

    public int? OutlineHeightMm { get; set; }
}

/// <summary>版ごとのつながり。</summary>
[Table("connections")]
[PrimaryKey(nameof(Version), nameof(Order))]
internal sealed class ConnectionRow
{
    public int Version { get; set; }

    /// <summary>版の中での並び順。</summary>
    public int Order { get; set; }

    [MaxLength(100)]
    public string FromPanelId { get; set; } = string.Empty;

    [MaxLength(100)]
    public string ToPanelId { get; set; } = string.Empty;

    public int DistanceMm { get; set; }

    public int HeadingDegrees { get; set; }

    public bool OneWay { get; set; }
}

/// <summary>受け渡しパネルごとのキャリアを下げる高さ（版とは別に持つ）。</summary>
[Table("carrier_heights")]
internal sealed class CarrierHeightRow
{
    /// <summary>
    /// 人が手入力の高さを空にした行の出どころ。高さは持たず（0）、<see cref="SetAt"/> に空にした時刻を持つ
    /// （それより古い AGV の測定を捨てるため。2026-12-21）。
    /// </summary>
    public const string ClearedSource = "Cleared";

    [Key]
    [MaxLength(100)]
    public string PanelId { get; set; } = string.Empty;

    public int HeightMm { get; set; }

    /// <summary>出どころ（<see cref="CarrierHeightSource"/> の名前か、<see cref="ClearedSource"/>）。前からある行は、AGV が測ったものとする。</summary>
    [MaxLength(20)]
    public string Source { get; set; } = nameof(CarrierHeightSource.Measured);

    /// <summary>設定した時刻（UTC。<see cref="ClearedSource"/> なら空にした時刻）。</summary>
    public DateTimeOffset SetAt { get; set; }
}

/// <summary>マップの下書き（1行だけ。Id はいつも 1）。中身は検証しないので、JSON のまま持つ。</summary>
[Table("drafts")]
internal sealed class MapDraftRow
{
    public const int SingleId = 1;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>下書きの番号。保存するたびと消すたびに進む。</summary>
    public int Revision { get; set; }

    /// <summary>保存した時刻（UTC）。下書きがなければ null。</summary>
    public DateTimeOffset? SavedAt { get; set; }

    /// <summary>下書きの中身（JSON）。下書きがなければ null。</summary>
    public string? Content { get; set; }
}

/// <summary>
/// マップのコンテキストの DB。スキーマは <see cref="MapDatabase.Schema"/>。
/// </summary>
internal sealed class MapDbContext(DbContextOptions<MapDbContext> options) : DbContext(options)
{
    public DbSet<MapVersionRow> Versions => Set<MapVersionRow>();

    public DbSet<PanelRow> Panels => Set<PanelRow>();

    public DbSet<ConnectionRow> Connections => Set<ConnectionRow>();

    public DbSet<CarrierHeightRow> CarrierHeights => Set<CarrierHeightRow>();

    public DbSet<MapDraftRow> Drafts => Set<MapDraftRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(MapDatabase.Schema);

        modelBuilder.Entity<CarrierHeightRow>(entity =>
        {
            entity.Property(h => h.Source).HasDefaultValue(nameof(CarrierHeightSource.Measured));
        });
    }
}
