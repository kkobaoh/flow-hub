using System.Collections.Immutable;
using FlowHub.Map.Domain;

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
