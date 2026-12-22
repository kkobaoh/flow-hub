using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Infrastructure;

/// <summary>AGV の種類（交通整理が使う、動きの速さ）。</summary>
[Table("agv_types")]
[Index(nameof(Name), IsUnique = true)]
internal sealed class AgvTypeRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;

    /// <summary>画面に出す名前（いつでも変えられる。ほかの種類と同じ名前は付けられない）。</summary>
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public double ForwardSpeedMmPerSecond { get; set; }

    public double BackwardSpeedMmPerSecond { get; set; }

    public double RotationSpeedDegreesPerSecond { get; set; }

    /// <summary>特殊消耗品受け渡しパネルを走れるか（既定は走れない）。</summary>
    public bool CanTravelSpecialTransfer { get; set; }
}

/// <summary>AGV。</summary>
[Table("agvs")]
internal sealed class AgvRow
{
    [Key]
    [MaxLength(100)]
    public string Id { get; set; } = string.Empty;

    /// <summary>使う AGV の種類。自動で登録して、まだ決まっていなければ null。</summary>
    [MaxLength(100)]
    public string? TypeId { get; set; }

    /// <summary>コントロールステータス。新しく登録した AGV は、切り離しから始める。</summary>
    [MaxLength(20)]
    public ControlStatus ControlStatus { get; set; } = ControlStatus.Detached;
}

/// <summary>AGV ごとの、次に付けるコマンドの番号。</summary>
[Table("command_numbers")]
internal sealed class CommandNumberRow
{
    [Key]
    [MaxLength(100)]
    public string AgvSerialNumber { get; set; } = string.Empty;

    public long NextNumber { get; set; }
}

/// <summary>AGV ごとの走行（位置、予約、渡した区間、状態の段階、キャリア、待っているコマンド）。中身の形は、交通整理の <c>AgvTravelStateJson</c> が決める。</summary>
[Table("agv_travels")]
internal sealed class AgvTravelRow
{
    [Key]
    [MaxLength(100)]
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

        modelBuilder.Entity<AgvRow>(entity =>
        {
            entity.Property(a => a.ControlStatus).HasConversion<string>();
            entity.HasOne<AgvTypeRow>().WithMany().HasForeignKey(a => a.TypeId).OnDelete(DeleteBehavior.Restrict);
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
