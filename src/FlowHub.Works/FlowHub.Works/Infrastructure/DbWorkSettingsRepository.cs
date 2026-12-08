using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Infrastructure;

/// <summary>
/// ワークの管理の DB の入り口。DbContext は外に出さず、DB の設定を受け取って窓口を開く。
/// </summary>
public static class WorksDatabase
{
    /// <summary>ワークの管理のスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "works";

    /// <summary>
    /// DB に残す、ワークの設定の窓口を開く。DB を使える状態にしてから、残してある設定を読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IWorkSettings> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<WorksDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new WorksDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var settings = new WorkSettingsService(new DbWorkSettingsRepository(() => new WorksDbContext(options)));
        await settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        return settings;
    }
}

/// <summary>ワークの設定を残す先（DB）。</summary>
internal sealed class DbWorkSettingsRepository(Func<WorksDbContext> createContext) : IWorkSettingsRepository
{
    public async Task<WorkSettingsSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var sizes = await context.Sizes.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var frameTypes = await context.FrameTypes.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return new WorkSettingsSnapshot(
            [.. sizes.Select(row => new WorkSizeId(row.Id))],
            [.. frameTypes.Select(row => new FrameTypeId(row.Id))]);
    }

    public async Task AddSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        await using var context = createContext();
        context.Sizes.Add(new WorkSizeRow { Id = size.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteSizeAsync(WorkSizeId size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(size);
        await using var context = createContext();
        await context.Sizes.Where(row => row.Id == size.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AddFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        await using var context = createContext();
        context.FrameTypes.Add(new FrameTypeRow { Id = frameType.Value });
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFrameTypeAsync(FrameTypeId frameType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frameType);
        await using var context = createContext();
        await context.FrameTypes.Where(row => row.Id == frameType.Value).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
