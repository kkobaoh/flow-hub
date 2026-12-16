using System.Collections.Immutable;

namespace FlowHub.Map.Contracts;

/// <summary>
/// 検証済みで、変更できないマップ。
/// </summary>
public sealed class MapSnapshot
{
    private MapSnapshot(ImmutableArray<Panel> panels, ImmutableArray<Connection> connections, MapDrawingState drawing)
    {
        Panels = panels;
        Connections = connections;
        Drawing = drawing;
    }

    public IReadOnlyList<Panel> Panels { get; }

    public IReadOnlyList<Connection> Connections { get; }

    /// <summary>画面に描くための情報（パネルの位置、外形）。DB に残す版は必ず持つ。走行の判断には使わない。</summary>
    public MapDrawingState Drawing { get; }

    /// <summary>パネルとつながりを検証し、違反がなければスナップショットを作る（描く情報は持たない）。</summary>
    public static MapSnapshotResult Create(IEnumerable<Panel> panels, IEnumerable<Connection> connections) =>
        Create(panels, connections, MapValidationOptions.Default, MapDrawingState.None);

    /// <summary>パネルとつながりを、このオプションで検証し、違反がなければスナップショットを作る（描く情報は持たない）。</summary>
    public static MapSnapshotResult Create(IEnumerable<Panel> panels, IEnumerable<Connection> connections, MapValidationOptions options) =>
        Create(panels, connections, options, MapDrawingState.None);

    /// <summary>パネルとつながりと描く情報を検証し、違反がなければスナップショットを作る。</summary>
    public static MapSnapshotResult Create(IEnumerable<Panel> panels, IEnumerable<Connection> connections, MapDrawing drawing) =>
        Create(panels, connections, MapValidationOptions.Default, new Drawn(drawing));

    /// <summary>パネルとつながりと描く情報を、このオプションで検証し、違反がなければスナップショットを作る。</summary>
    public static MapSnapshotResult Create(IEnumerable<Panel> panels, IEnumerable<Connection> connections, MapValidationOptions options, MapDrawing drawing) =>
        Create(panels, connections, options, new Drawn(drawing));

    /// <summary>
    /// パネルとつながり（と、描く情報があればそれも）を検証し、違反がなければスナップショットを作る。違反はすべてまとめて返す。
    /// </summary>
    private static MapSnapshotResult Create(IEnumerable<Panel> panels, IEnumerable<Connection> connections, MapValidationOptions options, MapDrawingState drawing)
    {
        ArgumentNullException.ThrowIfNull(panels);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(drawing);

        var panelArray = panels.ToImmutableArray();
        var connectionArray = connections.ToImmutableArray();

        var errors = MapValidator.Validate(panelArray, connectionArray, drawing is Drawn { Drawing: var d } ? d : null, options);
        return errors.Count == 0
            ? MapSnapshotResult.Valid(new MapSnapshot(panelArray, connectionArray, drawing))
            : MapSnapshotResult.Invalid(errors);
    }

    /// <summary>
    /// 公開済みの版を、残してあるとおりに読み直す（公開したときに確かめてあるので、今の検証に合わなくても作る）。
    /// 今の検証に合わないところは、一緒に返す（あとから検証の決まりが足されたとき。docs/domain/traffic.md「パネルとマップ」）。
    /// </summary>
    internal static (MapSnapshot Snapshot, IReadOnlyList<MapValidationError> Problems) Restore(
        IEnumerable<Panel> panels, IEnumerable<Connection> connections, MapValidationOptions options, MapDrawing drawing)
    {
        ArgumentNullException.ThrowIfNull(panels);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(drawing);
        var panelArray = panels.ToImmutableArray();
        var connectionArray = connections.ToImmutableArray();
        return (new MapSnapshot(panelArray, connectionArray, new Drawn(drawing)), MapValidator.Validate(panelArray, connectionArray, drawing, options));
    }

    /// <summary>
    /// 行き止まりのパネル（受け渡しパネル、待機パネル）に、前進で入ってきたときの向き。前進でだけ入り、後退でだけ出て、回転できないので、
    /// そこにいる AGV は、いつもこの向き（docs/domain/traffic.md「パネルの種類」）。
    /// </summary>
    /// <exception cref="ArgumentException">パネルがないか、行き止まりでないとき。</exception>
    public Heading EntryHeadingOf(PanelId panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        if (Panels.FirstOrDefault(p => p.Id == panel) is not { IsDeadEnd: true })
        {
            throw new ArgumentException($"パネル {panel} は、このマップの行き止まりのパネルではありません。", nameof(panel));
        }

        // 検証済みなので、行き止まりのパネルのつながりは1本だけ
        var connection = Connections.Single(c => c.From == panel || c.To == panel);
        return connection.To == panel ? connection.Heading : connection.Heading.Reverse();
    }

    /// <summary>このパネルに、この向きで止まっていられるか。行き止まりのパネルでは入ってくる向きだけ、ほかのパネルはどの向きでもよい。</summary>
    /// <exception cref="ArgumentException">パネルがないとき。</exception>
    public bool AllowsHeadingAt(PanelId panel, Heading heading)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(heading);
        var found = Panels.FirstOrDefault(p => p.Id == panel) ?? throw new ArgumentException($"パネル {panel} は、このマップにありません。", nameof(panel));
        return !found.IsDeadEnd || EntryHeadingOf(panel) == heading;
    }
}

/// <summary>
/// スナップショットに、画面に描くための情報があるか。
/// </summary>
public abstract record MapDrawingState
{
    /// <summary>描く情報がない（交通整理やルーティングのテストなど）。</summary>
    public static MapDrawingState None { get; } = new Undrawn();
}

/// <summary>描く情報がない。</summary>
public sealed record Undrawn : MapDrawingState;

/// <summary>描く情報。</summary>
public sealed record Drawn(MapDrawing Drawing) : MapDrawingState;

/// <summary>
/// スナップショットを作った結果。違反がなければ <see cref="Snapshot"/> を読め、あれば <see cref="Errors"/> が入る。
/// </summary>
public sealed class MapSnapshotResult
{
    private readonly MapSnapshot? _snapshot;

    private MapSnapshotResult(MapSnapshot? snapshot, IReadOnlyList<MapValidationError> errors)
    {
        _snapshot = snapshot;
        Errors = errors;
    }

    /// <summary>違反がなく、スナップショットを作れた。</summary>
    public static MapSnapshotResult Valid(MapSnapshot snapshot) => new(snapshot ?? throw new ArgumentNullException(nameof(snapshot)), []);

    /// <summary>違反があり、スナップショットは作れなかった。</summary>
    public static MapSnapshotResult Invalid(IReadOnlyList<MapValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("違反がないのに、作れなかったことにはできません。", nameof(errors));
        }

        return new(null, errors);
    }

    /// <summary>作ったスナップショット。</summary>
    /// <exception cref="InvalidOperationException">違反があり、作れなかったとき（先に <see cref="IsValid"/> を確かめる）。</exception>
    public MapSnapshot Snapshot => _snapshot ?? throw new InvalidOperationException("違反があるので、スナップショットは作れていません：" + string.Join(" / ", Errors.Select(e => e.Message)));

    public IReadOnlyList<MapValidationError> Errors { get; }

    public bool IsValid => Errors.Count == 0;
}
