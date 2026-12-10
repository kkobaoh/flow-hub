using Microsoft.EntityFrameworkCore;

namespace FlowHub.Equipment.Infrastructure;

/// <summary>受け渡す相手（装置、ステーション、ローダー）の行に共通の項目。残し方を3種類で共通にするため。</summary>
internal interface IPartnerRow
{
    string SerialNumber { get; set; }

    string TransferPanel { get; set; }
}

/// <summary>登録してある装置。</summary>
internal sealed class DeviceRow : IPartnerRow
{
    public string SerialNumber { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;

    /// <summary>装置の種類。</summary>
    public string Kind { get; set; } = string.Empty;
}

/// <summary>登録してあるステーション。</summary>
internal sealed class StationRow : IPartnerRow
{
    public string SerialNumber { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;
}

/// <summary>登録してあるローダー。</summary>
internal sealed class LoaderRow : IPartnerRow
{
    public string SerialNumber { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;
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

        modelBuilder.Entity<DeviceRow>(entity =>
        {
            entity.ToTable("devices");
            entity.HasKey(d => d.SerialNumber);
            entity.Property(d => d.SerialNumber).HasMaxLength(100);
            entity.Property(d => d.TransferPanel).HasMaxLength(100);
            entity.Property(d => d.Kind).HasMaxLength(100);
        });

        modelBuilder.Entity<StationRow>(entity =>
        {
            entity.ToTable("stations");
            entity.HasKey(s => s.SerialNumber);
            entity.Property(s => s.SerialNumber).HasMaxLength(100);
            entity.Property(s => s.TransferPanel).HasMaxLength(100);
        });

        modelBuilder.Entity<LoaderRow>(entity =>
        {
            entity.ToTable("loaders");
            entity.HasKey(l => l.SerialNumber);
            entity.Property(l => l.SerialNumber).HasMaxLength(100);
            entity.Property(l => l.TransferPanel).HasMaxLength(100);
        });
    }
}
