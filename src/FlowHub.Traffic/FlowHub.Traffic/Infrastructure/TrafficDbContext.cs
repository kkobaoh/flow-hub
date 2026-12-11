using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Infrastructure;

/// <summary>AGV の種類（交通整理が使う、動きの速さ）。</summary>
internal sealed class AgvTypeRow
{
    public string Id { get; set; } = string.Empty;

    /// <summary>画面に出す名前（いつでも変えられる。ほかの種類と同じ名前は付けられない）。</summary>
    public string Name { get; set; } = string.Empty;

    public double ForwardSpeedMmPerSecond { get; set; }

    public double BackwardSpeedMmPerSecond { get; set; }

    public double RotationSpeedDegreesPerSecond { get; set; }

    /// <summary>特殊消耗品受け渡しパネルを走れるか（既定は走れない）。</summary>
    public bool CanTravelSpecialTransfer { get; set; }
}

/// <summary>AGV。</summary>
internal sealed class AgvRow
{
    public string Id { get; set; } = string.Empty;

    /// <summary>使う AGV の種類。自動で登録して、まだ決まっていなければ null。</summary>
    public string? TypeId { get; set; }

    /// <summary>コントロールステータス。新しく登録した AGV は、切り離しから始める。</summary>
    public ControlStatus ControlStatus { get; set; } = ControlStatus.Detached;
}

/// <summary>AGV ごとの、次に付けるコマンドの番号。</summary>
internal sealed class CommandNumberRow
{
    public string AgvSerialNumber { get; set; } = string.Empty;

    public long NextNumber { get; set; }
}

/// <summary>AGV ごとの走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）。中身の形は、交通整理の <c>AgvTravelStateJson</c> が決める。</summary>
internal sealed class AgvTravelRow
{
    public string AgvSerialNumber { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;
}

/// <summary>
/// 交通整理のコンテキストの DB。スキーマは <see cref="TrafficDatabase.Schema"/>。
/// </summary>
internal sealed class TrafficDbContext(DbContextOptions<TrafficDbContext> options) : DbContext(options)
{
    public DbSet<AgvTypeRow> AgvTypes => Set<AgvTypeRow>();

    public DbSet<AgvRow> Agvs => Set<AgvRow>();

    public DbSet<CommandNumberRow> CommandNumbers => Set<CommandNumberRow>();

    public DbSet<AgvTravelRow> AgvTravels => Set<AgvTravelRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(TrafficDatabase.Schema);

        modelBuilder.Entity<AgvTypeRow>(entity =>
        {
            entity.ToTable("agv_types");
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Id).HasMaxLength(100);
            entity.Property(t => t.Name).HasMaxLength(100);
            entity.HasIndex(t => t.Name).IsUnique();
        });

        modelBuilder.Entity<AgvRow>(entity =>
        {
            entity.ToTable("agvs");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id).HasMaxLength(100);
            entity.Property(a => a.TypeId).HasMaxLength(100);
            entity.Property(a => a.ControlStatus).HasConversion<string>().HasMaxLength(20);
            entity.HasOne<AgvTypeRow>().WithMany().HasForeignKey(a => a.TypeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CommandNumberRow>(entity =>
        {
            entity.ToTable("command_numbers");
            entity.HasKey(n => n.AgvSerialNumber);
            entity.Property(n => n.AgvSerialNumber).HasMaxLength(100);
        });

        modelBuilder.Entity<AgvTravelRow>(entity =>
        {
            entity.ToTable("agv_travels");
            entity.HasKey(t => t.AgvSerialNumber);
            entity.Property(t => t.AgvSerialNumber).HasMaxLength(100);
        });
    }
}

/// <summary>
/// マイグレーションを作るとき（dotnet ef）にだけ使う。マイグレーションは PostgreSQL 用だけ作るので、PostgreSQL として設定する。
/// </summary>
internal sealed class TrafficDesignTimeDbContextFactory : IDesignTimeDbContextFactory<TrafficDbContext>
{
    public TrafficDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<TrafficDbContext>();
        builder.UseNpgsql(
            "Host=localhost;Database=flowhub",
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TrafficDatabase.Schema));
        return new TrafficDbContext(builder.Options);
    }
}
