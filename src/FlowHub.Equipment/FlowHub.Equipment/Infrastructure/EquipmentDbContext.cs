using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Equipment.Infrastructure;

/// <summary>受け渡す相手（装置、ステーション、ローダー）の行に共通の項目。残し方を3種類で共通にするため。</summary>
internal interface IPartnerRow
{
    string SerialNumber { get; set; }

    string TransferPanel { get; set; }
}

/// <summary>登録してある装置。</summary>
[Table("devices")]
internal sealed class DeviceRow : IPartnerRow
{
    [Key]
    [MaxLength(100)]
    public string SerialNumber { get; set; } = string.Empty;

    [MaxLength(100)]
    public string TransferPanel { get; set; } = string.Empty;

    /// <summary>装置の種類。</summary>
    [MaxLength(100)]
    public string Kind { get; set; } = string.Empty;
}

/// <summary>登録してあるステーション。</summary>
[Table("stations")]
internal sealed class StationRow : IPartnerRow
{
    [Key]
    [MaxLength(100)]
    public string SerialNumber { get; set; } = string.Empty;

    [MaxLength(100)]
    public string TransferPanel { get; set; } = string.Empty;
}

/// <summary>登録してあるローダー。</summary>
[Table("loaders")]
internal sealed class LoaderRow : IPartnerRow
{
    [Key]
    [MaxLength(100)]
    public string SerialNumber { get; set; } = string.Empty;

    [MaxLength(100)]
    public string TransferPanel { get; set; } = string.Empty;

    /// <summary>ローダーの種類。</summary>
    [MaxLength(100)]
    public string Kind { get; set; } = string.Empty;
}

/// <summary>
/// 受け渡す相手の DB。スキーマは <see cref="EquipmentDatabase.Schema"/>。
/// </summary>
internal sealed class EquipmentDbContext(DbContextOptions<EquipmentDbContext> options) : DbContext(options)
{
    public DbSet<DeviceRow> Devices => Set<DeviceRow>();

    public DbSet<StationRow> Stations => Set<StationRow>();

    public DbSet<LoaderRow> Loaders => Set<LoaderRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(EquipmentDatabase.Schema);
    }
}
