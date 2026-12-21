using System.Runtime.CompilerServices;
using FlowHub.Api.Database;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Domain;
using FlowHub.Works.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.IntegrationTests;

/// <summary>
/// DB をバックアップから戻したあとに、外へ出す番号を進める SQL（scripts/backup/step-numbers.sql）を、本物の表で確かめる。
/// 3つのコンテキストの表を使うので、ほかのテストのスキーマとぶつからないように、テストごとに専用の DB を作って使う。
/// </summary>
public class StepNumbersScriptTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Script([CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "scripts", "backup", "step-numbers.sql"));

    private static DbContextOptions<TContext> Configure<TContext>(DatabaseOptions options, string schema)
        where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        Databases.Configure(builder, options, schema);
        return builder.Options;
    }

    private static async Task RunScriptAsync(DatabaseOptions options)
    {
        await using var context = new HostLinkDbContext(Configure<HostLinkDbContext>(options, HostLinkDatabase.Schema));
        await context.Database.ExecuteSqlRawAsync(Script().Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), Token);
    }

    private static async Task<(Func<HostLinkDbContext> HostLink, Func<WorksDbContext> Works)> MigrateAsync(DatabaseOptions options)
    {
        var hostLink = Configure<HostLinkDbContext>(options, HostLinkDatabase.Schema);
        var works = Configure<WorksDbContext>(options, WorksDatabase.Schema);
        await using (var context = new HostLinkDbContext(hostLink))
        {
            await Databases.InitializeAsync(context, options, Token);
        }
        await using (var context = new WorksDbContext(works))
        {
            await Databases.InitializeAsync(context, options, Token);
        }
        return (() => new HostLinkDbContext(hostLink), () => new WorksDbContext(works));
    }

    /// <summary>配車の DB を開く（なければマイグレーションを当てる）。</summary>
    private static Task<IDispatchingStore> OpenDispatchingAsync(DatabaseOptions options) =>
        DispatchingDatabase.OpenAsync(
            builder => Databases.Configure(builder, options, DispatchingDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, options, cancellationToken),
            Token);

    [Fact]
    public async Task 報告の連番と搬送の番号と仮のIDの番号を大きく進める()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_step_numbers_tests", Token);
        var (hostLink, works) = await MigrateAsync(options);
        await new DbHostReportRepository(hostLink).SaveAsync(120, [], [], Token);
        await new DbWorkLedgerRepository(works).SaveAsync([new LedgerWrite.SaveTemporaryNumber(7)], Token);
        (await OpenDispatchingAsync(options)).SaveNextTransportNumber(35);

        await RunScriptAsync(options);

        Assert.Equal(1_000_120, (await new DbHostReportRepository(hostLink).LoadAsync(Token)).LastSequence);
        Assert.Equal(1_000_035, (await OpenDispatchingAsync(options)).NextTransportNumber());
        Assert.Equal(10_007, (await new DbWorkLedgerRepository(works).LoadAsync(Token)).LastTemporaryNumber);
    }

    /// <summary>戻した時点よりあとに、番号を付け始めていたかもしれないので、行がなくても進める。</summary>
    [Fact]
    public async Task まだ番号を付けたことのない時点へ戻したときも進める()
    {
        var options = await LocalPostgres.CreateDatabaseAsync("flowhub_step_numbers_empty_tests", Token);
        var (hostLink, works) = await MigrateAsync(options);
        await OpenDispatchingAsync(options);

        await RunScriptAsync(options);

        Assert.Equal(1_000_000, (await new DbHostReportRepository(hostLink).LoadAsync(Token)).LastSequence);
        Assert.Equal(1_000_001, (await OpenDispatchingAsync(options)).NextTransportNumber());
        Assert.Equal(10_000, (await new DbWorkLedgerRepository(works).LoadAsync(Token)).LastTemporaryNumber);
    }

    [Fact]
    public async Task 使っていないコンテキストの表がなくても失敗しない()
    {
        // 統合テストの DB で、スキーマの名前だけを、ないものに変えて流す
        var options = LocalPostgres.Options();
        var script = Script();
        foreach (var schema in new[] { HostLinkDatabase.Schema, WorksDatabase.Schema, DispatchingDatabase.Schema })
        {
            script = script.Replace(schema + ".", "missing_" + schema + ".", StringComparison.Ordinal);
        }
        await using var context = new HostLinkDbContext(Configure<HostLinkDbContext>(options, HostLinkDatabase.Schema));

        var failure = await Record.ExceptionAsync(() => context.Database.ExecuteSqlRawAsync(script, Token));

        Assert.Null(failure);
    }
}
