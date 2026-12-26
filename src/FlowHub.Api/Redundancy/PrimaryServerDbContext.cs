using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FlowHub.Api.Redundancy;

/// <summary>どのサーバーが主か（1行だけ）。行はマイグレーションが入れておき、主になるサーバーが書き換える。</summary>
[Table("primary_server")]
internal sealed class PrimaryServerRow
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; init; }

    /// <summary>世代。主になるたびに1つ進む。</summary>
    public long Generation { get; init; }

    /// <summary>主のサーバー（機械の名前）。まだだれも主になっていなければ空。</summary>
    [MaxLength(200)]
    public string Holder { get; init; } = string.Empty;

    /// <summary>主が動いている印の回数。主が1秒ごとに1つ進める（時計を比べずに、動いているかを見分けるため）。</summary>
    public long Beat { get; init; }

    /// <summary>主をやめた（きちんと終わった）か。</summary>
    public bool Released { get; init; }
}

/// <summary>どのサーバーが主かを残す DB（docs/domain/system.md「2台が同時に主にならない守り」）。</summary>
internal sealed class PrimaryServerDbContext(DbContextOptions<PrimaryServerDbContext> options) : DbContext(options)
{
    public const string Schema = "server";

    public DbSet<PrimaryServerRow> Servers => Set<PrimaryServerRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<PrimaryServerRow>().HasData(new PrimaryServerRow { Id = 1, Released = true });
    }

    /// <summary>設定を渡して開く（作り替えのとき）。</summary>
    public static PrimaryServerDbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<PrimaryServerDbContext>();
        configure(builder);
        return new PrimaryServerDbContext(builder.Options);
    }
}

/// <summary>マイグレーションを作るとき（dotnet ef）にだけ使う。DB にはつながない。</summary>
internal sealed class PrimaryServerDesignTimeDbContextFactory : IDesignTimeDbContextFactory<PrimaryServerDbContext>
{
    public PrimaryServerDbContext CreateDbContext(string[] args) =>
        PrimaryServerDbContext.OpenSchema(builder => builder.UseNpgsql(
            "Host=localhost;Database=flowhub", npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PrimaryServerDbContext.Schema)));
}
