using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>登録してあるワークのサイズ。</summary>
[Table("work_sizes")]
internal sealed class WorkSizeRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>登録してあるフレームの種類。</summary>
[Table("frame_types")]
internal sealed class FrameTypeRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>装置のワークの設定。</summary>
[Table("device_work_settings")]
internal sealed class DeviceWorkSettingRow
{
    [Key]
    [MaxLength(100)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    /// <summary>受け取る形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    [MaxLength(20)]
    public string Input { get; set; } = string.Empty;

    /// <summary>出す形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    [MaxLength(20)]
    public string Output { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>ローダーのワークの設定。</summary>
[Table("loader_work_settings")]
internal sealed class LoaderWorkSettingRow
{
    [Key]
    [MaxLength(100)]
    public string LoaderSerialNumber { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Input { get; set; } = string.Empty;

    [MaxLength(20)]
    public string Output { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>ワークの管理の現場の設定（1 行だけ）。</summary>
[Table("work_options")]
internal sealed class WorkOptionsRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    /// <summary>入庫したワークに指定するのはだれか（<see cref="Contracts.DesignationSource"/> の名前）。</summary>
    [MaxLength(20)]
    public string DesignationSource { get; set; } = string.Empty;
}

/// <summary>形ごとの、ワークを運ぶキャリアの種類（決めた形だけ）。</summary>
[Table("work_carriers")]
internal sealed class WorkCarrierRow
{
    /// <summary>ワークの形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    [Key]
    [MaxLength(20)]
    public string Form { get; set; } = string.Empty;

    [MaxLength(100)]
    public string Carrier { get; set; } = string.Empty;
}

/// <summary>レシピ。</summary>
[Table("recipes")]
internal sealed class RecipeRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>レシピの工程に指定した装置（工程の番号と、工程の中の並びの順）。</summary>
[Table("recipe_step_devices")]
[PrimaryKey(nameof(RecipeId), nameof(Step), nameof(Position))]
internal sealed class RecipeStepDeviceRow
{
    [MaxLength(100)]
    public string RecipeId { get; set; } = string.Empty;

    /// <summary>工程の番号（1 から）。</summary>
    public int Step { get; set; }

    /// <summary>工程の中の並びの順（1 から）。</summary>
    public int Position { get; set; }

    [MaxLength(100)]
    public string DeviceSerialNumber { get; set; } = string.Empty;

    [MaxLength(200)]
    public string DeviceData { get; set; } = string.Empty;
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

    public DbSet<RecipeRow> Recipes => Set<RecipeRow>();

    public DbSet<WorkCarrierRow> Carriers => Set<WorkCarrierRow>();

    public DbSet<WorkOptionsRow> Options => Set<WorkOptionsRow>();

    public DbSet<RecipeStepDeviceRow> RecipeStepDevices => Set<RecipeStepDeviceRow>();

    public DbSet<WorkRow> Works => Set<WorkRow>();

    public DbSet<WorkRecipeStepRow> WorkRecipeSteps => Set<WorkRecipeStepRow>();

    public DbSet<WorkPreviousIdRow> WorkPreviousIds => Set<WorkPreviousIdRow>();

    public DbSet<TemporaryNumberRow> TemporaryNumbers => Set<TemporaryNumberRow>();

    public DbSet<AcceptanceRow> Acceptances => Set<AcceptanceRow>();

    public DbSet<WorkNumberRow> WorkNumbers => Set<WorkNumberRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(WorksDatabase.Schema);

        modelBuilder.Entity<RecipeStepDeviceRow>(entity =>
        {
            entity.HasOne<RecipeRow>().WithMany().HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        // ワークに写したレシピ（レシピの表とは別。レシピを直したり消したりしても、変わらない）
        modelBuilder.Entity<WorkRecipeStepRow>(entity =>
        {
            entity.HasOne<WorkRow>().WithMany().HasForeignKey(s => s.WorkId).OnDelete(DeleteBehavior.Cascade);
        });

        // ワークの直す前の ID（直す前の ID で届いた知らせも、同じワークのものとして受けるため）
        modelBuilder.Entity<WorkPreviousIdRow>(entity =>
        {
            entity.HasOne<WorkRow>().WithMany().HasForeignKey(p => p.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
