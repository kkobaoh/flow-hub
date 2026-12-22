using System.Text.Json;
using FlowHub.Map.Application;
using Microsoft.EntityFrameworkCore;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Infrastructure;

/// <summary>
/// マップのコンテキストの DB の入り口。DbContext は外に出さず、DB の設定を受け取ってマップの窓口を開く。
/// </summary>
public static class MapDatabase
{
    /// <summary>マップのコンテキストのスキーマ名（SQLite ではファイル名）。</summary>
    public const string Schema = "map";

    /// <summary>
    /// DB の作り（マイグレーションを当てたか）だけを見る・当てるために開く。中の記録は読まない。使い終えたら Dispose する。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    public static DbContext OpenSchema(Action<DbContextOptionsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DbContextOptionsBuilder<MapDbContext>();
        configure(builder);
        return new MapDbContext(builder.Options);
    }

    /// <summary>
    /// DB に残すマップの窓口を開く。DB を使える状態にしてから、一番新しい版とキャリアの高さを読む。
    /// </summary>
    /// <param name="configure">DB の設定（PostgreSQL か SQLite か、つなぎ先）。</param>
    /// <param name="initialize">DB を使える状態にする（マイグレーションを当てる、テーブルを作る）。</param>
    public static async Task<IMapEditor> OpenAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken) =>
        await OpenServiceAsync(configure, initialize, cancellationToken).ConfigureAwait(false);

    /// <summary><see cref="OpenAsync"/> と同じ。テストで、残してある版の番号も確かめられるように、窓口の型のまま返す。</summary>
    internal static async Task<MapService> OpenServiceAsync(
        Action<DbContextOptionsBuilder> configure,
        Func<DbContext, CancellationToken, Task> initialize,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(initialize);

        var builder = new DbContextOptionsBuilder<MapDbContext>();
        configure(builder);
        var options = builder.Options;

        await using (var context = new MapDbContext(options))
        {
            await initialize(context, cancellationToken).ConfigureAwait(false);
        }

        var service = new MapService(new DbMapRepository(() => new MapDbContext(options)));
        await service.LoadAsync(cancellationToken).ConfigureAwait(false);
        return service;
    }
}

/// <summary>
/// マップを残す先（DB）。公開した版はすべて番号を付けて残す。DB に残す版は、描く情報を必ず持つ。
/// </summary>
internal sealed class DbMapRepository(Func<MapDbContext> createContext) : IMapRepository
{
    /// <summary>
    /// 読み直すときの検証のオプション。交点の間の距離は、公開したときに、そのときの設定で確かめてあるので、設定が変わっても読み直せるように確かめない（最小の距離を 1mm にする）。
    /// </summary>
    private static readonly MapValidationOptions ReloadOptions = new() { MinimumCrossDistanceMm = 1 };

    public void SaveVersion(int version, MapSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var drawing = snapshot.Drawing is Drawn { Drawing: var drawn } ? drawn : throw new ArgumentException("描く情報（パネルの位置）のないマップは、DB に残せません。", nameof(snapshot));
        using var context = createContext();
        context.Versions.Add(new MapVersionRow { Version = version, PanelSizeMm = drawing.PanelSizeMm });
        context.Panels.AddRange(snapshot.Panels.Select((panel, order) => MapRows.ToRow(version, order, DraftCopies.ToDraft(panel, drawing.Placements[panel.Id]))));
        context.Connections.AddRange(snapshot.Connections.Select((connection, order) => MapRows.ToRow(version, order, DraftCopies.ToDraft(connection))));
        context.SaveChanges();
    }

    public void SaveCarrierHeight(PanelId panel, CarrierHeightChange change)
    {
        using var context = createContext();
        var row = context.CarrierHeights.Find(panel.Value);
        switch (change)
        {
            case CarrierHeightCleared:
                if (row is not null)
                {
                    context.CarrierHeights.Remove(row);
                }

                break;
            case CarrierHeightSet { Setting: var setting }:
                if (row is null)
                {
                    row = new CarrierHeightRow { PanelId = panel.Value };
                    context.CarrierHeights.Add(row);
                }

                row.HeightMm = setting.HeightMm;
                row.Source = setting.Source.ToString();
                row.SetAt = setting.SetAt.ToUniversalTime();
                break;
            case CarrierHeightClearedAt { At: var at }:
                if (row is null)
                {
                    row = new CarrierHeightRow { PanelId = panel.Value };
                    context.CarrierHeights.Add(row);
                }

                row.HeightMm = 0;
                row.Source = CarrierHeightRow.ClearedSource;
                row.SetAt = at.ToUniversalTime();
                break;
            default:
                throw new InvalidOperationException($"想定していないキャリアの高さの変え方です：{change}");
        }

        context.SaveChanges();
    }

    public MapDraftState ReadDraft()
    {
        using var context = createContext();
        var row = context.Drafts.Find(MapDraftRow.SingleId);
        return row is null
            ? new MapDraftState(0, DraftContent.None)
            : new MapDraftState(row.Revision, row.Content is { } content && row.SavedAt is { } savedAt ? new SavedMapDraft(StoredDraft.Read(content), savedAt) : DraftContent.None);
    }

    public void WriteDraft(MapDraftState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        using var context = createContext();
        var row = context.Drafts.Find(MapDraftRow.SingleId);
        if (row is null)
        {
            row = new MapDraftRow { Id = MapDraftRow.SingleId };
            context.Drafts.Add(row);
        }

        row.Revision = state.Revision;
        row.SavedAt = (state.Saved as SavedMapDraft)?.SavedAt.ToUniversalTime();
        row.Content = state.Saved is SavedMapDraft saved ? StoredDraft.Write(saved.Draft) : null;
        context.SaveChanges();
    }

    public async Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        return await context.Versions.Select(v => v.Version).OrderBy(v => v).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredMap> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = createContext();
        var rows = await context.CarrierHeights.ToListAsync(cancellationToken).ConfigureAwait(false);
        var heights = rows
            .Where(h => h.Source != CarrierHeightRow.ClearedSource)
            .ToDictionary(h => new PanelId(h.PanelId), h => new CarrierHeightSetting(h.HeightMm, Enum.Parse<CarrierHeightSource>(h.Source), h.SetAt));
        var clearedAt = rows
            .Where(h => h.Source == CarrierHeightRow.ClearedSource)
            .ToDictionary(h => new PanelId(h.PanelId), h => h.SetAt);

        var latest = await context.Versions.OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new StoredMap(new NoPublishedVersion(), heights, clearedAt);
        }

        var version = latest.Version;
        var panels = await context.Panels.Where(p => p.Version == version).OrderBy(p => p.Order).ToListAsync(cancellationToken).ConfigureAwait(false);
        var connections = await context.Connections.Where(c => c.Version == version).OrderBy(c => c.Order).ToListAsync(cancellationToken).ConfigureAwait(false);
        // 公開したときに確かめてあるので、今の検証に合わなくても読み込む（合わないところは、一緒に返す）
        var drafts = panels.Select(MapRows.ToDraft).ToList();
        var (snapshot, problems) = MapSnapshot.Restore(
            drafts.Select(DraftCopies.ToPanel),
            connections.Select(c => DraftCopies.ToConnection(MapRows.ToDraft(c))),
            ReloadOptions,
            new MapDrawing(latest.PanelSizeMm, drafts.ToDictionary(p => new PanelId(p.Id), DraftCopies.ToPlacement)));
        return new StoredMap(new PublishedVersion(version, snapshot) { Problems = problems }, heights, clearedAt);
    }

}
