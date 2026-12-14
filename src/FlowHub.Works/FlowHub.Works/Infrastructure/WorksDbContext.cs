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

/// <summary>ワークの管理の現場の設定（1 行だけ）。</summary>
internal sealed class WorkOptionsRow
{
    public int Id { get; set; }

    /// <summary>入庫したワークに指定するのはだれか（<see cref="Contracts.DesignationSource"/> の名前）。</summary>
    public string DesignationSource { get; set; } = string.Empty;
}

/// <summary>形ごとの、ワークを運ぶキャリアの種類（決めた形だけ）。</summary>
internal sealed class WorkCarrierRow
{
    /// <summary>ワークの形（<see cref="Contracts.WorkForm"/> の名前）。</summary>
    public string Form { get; set; } = string.Empty;

    public string Carrier { get; set; } = string.Empty;
}

/// <summary>レシピ。</summary>
internal sealed class RecipeRow
{
    public string Id { get; set; } = string.Empty;
}

/// <summary>レシピの工程に指定した装置（工程の番号と、工程の中の並びの順）。</summary>
internal sealed class RecipeStepDeviceRow
{
    public string RecipeId { get; set; } = string.Empty;

    /// <summary>工程の番号（1 から）。</summary>
    public int Step { get; set; }

    /// <summary>工程の中の並びの順（1 から）。</summary>
    public int Position { get; set; }

    public string DeviceSerialNumber { get; set; } = string.Empty;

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

        modelBuilder.Entity<WorkOptionsRow>(entity =>
        {
            entity.ToTable("work_options");
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Id).ValueGeneratedNever();
            entity.Property(o => o.DesignationSource).HasMaxLength(20);
        });

        modelBuilder.Entity<WorkCarrierRow>(entity =>
        {
            entity.ToTable("work_carriers");
            entity.HasKey(c => c.Form);
            entity.Property(c => c.Form).HasMaxLength(20);
            entity.Property(c => c.Carrier).HasMaxLength(100);
        });

        modelBuilder.Entity<RecipeRow>(entity =>
        {
            entity.ToTable("recipes");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id).HasMaxLength(100);
        });

        modelBuilder.Entity<RecipeStepDeviceRow>(entity =>
        {
            entity.ToTable("recipe_step_devices");
            entity.HasKey(d => new { d.RecipeId, d.Step, d.Position });
            entity.Property(d => d.RecipeId).HasMaxLength(100);
            entity.Property(d => d.DeviceSerialNumber).HasMaxLength(100);
            entity.Property(d => d.DeviceData).HasMaxLength(200);
            entity.HasOne<RecipeRow>().WithMany().HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkRow>(entity =>
        {
            entity.ToTable("works");
            entity.HasKey(w => w.Id);
            entity.Property(w => w.Id).HasMaxLength(100);
            entity.Property(w => w.Form).HasMaxLength(20);
            entity.Property(w => w.LocationKind).HasMaxLength(20);
            entity.Property(w => w.LocationLoader).HasMaxLength(100);
            entity.Property(w => w.LocationDevice).HasMaxLength(100);
            entity.Property(w => w.DevicePhase).HasMaxLength(20);
            entity.Property(w => w.LostReason).HasMaxLength(30);
            entity.Property(w => w.EntrySourceKind).HasMaxLength(20);
            entity.Property(w => w.EntrySource).HasMaxLength(100);
            entity.Property(w => w.RecipeId).HasMaxLength(100);
            entity.Property(w => w.Size).HasMaxLength(100);
            entity.Property(w => w.Origin).HasMaxLength(20);
            entity.HasIndex(w => w.Number).IsUnique();
        });

        // ワークに写したレシピ（レシピの表とは別。レシピを直したり消したりしても、変わらない）
        modelBuilder.Entity<WorkRecipeStepRow>(entity =>
        {
            entity.ToTable("work_recipe_steps");
            entity.HasKey(s => new { s.WorkId, s.Step, s.Position });
            entity.Property(s => s.WorkId).HasMaxLength(100);
            entity.Property(s => s.DeviceSerialNumber).HasMaxLength(100);
            entity.Property(s => s.DeviceData).HasMaxLength(200);
            entity.HasOne<WorkRow>().WithMany().HasForeignKey(s => s.WorkId).OnDelete(DeleteBehavior.Cascade);
        });

        // ワークの直す前の ID（直す前の ID で届いた知らせも、同じワークのものとして受けるため）
        modelBuilder.Entity<WorkPreviousIdRow>(entity =>
        {
            entity.ToTable("work_previous_ids");
            entity.HasKey(p => new { p.WorkId, p.Position });
            entity.Property(p => p.WorkId).HasMaxLength(100);
            entity.Property(p => p.PreviousId).HasMaxLength(100);
            entity.HasOne<WorkRow>().WithMany().HasForeignKey(p => p.WorkId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TemporaryNumberRow>(entity =>
        {
            entity.ToTable("temporary_numbers");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<WorkNumberRow>(entity =>
        {
            entity.ToTable("work_numbers");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<AcceptanceRow>(entity =>
        {
            entity.ToTable("acceptance_signals");
            entity.HasKey(a => new { a.AcceptorKind, a.SerialNumber });
            entity.Property(a => a.AcceptorKind).HasMaxLength(20);
            entity.Property(a => a.SerialNumber).HasMaxLength(100);
        });
    }
}
