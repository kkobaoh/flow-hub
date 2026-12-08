using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>登録してあるワークのサイズ。</summary>
internal sealed class WorkSizeRow
{
    public string Id { get; set; } = string.Empty;
}

/// <summary>登録してあるフレームの種類。</summary>
internal sealed class FrameTypeRow
{
    public string Id { get; set; } = string.Empty;
}

/// <summary>装置のワークの設定。</summary>
internal sealed class DeviceWorkSettingRow
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    /// <summary>受け取る形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    public string Input { get; set; } = string.Empty;

    /// <summary>出す形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    public string Output { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>ローダーのワークの設定。</summary>
internal sealed class LoaderWorkSettingRow
{
    public string LoaderSerialNumber { get; set; } = string.Empty;

    public string Input { get; set; } = string.Empty;

    public string Output { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>
/// ワークの管理の DB。スキーマは <see cref="WorksDatabase.Schema"/>。
/// </summary>
internal sealed class WorksDbContext(DbContextOptions<WorksDbContext> options) : DbContext(options)
{
    public DbSet<WorkSizeRow> Sizes => Set<WorkSizeRow>();

    public DbSet<FrameTypeRow> FrameTypes => Set<FrameTypeRow>();

    public DbSet<DeviceWorkSettingRow> DeviceSettings => Set<DeviceWorkSettingRow>();

    public DbSet<LoaderWorkSettingRow> LoaderSettings => Set<LoaderWorkSettingRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(WorksDatabase.Schema);

        modelBuilder.Entity<WorkSizeRow>(entity =>
        {
            entity.ToTable("work_sizes");
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Id).HasMaxLength(100);
        });

        modelBuilder.Entity<FrameTypeRow>(entity =>
        {
            entity.ToTable("frame_types");
            entity.HasKey(f => f.Id);
            entity.Property(f => f.Id).HasMaxLength(100);
        });

        modelBuilder.Entity<DeviceWorkSettingRow>(entity =>
        {
            entity.ToTable("device_work_settings");
            entity.HasKey(d => d.DeviceSerialNumber);
            entity.Property(d => d.DeviceSerialNumber).HasMaxLength(100);
            entity.Property(d => d.Input).HasMaxLength(20);
            entity.Property(d => d.Output).HasMaxLength(20);
        });

        modelBuilder.Entity<LoaderWorkSettingRow>(entity =>
        {
            entity.ToTable("loader_work_settings");
            entity.HasKey(l => l.LoaderSerialNumber);
            entity.Property(l => l.LoaderSerialNumber).HasMaxLength(100);
            entity.Property(l => l.Input).HasMaxLength(20);
            entity.Property(l => l.Output).HasMaxLength(20);
        });
    }
}
