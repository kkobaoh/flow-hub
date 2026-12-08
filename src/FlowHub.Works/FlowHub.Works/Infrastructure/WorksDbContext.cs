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

/// <summary>
/// ワークの管理の DB。スキーマは <see cref="WorksDatabase.Schema"/>。
/// </summary>
internal sealed class WorksDbContext(DbContextOptions<WorksDbContext> options) : DbContext(options)
{
    public DbSet<WorkSizeRow> Sizes => Set<WorkSizeRow>();

    public DbSet<FrameTypeRow> FrameTypes => Set<FrameTypeRow>();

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
    }
}
