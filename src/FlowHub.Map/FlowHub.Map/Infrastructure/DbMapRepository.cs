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
        context.Panels.AddRange(snapshot.Panels.Select((panel, order) => ToRow(version, order, panel, drawing.Placements[panel.Id])));
        context.Connections.AddRange(snapshot.Connections.Select((connection, order) => new ConnectionRow
        {
            Version = version,
            Order = order,
            FromPanelId = connection.From.Value,
            ToPanelId = connection.To.Value,
            DistanceMm = connection.DistanceMm,
            HeadingDegrees = connection.Heading.Degrees,
            OneWay = connection.OneWay,
        }));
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
            : new MapDraftState(row.Revision, row.Content is { } content && row.SavedAt is { } savedAt ? new SavedMapDraft(Deserialize(content), savedAt) : DraftContent.None);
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
        row.Content = state.Saved is SavedMapDraft saved ? JsonSerializer.Serialize(saved.Draft) : null;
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
        var heights = (await context.CarrierHeights.ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(h => new PanelId(h.PanelId), h => new CarrierHeightSetting(h.HeightMm, Enum.Parse<CarrierHeightSource>(h.Source), h.SetAt));

        var latest = await context.Versions.OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new StoredMap(new NoPublishedVersion(), heights);
        }

        var version = latest.Version;
        var panels = await context.Panels.Where(p => p.Version == version).OrderBy(p => p.Order).ToListAsync(cancellationToken).ConfigureAwait(false);
        var connections = await context.Connections.Where(c => c.Version == version).OrderBy(c => c.Order).ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = MapSnapshot.Create(
            panels.Select(p => new Panel(new PanelId(p.PanelId), Enum.Parse<PanelType>(p.Type), p.HasChargingPin)
            {
                CarrierLoweringHeading = p.CarrierLoweringHeading is { } heading ? LoweringHeading.At(new Heading(heading)) : LoweringHeading.None,
            }),
            connections.Select(c => new Connection(new PanelId(c.FromPanelId), new PanelId(c.ToPanelId), c.DistanceMm, new Heading(c.HeadingDegrees), c.OneWay)),
            ReloadOptions,
            new MapDrawing(latest.PanelSizeMm, panels.ToDictionary(p => new PanelId(p.PanelId), ToPlacement)));
        var snapshot = result.IsValid
            ? result.Snapshot
            : throw new InvalidOperationException($"保存してあるマップの版 {version} が、検証を通りません：{string.Join("、", result.Errors.Select(e => e.ToString()))}");
        return new StoredMap(new PublishedVersion(version, snapshot), heights);
    }

    private static PanelRow ToRow(int version, int order, Panel panel, PanelPlacement placement) => new()
    {
        Version = version,
        Order = order,
        PanelId = panel.Id.Value,
        Type = panel.Type.ToString(),
        HasChargingPin = panel.HasChargingPin,
        CarrierLoweringHeading = panel.CarrierLoweringHeading is LoweringHeadingAt lowering ? lowering.Heading.Degrees : null,
        Column = placement.Position.Column,
        Row = placement.Position.Row,
        CrossOffsetEastMm = placement.CrossOffset.EastMm,
        CrossOffsetSouthMm = placement.CrossOffset.SouthMm,
        OutlineXMm = (placement.Outline as Outline)?.XMm,
        OutlineYMm = (placement.Outline as Outline)?.YMm,
        OutlineWidthMm = (placement.Outline as Outline)?.WidthMm,
        OutlineHeightMm = (placement.Outline as Outline)?.HeightMm,
    };

    private static PanelPlacement ToPlacement(PanelRow row) => new(
        new GridPosition(row.Column, row.Row),
        new CrossOffset(row.CrossOffsetEastMm, row.CrossOffsetSouthMm),
        row is { OutlineXMm: { } x, OutlineYMm: { } y, OutlineWidthMm: { } width, OutlineHeightMm: { } height } ? new Outline(x, y, width, height) : PanelOutline.None);

    private static MapDraft Deserialize(string content) =>
        JsonSerializer.Deserialize<MapDraft>(content) ?? throw new InvalidOperationException("保存してある下書きを読めません。");
}
